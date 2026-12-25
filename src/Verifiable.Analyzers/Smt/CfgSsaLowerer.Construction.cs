using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>Construction: with expressions, new T(...) of a stored type, constructor bodies and object initializers.</summary>
internal sealed partial class CfgSsaLowerer
{
    private SmtTypedTerm LowerWithOperation(IWithOperation withOp, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (withOp.CloneMethod is not null && withOp.Type is INamedTypeSymbol { IsReferenceType: true } withType &&
            _structure.CopyReason(withType) is { } copyReason)
        {
            // The same rules as the clone call the control-flow graph makes of `with` (LowerRecordClone): the record must be
            // sealed (an unsealed record's value may be a derived record whose copy constructor changes fields), and its
            // copy constructor the compiler's, here or as its library says (#131).
            throw new ContractLoweringException(copyReason);
        }

        EnterModelled(withOp.CloneMethod);
        var baseVal = LowerExpression(withOp.Operand, gamma, env, emitObligations, inlineDepth);
        CheckReceiverNotNull(baseVal, withOp.Operand, withOp.Syntax, "'with'", gamma, emitObligations);
        if (!_types.TryGetComposite(withOp.Type!, out var comp))
        {
            if (withOp.Initializer is { Initializers.Length: > 0 })
            {
                throw new ContractLoweringException($"'with' on '{withOp.Type!.Name}' is not modelled.");
            }
            return baseVal;
        }

        var overrides = new Dictionary<string, SmtTypedTerm>(StringComparer.Ordinal);
        if (withOp.Initializer is not null)
        {
            foreach (var init in withOp.Initializer.Initializers)
            {
                var (accessor, value) = LowerWithInitializer(init, withOp, comp!, gamma, env, emitObligations, inlineDepth);
                overrides[accessor] = value;
            }
        }

        // The copy has the fields of the value it copies except those the initializer sets, so a part is not null only
        // where that value's type says so (#347): a part the copy leaves as it was may still be null.
        var copyType = _translator.PartsAsKnown(baseVal.Type, withOp.Type!);
        if (comp!.Fields.Count == 0)
        {
            return new SmtTypedTerm(comp.ConstructorName, copyType);
        }

        var fieldTerms = new List<string>(comp.Fields.Count);
        foreach (var f in comp.Fields)
        {
            if (overrides.TryGetValue(f.AccessorName, out var ov))
            {
                AskMemberFacts(withOp.Type!, f, ov.Term, new DeconstructionSite(withOp.Syntax, gamma, emitObligations, inlineDepth));
                fieldTerms.Add(ov.Term);
            }
            else
            {
                fieldTerms.Add($"({f.AccessorName} {baseVal.Term})");
            }
        }

        var constructed = new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", fieldTerms)})", copyType);
        return BindSsaValue("with", constructed);
    }

    /// <summary>One assignment of a 'with' initializer: the slot it sets and the value, converted to the member's type.</summary>
    private (string Accessor, SmtTypedTerm Value) LowerWithInitializer(IOperation init, IWithOperation withOp, SmtCompositeInfo comp, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (init is ISimpleAssignmentOperation sa && sa.Target is IMemberReferenceOperation mr)
        {
            using var held = HoldOperands(mr, gamma, env, emitObligations, inlineDepth);
            var val = LowerExpression(sa.Value, gamma, env, emitObligations, inlineDepth);
            RefuseAccessorPrecondition(mr, SetterArguments(mr, val, gamma, env, emitObligations, inlineDepth), gamma);
            // Keyed by slot below: a member that is not a stored field, or whose accessor is hand-written, would
            // have its write dropped or taken for a plain store (#131), as object initializers already refuse. The
            // slot is the bound member's, never one found by its name (#249).
            if (StructuralModel.NotStoredFieldReason(mr.Member, comp, withOp.Type!) is { } notStored)
            {
                throw new ContractLoweringException(notStored);
            }
            ThrowIfHandWrittenAccessor(mr.Member, comp, withOp.Type!);
            var slot = InitializerProjection.AssignedSlot(comp, withOp.Type!, mr.Member, out _) ??
                throw new ContractLoweringException($"'with' assigning '{withOp.Type!.Name}.{mr.Member.Name}' is not modelled.");
            return (slot.AccessorName, _translator.ConvertTo(val, mr.Member is IPropertySymbol p ? p.Type : ((IFieldSymbol)mr.Member).Type));
        }

        throw new ContractLoweringException($"Unsupported 'with' initializer '{init.Syntax}'.");
    }

    /// <summary>Whether a stored member has a fact of its own: a <c>[NonDefault]</c> (or, by the setting, any) <c>ImmutableArray</c>.</summary>
    private bool HasOwnFact(SmtFieldInfo f, out int seqId)
    {
        seqId = 0;
        return (f.IsNonDefault || _nonDefaultImmutableArrays) && _types.TryGetSequenceInfo(f.Type, out _, out seqId, out _, out var isImmArr) && isImmArr;
    }

    private static string IsNotDefaultArray(int seqId, string value) => $"(not (seq_is_default_{seqId} {value}))";

    /// <summary>
    /// A static is set here, by its initializer or its type's static constructor (#364): the build that declares it asks
    /// what a proof elsewhere believes of it, since a consumer of this library is proved as if it holds. A
    /// <c>static readonly</c> field is not asked: it is not believed across assemblies, which <c>StaticBeliefTests</c>
    /// pins, so asking it would only refuse code that runs.
    /// </summary>
    private void AskStaticFacts(IOperation written, SmtTypedTerm value, DeconstructionSite site)
    {
        if (site.EmitObligations && written is IMemberReferenceOperation { Instance: null, Member.IsStatic: true } target &&
            target.Member is not IFieldSymbol { IsReadOnly: true } && StorageAnalysis.StoredType(target.Member) is { } type)
        {
            var stored = _translator.ConvertTo(value, type);
            var nonDefault = VerifiableSymbolHelpers.IsNonDefaultMember(target.Member, target.Member.ContainingType, globalNonDefault: false);
            var previous = _validityNote;
            _validityNote = $"proofs elsewhere believe the static '{target.Member.Name}': use a `static readonly` field, or make the value here";
            try
            {
                AskMemberFacts(target.Member.ContainingType, new SmtFieldInfo(target.Member.Name, type, "", nonDefault), stored.Term, site);
                EmitValueInvariantObligations(stored, site.Gamma, site.Syntax.GetLocation());
            }
            finally
            {
                _validityNote = previous;
            }
        }
    }

    /// <summary>
    /// The one place a write of a stored member asks the member's own fact (#364): a constructor, <c>with</c>, and a later
    /// assignment of the member. Its readers assume it. A type's rules (and not null) are asked where the value is handed on.
    /// </summary>
    private void AskMemberFacts(ITypeSymbol owner, SmtFieldInfo f, string value, DeconstructionSite site)
    {
        if (site.EmitObligations && HasOwnFact(f, out var seqId))
        {
            EmitSafetyObligation(
                "TypeInvariant",
                $"[NonDefault] field '{owner.Name}.{f.Name}'",
                site.Syntax.GetLocation(),
                site.Gamma,
                IsNotDefaultArray(seqId, value),
                $"Field '{f.Name}' on '{owner.Name}' must be an initialized ImmutableArray (not default).");
        }
    }

    private SmtTypedTerm LowerObjectCreation(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (TryLowerBclObjectCreation(objCreate, gamma, env, emitObligations, inlineDepth, out var calObj))
        {
            return calObj;
        }

        // A constructor of another assembly runs its code there (field initializers too): relied on only when that
        // assembly recorded it as checked (#250).
        // The call block: constructor expansion and CheckConstructorCall check the operands, once they are lowered.
        var omits = emitObligations ? Omits.CallBlock : Omits.CallBlock | Omits.Recursion;
        EnterUserCode(objCreate.Constructor, new(omits, Gamma: gamma, Location: objCreate.Syntax.GetLocation()));

        if (TryLowerStaticInitializationRegex(objCreate, out var regex))
        {
            return regex;
        }

        if (!VerifiableSymbolHelpers.IsModelledFrameworkConstruction(objCreate.Type!, objCreate.Constructor))
        {
            // Before #131 such a construction was its type's default value (null for `new string('a', 3)`, 0 for
            // `new decimal(n)`), with no check that it does not throw (`new Guid(s)`).
            throw new ContractLoweringException(
                $"'{objCreate.Syntax}' calls a framework constructor the prover does not model: it may throw, or build a value the prover cannot see. " +
                "Modelled are a struct's `new S()`, `new T?(v)`, `new ValueTuple<...>(...)`, `new KeyValuePair<K, V>(k, v)` and the calendar constructors.");
        }

        return LowerStoredConstruction(objCreate, gamma, env, emitObligations, inlineDepth);
    }

    /// <summary>
    /// <c>new T(...)</c> of a type whose value the model stores as its fields (a record, a struct, a tuple, <c>KeyValuePair</c>), or as the type's
    /// default (an unlisted struct). The framework constructors the manifest lists reach it through their handlers; the types of this program directly.
    /// </summary>
    private SmtTypedTerm LowerStoredConstruction(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var targetType = objCreate.Type!;
        if (!_types.TryGetComposite(targetType, out var comp))
        {
            CheckBuiltRules(objCreate.Constructor, new SmtTypedTerm(_types.GetDefaultTerm(targetType), targetType), gamma,
                objCreate.Syntax, emitObligations);
            return new SmtTypedTerm(_types.GetDefaultTerm(targetType), targetType);
        }

        var ctorArgs = LowerConstructorArguments(objCreate, gamma, env, emitObligations, inlineDepth);

        var ctorFields = LowerConstructorBody(objCreate, comp!, ctorArgs, gamma, emitObligations, inlineDepth);

        // Verifiable.Contracts' own types (positional record structs such as ContractViolation) keep their model.
        // A ValueTuple constructor stores each argument in its field, so it binds them by name like a record (#131).
        // A constrained struct's generated positional constructor (not merely any constructor of a type with the
        // attribute, #318) stores Value, so it binds its argument by name.
        var isForeign = objCreate.Constructor is { } fc && CrossAssemblyContractCache.IsForeign(_compilation, fc) &&
            !VerifiableSymbolHelpers.IsGeneratedConstrainedMember(fc) &&
            !VerifiableSymbolHelpers.IsModelledTupleConstructor(targetType, fc) &&
            !Verifiable.Shared.CheckedCodeRules.IsContractsAssembly(_compilation, targetType.OriginalDefinition.ContainingAssembly);
        // The value of each slot, keyed by its accessor (#249: two slots may share a member name).
        var argMap = ctorFields ?? new Dictionary<string, SmtTypedTerm>(StringComparer.Ordinal);
        // With an explicit constructor body, LowerSourceConstructor has already bound the fields (and checked the
        // constructor's Spec.Requires). Otherwise each field takes the argument of its parameter: a captured parameter of
        // a primary constructor is its own slot, and a positional record's parameter is the property of its name.
        if (ctorFields is null && !isForeign && objCreate.Constructor is { } pc)
        {
            BindParametersToSlots(pc, comp!, targetType, ctorArgs, argMap);
        }

        if (emitObligations)
        {
            CheckConstructorCall(objCreate, ctorArgs, gamma, requiresAlreadyChecked: ctorFields is not null);
        }

        if (isForeign)
        {
            LowerForeignConstruction(objCreate, comp!, ctorArgs, argMap, gamma, emitObligations, inlineDepth);
        }

        LowerObjectInitializerStores(objCreate, comp!, argMap, gamma, env, emitObligations, inlineDepth);

        if (comp!.Fields.Count == 0)
        {
            CheckBuiltRules(objCreate.Constructor, new SmtTypedTerm(comp.ConstructorName, targetType), gamma, objCreate.Syntax, emitObligations);
            return new SmtTypedTerm(comp.ConstructorName, targetType);
        }

        var args = LowerConstructedFieldTerms(objCreate, comp, argMap, gamma, emitObligations);

        var constructed = BindSsaValue("new_" + SmtTypeSystem.SymbolPart(targetType.Name),
            new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", args)})", targetType));
        CheckConstrainedStructValidity(objCreate, constructed, gamma, emitObligations);
        CheckBuiltRules(objCreate.Constructor, constructed, gamma, objCreate.Syntax, emitObligations);
        if (emitObligations && objCreate.Initializer is null && objCreate.Constructor is { } calledCtor && ctorArgs.All(a => a is not null))
        {
            AssumeConstructorEnsuresAtNew(calledCtor, ctorArgs.Select(a => a!).ToList(), constructed, gamma, objCreate.Syntax.GetLocation());
        }
        return constructed;
    }

    /// <summary>The constructor's arguments, lowered once in the order they are written and placed by parameter.</summary>
    private SmtTypedTerm?[] LowerConstructorArguments(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        // The arguments are evaluated once, in the order they are written, and then bound to the parameters by
        // name (#151): before the constructor body, which LowerSourceConstructor follows with these values.
        var ctorArgs = new SmtTypedTerm?[objCreate.Constructor?.Parameters.Length ?? 0];
        foreach (var arg in objCreate.Arguments)
        {
            if (arg.Parameter is not null)
            {
                var v = LowerExpression(arg.Value, gamma, env, emitObligations, inlineDepth);
                if (arg.Parameter.Ordinal < ctorArgs.Length) ctorArgs[arg.Parameter.Ordinal] = _translator.ConvertTo(v, arg.Parameter.Type);
            }
        }
        return ctorArgs;
    }

    /// <summary>The fields a hand-written constructor body stores, or null when the constructor is a plain projection of its parameters.</summary>
    private Dictionary<string, SmtTypedTerm>? LowerConstructorBody(IObjectCreationOperation objCreate, SmtCompositeInfo comp, SmtTypedTerm?[] ctorArgs, string gamma, bool emitObligations, int inlineDepth)
    {
        Dictionary<string, SmtTypedTerm>? ctorFields = null;
        if (_structure.ProjectionReason(objCreate) is { } projErr)
        {
            // An object initializer after a constructor that is not a projection is not followed. A constructor body is
            // followed alike for a class, a struct and a record (#131): the fields it stores are what the model holds,
            // and a class's identity is refused where it matters, at equality.
            if (objCreate.Initializer is not null)
            {
                throw new ContractLoweringException(projErr);
            }
            if (_structure.ConstructionReason(objCreate) is { } unmodeled)
            {
                // User code (a constructor body, a property initializer): lower it, or refuse (see CfgSsaLowerer.Equality.cs).
                // As for a generic method: the type arguments, and the equality they must have where the body compares (#228).
                using var ctorTypeArguments = objCreate.Constructor is { } genericCtor ? GenericMemberScope(genericCtor) : null;
                ctorFields = LowerSourceConstructor(objCreate, comp, unmodeled, ctorArgs, gamma, emitObligations, inlineDepth);
                if (ctorTypeArguments is not null)
                {
                    GiveFieldsTypeArgumentTypes(ctorFields);
                }
            }
        }
        return ctorFields;
    }

    /// <summary>Gives each field that leaves a constructor's generic code the type of the type arguments.</summary>
    private void GiveFieldsTypeArgumentTypes(Dictionary<string, SmtTypedTerm> ctorFields)
    {
        // The fields leave the constructor's generic code: give them the types of the type arguments.
        foreach (var key in ctorFields.Keys.ToList())
        {
            ctorFields[key] = new SmtTypedTerm(ctorFields[key].Term, _types.Resolve(ctorFields[key].Type));
        }
    }

    /// <summary>Gives each field the argument of its constructor parameter.</summary>
    private static void BindParametersToSlots(IMethodSymbol pc, SmtCompositeInfo comp, ITypeSymbol targetType, SmtTypedTerm?[] ctorArgs, Dictionary<string, SmtTypedTerm> argMap)
    {
        var primary = InitializerProjection.IsPrimaryNonRecordConstructor(pc);
        foreach (var p in pc.Parameters)
        {
            if (p.Ordinal < ctorArgs.Length && ctorArgs[p.Ordinal] is { } converted &&
                (primary ? comp.SlotOf(p) : comp.SlotOfParameter(p.Name, $"The constructor parameter '{p.Name}' of '{targetType.Name}'")) is { } slot)
            {
                argMap[slot.AccessorName] = converted;
            }
        }
    }

    /// <summary>The values an object initializer stores, each in the slot of the member the compiler bound.</summary>
    private void LowerObjectInitializerStores(IObjectCreationOperation objCreate, SmtCompositeInfo comp, Dictionary<string, SmtTypedTerm> argMap, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var targetType = objCreate.Type!;
        if (objCreate.Initializer is not null)
        {
            foreach (var init in objCreate.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation sa && sa.Target is IMemberReferenceOperation mr)
                {
                    using var held = HoldOperands(mr, gamma, env, emitObligations, inlineDepth);
                    var v = LowerExpression(sa.Value, gamma, env, emitObligations, inlineDepth);
                    RefuseAccessorPrecondition(mr, SetterArguments(mr, v, gamma, env, emitObligations, inlineDepth), gamma);
                    // The slot of the member the compiler bound (IsSupportedProjection checked that it is a plain store).
                    var slot = InitializerProjection.AssignedSlot(comp, targetType, mr.Member, out _) ??
                        throw new ContractLoweringException(StructuralModel.NotStoredFieldAssignmentReason(mr.Member, comp, targetType) ??
                                                            $"Assigning '{targetType.Name}.{mr.Member.Name}' is not modelled.");
                    argMap[slot.AccessorName] = v;
                }
            }
        }
    }

    /// <summary>The term of each field of the new value: what the construction set, or the field's default.</summary>
    private List<string> LowerConstructedFieldTerms(IObjectCreationOperation objCreate, SmtCompositeInfo comp, Dictionary<string, SmtTypedTerm> argMap, string gamma, bool emitObligations)
    {
        var targetType = objCreate.Type!;
        var initializedLater = InitializerSlots(objCreate, comp, targetType);
        var args = new List<string>(comp.Fields.Count);
        foreach (var f in comp.Fields)
        {
            // A field the construction does not set keeps its default: null for a reference (#152). In the control-flow
            // graph an object initializer's assignments follow the creation, so a member it names is set there.
            var fieldTerm = argMap.TryGetValue(f.AccessorName, out var v)
                ? _translator.ConvertTo(v, f.Type).Term
                : initializedLater.Contains(f.AccessorName)
                    ? _types.GetDefaultTerm(f.Type)
                    : ZeroFieldTerm(targetType, f, $"'{objCreate.Syntax}'");
            AskMemberFacts(targetType, f, fieldTerm, new DeconstructionSite(objCreate.Syntax, gamma, emitObligations, 0));
            args.Add(fieldTerm);
        }
        return args;
    }

    /// <summary>The generated constructor of a constrained struct throws unless IsValid holds: that is checked here.</summary>
    private void CheckConstrainedStructValidity(IObjectCreationOperation objCreate, SmtTypedTerm constructed, string gamma, bool emitObligations)
    {
        var targetType = objCreate.Type!;
        if (ChecksThrowingOperations(emitObligations) && VerifiableSymbolHelpers.IsConstrainedStruct(targetType) &&
            objCreate.Constructor is { Parameters.Length: 1 })
        {
            // The generated positional constructor throws ArgumentOutOfRangeException unless IsValid holds (#145).
            var prevBoundary = _validityBoundary;
            _validityBoundary = $"'new {targetType.Name}(...)' throws unless {targetType.Name}.IsValid holds";
            try
            {
                EmitValueInvariantObligations(constructed, gamma, objCreate.Syntax.GetLocation());
            }
            finally
            {
                _validityBoundary = prevBoundary;
            }
        }
    }
}
