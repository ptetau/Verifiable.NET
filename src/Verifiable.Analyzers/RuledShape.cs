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

    internal static ShapeAnswer Of(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var reasons = new List<string>();
        var walkOnly = new List<string>();
        // The definition is judged with its type arguments fixed: whoever asks of a constructed type has them judged here.
        if (!SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition))
        {
            AddArgumentReasons(compilation, type, reasons);
            type = type.OriginalDefinition;
        }

        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            AddSourceReasons(compilation, type, reasons, walkOnly, cancellationToken);
        }
        else if (!IsRecorded(type, BuiltRecord))
        {
            reasons.Add("the build of its library did not record that it has this form, so it cannot be known: in that library, mark it " +
                "`[Verifiable]`, write the form there until `VER010` says nothing, and build it with this version of Verifiable");
        }

        if (IsStructWithoutJsonConstructor(compilation, type))
        {
            reasons.Add("JSON makes the struct without a constructor: mark a `public` constructor `[JsonConstructor]`");
        }

        if (type.IsSerializable || HasAttribute(type, DataContract))
        {
            reasons.Add("`[Serializable]` and `[DataContract]` let a serializer fill its fields without a constructor: remove the attribute");
        }

        var strict = new CageEntrySettings(ClosedEnums: true, NonDefaultArrays: true);
        return new ShapeAnswer(
            [.. reasons.Distinct(StringComparer.Ordinal)],
            [.. walkOnly],
            type.IsValueType,
            type.IsValueType && StorageAnalysis.InstanceFields(type).Any(f => StorageAnalysis.DefaultMayBreakAFact(f.AssociatedSymbol ?? f, f.Type, strict)));
    }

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

    private static void AddSourceReasons(Compilation compilation, INamedTypeSymbol type, List<string> reasons, List<string> walkOnly,
        CancellationToken cancellationToken)
    {
        if (!IsAlias(type) && !HasAProvedRule(compilation, type))
        {
            reasons.Add("it has no `[Invariant]` rule that this build proves");
        }

        AddDeclarationReasons(type, reasons);
        AddConstructorReasons(compilation, type, reasons, cancellationToken);
        var reads = Read(compilation, type, cancellationToken);
        AddReadReasons(reads, reasons);
        AddMemberReasons(type, reads, reasons, walkOnly, cancellationToken);
        AddWriteReasons(compilation, type, reads, reasons, cancellationToken);
        AddContentReasons(compilation, type, reasons);
    }

    private static void AddDeclarationReasons(INamedTypeSymbol type, List<string> reasons)
    {
        if (type.GetMembers().OfType<IMethodSymbol>().Any(m => m.MethodKind == MethodKind.Destructor))
        {
            reasons.Add("its finalizer runs on a value whose check failed, and can keep it: remove the finalizer");
        }

        if (type.IsValueType)
        {
            if (!type.IsReadOnly)
            {
                reasons.Add("the struct can be assigned to as a whole: write `readonly`");
            }

            return;
        }

        if (!type.IsSealed)
        {
            reasons.Add("a derived class can add to it and change what the rule reads: write `sealed`");
        }

        if (type.BaseType is { SpecialType: not SpecialType.System_Object } parent)
        {
            reasons.Add($"its base class `{parent.Name}` runs code and holds state the check does not cover: move the members into `{type.Name}`");
        }
    }
}
