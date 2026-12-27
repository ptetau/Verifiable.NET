using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The one answer to "can a value of this type with a rule only come to exist through its construction check, and never
/// change afterwards?" (#366). <c>VER010</c> reports its reasons, and the entry guard may stop at a type that passes, so
/// whatever is not known is a reason. A type of this compilation is read from its source; a type of another assembly
/// passes only when its build recorded that it does (<see cref="Kind"/>).
/// </summary>
internal static partial class RuledShape
{
    /// <summary>
    /// The entry kind. Its <c>Field</c> is <see cref="BuiltRecord"/> for a type with a rule that passes, and
    /// <see cref="FixedRecord"/> for a type whose content cannot change. No entry means no.
    /// </summary>
    internal const string Kind = "Shape";

    internal const string BuiltRecord = "built";

    internal const string FixedRecord = "fixed";

    private const string JsonConstructor = "System.Text.Json.Serialization.JsonConstructorAttribute";

    private const string JsonInclude = "System.Text.Json.Serialization.JsonIncludeAttribute";

    private const string DataContract = "System.Runtime.Serialization.DataContractAttribute";

    private const string Verifiable = "Verifiable.Contracts.VerifiableAttribute";

    private const string Effects = "Verifiable.Contracts.EffectsAttribute";

    private const string Unverifiable = "Verifiable.Contracts.UnverifiableAttribute";

    private const string Candidate = "Verifiable.Contracts.VerifiableCandidateAttribute";

    internal static ShapeAnswer Of(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var reasons = new List<ShapeReason>();
        // The definition is judged with its type arguments fixed: whoever asks of a constructed type has them judged here.
        if (!SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition))
        {
            AddArgumentReasons(compilation, type, reasons);
            type = type.OriginalDefinition;
        }

        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            AddSourceReasons(compilation, type, reasons, cancellationToken);
        }
        else if (!IsRecorded(type, BuiltRecord))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.UnrecordedLibrary,
                "the build of its library did not record that it has this form, so it cannot be known: in that library, mark it " +
                "`[Verifiable]`, write the form there until `VER010` says nothing, and build it with this version of Verifiable",
                Refuses: false));
        }

        if (IsStructWithoutJsonConstructor(compilation, type))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.StructWithoutJsonConstructor,
                "JSON makes the struct without a constructor: mark a `public` constructor `[JsonConstructor]`", Refuses: true));
        }

        if (type.IsSerializable || HasAttribute(type, DataContract))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.SerializerSkipsConstructors,
                "`[Serializable]` and `[DataContract]` let a serializer fill its fields without a constructor: remove the attribute",
                Refuses: false));
        }

        return new ShapeAnswer([.. reasons.Distinct()], type.IsValueType, type.IsValueType && DefaultMayBreakAPart(type));
    }

    private static bool DefaultMayBreakAPart(INamedTypeSymbol type)
    {
        var strict = new CageEntrySettings(ClosedEnums: true, NonDefaultArrays: true);
        // An alias's part is asked of its type: a generator's view has no `Value` yet.
        var alias = StorageAnalysis.TryGetConstrainedUnderlying(type, out var underlying, out _);
        return alias && StorageAnalysis.DefaultMayBreakAFact(type, underlying!, strict) ||
            StorageAnalysis.InstanceFields(type).Select(f => f.AssociatedSymbol ?? f)
                .Any(member => (!alias || !IsAliasValue(member)) && StorageAnalysis.DefaultMayBreakAFact(member, StoredType(member), strict));
    }

    private static ITypeSymbol StoredType(ISymbol member) => member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type;

    /// <summary>Whether the build of the assembly of <paramref name="type"/> recorded <paramref name="record"/> of it.</summary>
    private static bool IsRecorded(INamedTypeSymbol type, string record) =>
        type.OriginalDefinition.GetDocumentationCommentId() is { } id &&
        CheckedCodeRules.BelievedEntries(type.ContainingAssembly).Any(entry =>
            entry.ConstructorArguments[1].Value is Kind &&
            string.Equals(entry.ConstructorArguments[0].Value as string, id, StringComparison.Ordinal) &&
            entry.NamedArguments.Any(a => string.Equals(a.Key, "Field", StringComparison.Ordinal) && record.Equals(a.Value.Value)));

    private static bool IsStructWithoutJsonConstructor(Compilation compilation, INamedTypeSymbol type) =>
        type.IsValueType && !IsAlias(type) && compilation.GetTypeByMetadataName(JsonConstructor) is not null &&
        // A source-generated context cannot call a private constructor. JSON runs a struct's own `new()`, which is checked.
        !type.InstanceConstructors.Any(c => c is { IsImplicitlyDeclared: false, DeclaredAccessibility: Accessibility.Public } &&
            (c.Parameters.IsEmpty || HasAttribute(c, JsonConstructor)));

    private static bool HasAttribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), name, StringComparison.Ordinal));

    /// <summary>A constrained type: its generated constructor runs its <c>IsValid</c>.</summary>
    private static bool IsAlias(INamedTypeSymbol type) => StorageAnalysis.TryGetConstrainedUnderlying(type, out _, out _);

    /// <summary>Whether the type has a rule this build proves.</summary>
    internal static bool HasAProvedRule(Compilation compilation, INamedTypeSymbol type)
    {
        var context = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);
        return StorageAnalysis.GetInvariantMembers(type).Any(rule => TrustClassifier.Classify(rule, context) == TrustClass.ProvedHere);
    }

    /// <summary>
    /// A type's construction check runs every <c>[Invariant]</c> rule, so one that is not proved keeps the walk, however
    /// many are proved. An alias's constructor runs only <c>IsValid</c>, so an <c>[Invariant]</c> rule of an alias keeps it.
    /// </summary>
    private static void AddRuleReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons)
    {
        var alias = StorageAnalysis.TryGetConstrainedUnderlying(type, out var underlying, out _);
        if (!alias && !HasAProvedRule(compilation, type))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.NoProvedRule, "it has no `[Invariant]` rule that this build proves", Refuses: false));
            return;
        }

        var invariants = StorageAnalysis.GetInvariantMembers(type);
        if (alias && invariants.Count > 0)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.AliasInvariantRule,
                $"an alias's constructor runs only `IsValid`, never the rule `{invariants[0].Name}`: put its condition in `IsValid`",
                Refuses: false));
        }

        var context = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);
        var rules = alias ? invariants.Concat(IsValidOf(type, underlying!)) : invariants;
        foreach (var rule in rules.Where(rule => !StandsForTheCheck(rule, alias ? type : null, context)))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.UnprovedRule,
                $"the rule `{rule.ContainingType.Name}.{rule.Name}` is not proved, so the construction check does not stand for it: prove it",
                Refuses: false));
        }
    }

    private static IEnumerable<ISymbol> IsValidOf(INamedTypeSymbol alias, ITypeSymbol underlying) =>
        alias.GetMembers("IsValid").Where(m => m is IMethodSymbol { IsStatic: true, Parameters.Length: 1 } isValid &&
            SymbolEqualityComparer.Default.Equals(isValid.Parameters[0].Type, underlying));

    /// <summary>
    /// The generator marks an <paramref name="alias"/> <c>[Verifiable]</c>, which its own view does not show. So in both
    /// views a rule of an alias is proved unless it has no body or is marked otherwise.
    /// </summary>
    private static bool StandsForTheCheck(ISymbol rule, INamedTypeSymbol? alias, TrustContext context)
    {
        var trust = TrustClassifier.Classify(rule, context);
        return trust == TrustClass.ProvedHere ||
            alias is not null && trust is TrustClass.Unproved or TrustClass.CompilerWritten && IsProvedUnderTheAliasMark(rule, alias);
    }

    private static bool IsProvedUnderTheAliasMark(ISymbol rule, INamedTypeSymbol alias)
    {
        if (TrustClassifier.Resolve(rule) is not { } runs || runs is IMethodSymbol { IsExtern: true } or IMethodSymbol { IsPartialDefinition: true })
        {
            return false;
        }

        // The nearest mark wins: the member's own, then the alias's.
        for (var cur = runs; cur is not null && !SymbolEqualityComparer.Default.Equals(cur, alias); cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, Unverifiable) || HasAttribute(cur, Effects))
            {
                return false;
            }

            if (HasAttribute(cur, Verifiable))
            {
                return true;
            }

            if (HasAttribute(cur, Candidate))
            {
                return false;
            }
        }

        return !HasAttribute(alias, Unverifiable) && !HasAttribute(alias, Effects);
    }

    private static void AddSourceReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons,
        CancellationToken cancellationToken)
    {
        AddRuleReasons(compilation, type, reasons);
        AddDeclarationReasons(compilation, type, reasons, cancellationToken);
        AddConstructorReasons(compilation, type, reasons, cancellationToken);
        var reads = Read(compilation, type, cancellationToken);
        AddReadReasons(reads, reasons);
        AddMemberReasons(type, reads, reasons, cancellationToken);
        AddWriteReasons(compilation, type, reads, reasons, cancellationToken);
        AddContentReasons(compilation, type, reads, reasons);
    }

    private static void AddDeclarationReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons,
        CancellationToken cancellationToken)
    {
        if (HasFinalizer(type))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.Finalizer,
                "its finalizer runs on a value whose check failed, and can keep it: remove the finalizer", Refuses: true));
        }

        if (type.IsValueType)
        {
            if (!type.IsReadOnly)
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.StructNotReadOnly,
                "the struct can be assigned to as a whole: write `readonly`", Refuses: true));
            }

            return;
        }

        if (!type.IsSealed)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.NotSealed,
                "a derived class can add to it and change what the rule reads: write `sealed`, and let a class that derives from it hold one instead", Refuses: true));
        }

        if (type.BaseType is { SpecialType: not SpecialType.System_Object } parent &&
            WhyBaseIsNotCovered(compilation, type, parent, cancellationToken) is { } why)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.BaseClass, why, Refuses: true));
        }
    }

    private static bool HasFinalizer(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IMethodSymbol>().Any(m => m.MethodKind == MethodKind.Destructor);

    /// <summary>
    /// Why the check of <paramref name="type"/> does not stand for what its base classes are, or null when it does: each is
    /// an <see langword="abstract"/> class of this compilation that stores nothing and never lets <see langword="this"/> out
    /// before it is finished, as the base of a union's case. Their rules are run by the check like the type's own.
    /// </summary>
    private static string? WhyBaseIsNotCovered(Compilation compilation, INamedTypeSymbol type, INamedTypeSymbol parent,
        CancellationToken cancellationToken)
    {
        for (var cur = parent; cur is { SpecialType: not SpecialType.System_Object }; cur = cur.BaseType)
        {
            if (!SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly))
            {
                return $"its base class `{cur.Name}` is of another assembly, so what it holds and runs is not known: " +
                    $"hold the values in `{type.Name}` itself, with no base class";
            }

            if (HasFinalizer(cur))
            {
                return $"its base class `{cur.Name}` has a finalizer, which runs on a value whose check failed, and can keep it: " +
                    $"remove the finalizer from `{cur.Name}`";
            }

            if (!cur.IsAbstract)
            {
                return $"its base class `{cur.Name}` can be built on its own, where no check runs: make it `abstract`";
            }

            if (HoldsHiddenState(cur) || cur.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic))
            {
                return $"its base class `{cur.Name}` stores what the check of `{type.Name}` does not cover: declare it in each class " +
                    "that derives from it, with the rule that reads it. An `abstract` property in the base lets code read it there, " +
                    "though proved code cannot yet `new` such a class";
            }
        }

        return WhereItselfIsLetOut(compilation, parent.OriginalDefinition, cancellationToken) is { } where
            ? $"its base class lets `this` out before it has finished (in `{where}`): until then, pass `this` to nothing"
            : null;
    }
}
