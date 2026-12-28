using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Validity rules (TypeAlias <c>IsValid</c>, <c>[Invariant]</c>, closed enums) are assumed where a value
/// enters a method (parameter, call result, element, field). They are proved here where a value
/// leaves into such a boundary: a call argument, a returned <c>T?</c> or array, a constructor's
/// <c>Spec.Requires</c>.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>When set, validity obligations are reported as preconditions of a call argument.</summary>
    private string? _validityBoundary;

    /// <summary>When set, added to the description of a validity obligation (which keeps its kind).</summary>
    private string? _validityNote;

    /// <summary>The variables each loop carries round that have type rules, by loop header: checked on every back edge.</summary>
    private readonly Dictionary<Microsoft.CodeAnalysis.FlowAnalysis.BasicBlock, List<ISymbol>> _loopCarriedRuleVars = new();

    /// <summary>
    /// A loop assumes at its head that every value it carries round keeps its type's rules (they are its implicit
    /// invariant), so each one must have them on entry and after every pass (#145). Before, a local set in the loop to
    /// a value nobody checked (<c>a = new Account(x)</c>) was assumed valid at the head.
    /// </summary>
    private void EmitLoopCarriedValidity(ISymbol sym, SmtTypedTerm value, string gamma, Location loc, string when)
    {
        var prevNote = _validityNote;
        _validityNote = $"'{sym.Name}' is carried round the loop, which assumes it keeps the rules of '{value.Type.Name}', {when}";
        try
        {
            if (IsAssumedNonDefaultArray(value.Type) && _types.TryGetSequenceInfo(value.Type, out _, out var seqId, out _, out _))
            {
                AddValidityObligation("TypeInvariant", $"initialized ImmutableArray '{sym.Name}'", loc, gamma,
                    IsNotDefaultArray(seqId, value.Term), $"'{sym.Name}' must be an initialized ImmutableArray, not default.");
            }

            EmitValueInvariantObligations(value, gamma, loc);
        }
        finally
        {
            _validityNote = prevNote;
        }
    }

    /// <summary>With the setting on, every <c>ImmutableArray</c> that is taken from a type's facts is assumed initialized.</summary>
    private bool IsAssumedNonDefaultArray(ITypeSymbol type) =>
        _nonDefaultImmutableArrays && _types.TryGetSequenceInfo(type, out _, out _, out _, out var isImmArr) && isImmArr;

    /// <summary>While non-empty, assertions are wrapped as universally quantified over these Int variables.</summary>
    private readonly List<string> _assertionBinders = new();

    /// <summary>The element term of the innermost binder: it mentions every binder, so it triggers instantiation.</summary>
    private readonly List<string> _assertionPatterns = new();

    /// <summary>
    /// Quantified "every element is valid" assumptions for sequences that entered from outside. They are kept out of
    /// the shared assertions (a quantifier there makes every premise check harder) and added only to the proofs of
    /// element-validity obligations and of the checks inside a quantifier's lambda, where an element read has no fact of
    /// its own.
    /// </summary>
    private readonly List<(string Term, string Assertion)> _deferredSequenceAssumptions = new();

    /// <summary>
    /// Bounds the nesting of collections inside collections (or inside recursive records) that is quantified over. A
    /// check that would go deeper is refused (<see cref="RefuseUncheckedPart"/>); an assumption that would is left out.
    /// </summary>
    private int _validityNesting;
    private const int MaxValidityNesting = 3;

    /// <summary>
    /// True when a value of this type is assumed to satisfy a validity rule somewhere inside it. This walks the same parts
    /// as <c>EmitTypeAssumptionsCore</c> (nullable payloads, sequence elements, dictionary values, Result payloads, the
    /// fields of a record, struct or tuple, generic or not), so that every rule assumed of a value is also checked where
    /// the value is handed on (#145).
    /// </summary>
    private bool HasValidityRule(ITypeSymbol type, HashSet<ITypeSymbol>? visited = null)
    {
        visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!visited.Add(type)) return false;

        if (SmtTypeSystem.TryGetConstrainedUnderlying(type, out _) ||
            SmtTypeSystem.GetInvariantMembers(type).Count > 0 ||
            IsClosedEnum(type, out _, out _))
        {
            return true;
        }

        if (_types.TryGetNullableInfo(type, out _, out _, out var inner))
        {
            return HasValidityRule(inner!, visited);
        }

        if (_types.TryGetSequenceInfo(type, out _, out _, out var elem, out _))
        {
            return HasValidityRule(elem!, visited);
        }

        if (_types.TryGetDictionaryInfo(type, out _, out _, out _, out var valType))
        {
            return HasValidityRule(valType!, visited);
        }

        if (type is INamedTypeSymbol named &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal))
        {
            return HasValidityRule(named.TypeArguments[0], visited);
        }

        return _types.TryGetComposite(type, out var comp) && comp!.Fields.Any(f => HasOwnFact(f, out _) || HasValidityRule(f.Type, visited)) ||
               _types.CasesOf(type).Any(c => HasValidityRule(c.Symbol, visited));
    }

    /// <summary>
    /// Nullable payloads, sequence elements and Result payloads. Returns true when the value was handled here
    /// and the caller has nothing more to check.
    /// </summary>
    private bool TryEmitCompoundValidity(SmtTypedTerm value, string gamma, Location loc)
    {
        if (_types.TryGetNullableInfo(value.Type, out _, out var optId, out var inner) &&
            !IsClosedEnum(inner!, out _, out _))
        {
            if (HasValidityRule(inner!))
            {
                EmitValueInvariantObligations(
                    new SmtTypedTerm($"(opt-val-{optId} {value.Term})", inner!),
                    CombineAnd(gamma, $"(not (= {value.Term} opt-none-{optId}))"),
                    loc);
            }
            return true;
        }

        if (_types.TryGetSequenceInfo(value.Type, out _, out var seqId, out var elemType, out _))
        {
            if (HasValidityRule(elemType!))
            {
                EmitSequenceElementValidity(value, seqId, elemType!, gamma, loc);
            }
            return true;
        }

        if (_types.TryGetDictionaryInfo(value.Type, out _, out var dictId, out var keyType, out var valType))
        {
            if (HasValidityRule(valType!))
            {
                EmitDictionaryValueValidity(value, dictId, keyType!, valType!, gamma, loc);
            }
            return true;
        }

        if (value.Type is INamedTypeSymbol named &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
            _types.TryGetComposite(named, out var resComp))
        {
            if (HasValidityRule(named.TypeArguments[0]))
            {
                var isSuccess = $"({resComp!.Fields.First(f => f.Name == "IsSuccess").AccessorName} {value.Term})";
                var valField = resComp.Fields.First(f => f.Name == "Value");
                EmitValueInvariantObligations(
                    new SmtTypedTerm($"({valField.AccessorName} {value.Term})", valField.Type),
                    CombineAnd(gamma, isSuccess),
                    loc);
            }
            return true;
        }

        return false;
    }

    private void EmitSequenceElementValidity(SmtTypedTerm seq, int seqId, ITypeSymbol elemType, string gamma, Location loc)
    {
        var idx = $"__ver_vi_{++_quantifierCounter}";
        EmitQuantifiedValidity(seq, idx, "Int",
            new SmtTypedTerm($"(select (seq_elems_{seqId} {seq.Term}) {idx})", elemType),
            $"(and (>= {idx} 0) (< {idx} (seq_count_{seqId} {seq.Term})))",
            gamma, loc,
            $"every element of the {seq.Type.Name} is valid",
            $"Every element of a {seq.Type.Name} must satisfy the validity rules of its element type, because callers assume them.");
    }

    private void EmitDictionaryValueValidity(SmtTypedTerm dict, int dictId, ITypeSymbol keyType, ITypeSymbol valType, string gamma, Location loc)
    {
        var key = $"__ver_vk_{++_quantifierCounter}";
        EmitQuantifiedValidity(dict, key, _types.GetSort(keyType),
            new SmtTypedTerm($"(select (map_data_{dictId} {dict.Term}) {key})", valType),
            $"(select (map_has_{dictId} {dict.Term}) {key})",
            gamma, loc,
            $"every value of the {dict.Type.Name} is valid",
            $"Every value of a {dict.Type.Name} must satisfy the validity rules of its value type, because callers assume them.");
    }

    /// <summary>The validity rules of <paramref name="elem"/> hold for every <paramref name="binder"/> in <paramref name="inRange"/>.</summary>
    private void EmitQuantifiedValidity(SmtTypedTerm container, string binder, string binderSort, SmtTypedTerm elem, string inRange,
        string gamma, Location loc, string description, string reason)
    {
        // The reader of the value reads one collection at a time and assumes the rules of each item it reads, at any
        // depth; a quantifier per level past this many is more than the solver can take (#320).
        if (_validityNesting >= MaxValidityNesting)
        {
            RefuseUncheckedPart($"that {description}", loc,
                $"it is a collection nested more than {MaxValidityNesting.ToString(CultureInfo.InvariantCulture)} collections deep inside the value, and the rules of the items of collections that deep are not checked",
                "Fix: Nest fewer collections, for example by giving an inner collection a record type of its own whose rules say what its items must be.");
            return;
        }

        var collected = new List<string>();
        var prevObligations = _quantifierObligations;
        _quantifierObligations = collected;
        _inQuantifierDepth++;
        _validityNesting++;
        _binderSorts[binder] = binderSort;
        try
        {
            EmitValueInvariantObligations(elem, "true", loc);
        }
        finally
        {
            _binderSorts.Remove(binder);
            _validityNesting--;
            _inQuantifierDepth--;
            _quantifierObligations = prevObligations;
        }

        if (collected.Count == 0) return;

        var body = collected.Count == 1 ? collected[0] : "(and " + string.Join(" ", collected) + ")";
        var obligationCount = _obligations.Count;
        AddValidityObligation(
            "TypeInvariant",
            description,
            loc,
            gamma,
            $"(forall (({binder} {binderSort})) (=> {inRange} {body}))",
            reason);

        AddDeferredSequenceFacts(obligationCount);
    }

    /// <summary>
    /// Gives each obligation from <paramref name="first"/> on the "every element is valid" facts of the sequences it names.
    /// </summary>
    private void AddDeferredSequenceFacts(int first)
    {
        for (var i = first; i < _obligations.Count; i++)
        {
            var added = _obligations[i];
            var extra = _deferredSequenceAssumptions
                .Where(d => added.ScriptPreamble.Contains(d.Term, StringComparison.Ordinal) ||
                            added.GoalTerm.Contains(d.Term, StringComparison.Ordinal))
                .Select(d => d.Assertion)
                .ToList();
            if (extra.Count > 0)
            {
                _obligations[i] = added with { ScriptPreamble = added.ScriptPreamble + "\n" + string.Join("\n", extra) };
            }
        }
    }

    /// <summary>A nullable element or field present in a valid value carries a valid payload.</summary>
    private bool TryEmitNullableOnDemandAssumptions(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (!_types.TryGetNullableInfo(element.Type, out _, out var optId, out var inner)) return false;
        if (HasValidityRule(inner!))
        {
            EmitOnDemandElementAssumptions(
                CombineAnd(guardCond, $"(not (= {element.Term} opt-none-{optId}))"),
                new SmtTypedTerm($"(opt-val-{optId} {element.Term})", inner!),
                loc);
        }
        return true;
    }

    /// <summary>A collection type that the nullable annotations say is not null.</summary>
    private bool IsNotNullCollection(ITypeSymbol type) =>
        type.NullableAnnotation == NullableAnnotation.NotAnnotated && TryGetCollectionCount(type, out _);

    /// <summary>
    /// Mirror of the element assumptions: every element of a sequence that enters from outside (parameter, call
    /// result, field) is valid. Emitted as one quantified assertion, so that the same fact can be proved on exit.
    /// </summary>
    private void EmitSequenceElementAssumptions(SmtTypedTerm seq, int seqId, ITypeSymbol elemType, string? guardCond, Location loc)
    {
        if (!(HasValidityRule(elemType) || IsAnnotatedNonNullReference(elemType) || IsNotNullCollection(elemType))) return;
        var idx = $"__ver_va_{++_quantifierCounter}";
        var inRange = $"(and (>= {idx} 0) (< {idx} (seq_count_{seqId} {seq.Term})))";
        EmitQuantifiedAssumptions(seq, idx, "Int",
            new SmtTypedTerm($"(select (seq_elems_{seqId} {seq.Term}) {idx})", elemType),
            guardCond is null ? inRange : CombineAnd(guardCond, inRange), loc);
    }

    /// <summary>Mirror of <see cref="EmitDictionaryValueValidity"/>: every value of a dictionary that enters from outside is valid.</summary>
    private void EmitDictionaryValueAssumptions(SmtTypedTerm dict, int dictId, ITypeSymbol keyType, ITypeSymbol valType, string? guardCond, Location loc)
    {
        if (!HasValidityRule(valType)) return;
        var key = $"__ver_vka_{++_quantifierCounter}";
        var present = $"(select (map_has_{dictId} {dict.Term}) {key})";
        EmitQuantifiedAssumptions(dict, key, _types.GetSort(keyType),
            new SmtTypedTerm($"(select (map_data_{dictId} {dict.Term}) {key})", valType),
            guardCond is null ? present : CombineAnd(guardCond, present), loc);
    }

    private void EmitQuantifiedAssumptions(SmtTypedTerm container, string binder, string binderSort, SmtTypedTerm elem, string guard, Location loc)
    {
        if (_validityNesting >= MaxValidityNesting) return;

        var outermost = _assertionBinders.Count == 0;
        var assertionMark = _assertions.Count;
        var declMark = _decls.Count;
        var defineMark = _defines.Count;
        var premiseMark = _premises.Count;
        var errorMark = _errors.Count;
        var prevObligations = _quantifierObligations;
        _quantifierObligations = new List<string>();
        _assertionBinders.Add(binder);
        _assertionPatterns.Add(elem.Term);
        _inQuantifierDepth++;
        _validityNesting++;
        _binderSorts[binder] = binderSort;
        try
        {
            EmitOnDemandElementAssumptions(guard, elem, loc);
        }
        finally
        {
            _binderSorts.Remove(binder);
            _validityNesting--;
            _inQuantifierDepth--;
            _assertionBinders.RemoveAt(_assertionBinders.Count - 1);
            _assertionPatterns.RemoveAt(_assertionPatterns.Count - 1);
            _quantifierObligations = prevObligations;
        }

        // Under the binder no fresh constants can be defined; if the predicate needed one, keep only the
        // on-demand assumption made at each indexing.
        if (_errors.Count != errorMark)
        {
            _errors.RemoveRange(errorMark, _errors.Count - errorMark);
            _assertions.RemoveRange(assertionMark, _assertions.Count - assertionMark);
            _assertionKinds.RemoveRange(assertionMark, _assertionKinds.Count - assertionMark);
            _decls.RemoveRange(declMark, _decls.Count - declMark);
            _defines.RemoveRange(defineMark, _defines.Count - defineMark);
            _premises.RemoveRange(premiseMark, _premises.Count - premiseMark);
        }
        else if (outermost)
        {
            for (var i = assertionMark; i < _assertions.Count; i++)
            {
                _deferredSequenceAssumptions.Add((container.Term, _assertions[i]));
            }
            _assertions.RemoveRange(assertionMark, _assertions.Count - assertionMark);
            _assertionKinds.RemoveRange(assertionMark, _assertionKinds.Count - assertionMark);
            _premises.RemoveRange(premiseMark, _premises.Count - premiseMark);
        }
    }

    /// <summary>Same as <c>AddObligation</c>, but reports as a precondition when a call boundary is being checked.</summary>
    private void AddValidityObligation(
        string kind,
        string description,
        Location location,
        string gamma,
        string goalTerm,
        string? reason = null,
        Location? contractLocation = null,
        string? contractLocationLabel = null,
        string? resultSmtTerm = null,
        IReadOnlyList<GoalClauseInfo>? goalClauses = null)
    {
        if (_inQuantifierDepth > 0 && _quantifierObligations is not null)
        {
            _quantifierObligations.Add(gamma == "true" ? goalTerm : $"(=> {gamma} {goalTerm})");
            return;
        }

        if (_validityBoundary is not null)
        {
            kind = "Precondition";
            description = $"{description} ({_validityBoundary})";
        }
        else if (_validityNote is not null)
        {
            // The build's one-line message shows the reason where there is one, so the note goes on both.
            var note = $" ({_validityNote})";
            description += note;
            reason = reason is null ? null : reason + note;
        }

        AddObligation(kind, description, location, gamma, goalTerm, reason,
            contractLocation, contractLocationLabel, resultSmtTerm, goalClauses);
    }

    // Declared by .NET, by its assembly's identity, not by its namespace (#250).
    private static bool IsFrameworkMethod(IMethodSymbol method) =>
        method.DeclaringSyntaxReferences.Length == 0 && Verifiable.Shared.CheckedCodeRules.IsFramework(method);

    /// <summary>The callee assumes each parameter satisfies its type's validity rules, so the argument must.</summary>
    private void EmitArgumentValidityObligations(IMethodSymbol method, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc)
    {
        if (IsFrameworkMethod(method)) return;

        for (var i = 0; i < method.Parameters.Length && i < args.Count; i++)
        {
            var p = method.Parameters[i];
            if (p.RefKind == RefKind.Out) continue;
            // A bare closed enum parameter is checked by the caller of this method.
            if (IsClosedEnum(p.Type, out _, out _)) continue;
            if (!HasValidityRule(args[i].Type)) continue;

            var prev = _validityBoundary;
            _validityBoundary = $"argument '{p.Name}' of '{method.ContainingType?.Name}.{method.Name}'";
            try
            {
                EmitValueInvariantObligations(args[i], gamma, loc);
            }
            finally
            {
                _validityBoundary = prev;
            }
        }
    }

    /// <summary>
    /// An instance method assumes <c>this</c> keeps its type's validity rules (see <c>LowerCore</c>), so the receiver of a
    /// call must, like an argument (#145). A constructor's receiver is the object being built, which is not assumed
    /// valid, and a compiler-written member (a record's <c>Equals</c>, <c>ToString</c>) assumes nothing.
    /// </summary>
    private void EmitReceiverValidityObligations(IMethodSymbol method, SmtTypedTerm? receiver, string gamma, Location loc)
    {
        if (receiver is null || method.IsStatic || method.MethodKind == MethodKind.Constructor ||
            method.IsImplicitlyDeclared || IsFrameworkMethod(method))
        {
            return;
        }

        CheckReceiverParts(method, receiver, gamma, loc);
        if (!HasValidityRule(receiver.Type))
        {
            return;
        }

        var prev = _validityBoundary;
        _validityBoundary = $"receiver of '{method.ContainingType?.Name}.{method.Name}'";
        try
        {
            EmitValueInvariantObligations(receiver, gamma, loc);
        }
        finally
        {
            _validityBoundary = prev;
        }
    }

    /// <summary>
    /// A constructor call is a call: its <c>Spec.Requires</c> must hold, and an explicit constructor body
    /// assumes its parameters are valid like any method.
    /// </summary>
    private void CheckConstructorCall(IObjectCreationOperation objCreate, IReadOnlyList<SmtTypedTerm?> argsByOrdinal, string gamma, bool requiresAlreadyChecked = false)
    {
        var ctor = objCreate.Constructor;
        // A constructor of another assembly is checked against the preconditions its metadata exports (#104).
        if (ctor is null ||
            (!HasExplicitConstructorBody(ctor) && !CrossAssemblyContractCache.HasRequires(_compilation, ctor))) return;
        if (argsByOrdinal.Any(a => a is null)) return;

        var args = argsByOrdinal.Select(a => a!).ToList();
        var loc = objCreate.Syntax.GetLocation();
        EmitArgumentValidityObligations(ctor, args, gamma, loc);
        if (!requiresAlreadyChecked) CheckMethodRequires(ctor, null, args, gamma, loc);
    }

    private static bool HasExplicitConstructorBody(IMethodSymbol ctor) =>
        ctor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ConstructorDeclarationSyntax);
}
