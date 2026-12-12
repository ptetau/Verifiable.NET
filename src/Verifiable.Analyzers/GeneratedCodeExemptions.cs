using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Shared;

/// <summary>
/// The one list of Verifiable generator output that the analyzers do not prove (#332). Everything else a Verifiable
/// generator writes (<see cref="ProvedHintSuffixes"/>) is analysed and proved like code the project wrote: the gatekeeper and
/// the prover check it, a <c>[Verifiable]</c> member there that does not prove fails the build, and its <c>Checked</c>
/// entry (which other assemblies believe) is written only because the build proved it. A generator is not trusted to be
/// right; its output is checked.
/// <para>
/// An entry here is a reviewed decision, enforced by <c>GeneratedCodeExemptionTests</c>, which fails when the list changes
/// or a generator writes a file the list does not classify. Exempt code is never recorded as <c>Checked</c> for other
/// assemblies (<c>ContractMetadataGenerator.ForGeneratedSource</c>), and verified code relies on it only where the analyzer
/// models it by its meaning (<see cref="ExemptionKind.ConstrainedStructTemplate"/>) or where it is a <c>[PureAxiom]</c>.
/// </para>
/// </summary>
internal static class GeneratedCodeExemptions
{
    /// <summary>Why a kind of generator output is left out of proof.</summary>
    internal enum ExemptionKind
    {
        /// <summary>
        /// The fixed members <c>RefinedStructEmitter</c> writes for a <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c>
        /// struct. The prover models them by their meaning, not their bodies (<c>From</c> builds the value under
        /// <c>IsValid</c>, the widening and the relational operators read <c>Value</c>, the positional constructor requires
        /// <c>IsValid</c>), and their bodies use what verified code may not: the run-time guard throws
        /// (<c>__CheckValid</c>), <c>ReadUnchecked</c> reads through <c>Unsafe.Add</c>, the nested JSON converter calls
        /// System.Text.Json. That is sound only while no code but the template and the type's own proved <c>IsValid</c>
        /// runs in them, and the underlying type is .NET's (<see cref="TemplateUserCodeReason"/>): an instance initializer of
        /// the project's part runs in the positional constructor, and the template's <c>CompareTo</c>, <c>ToString</c> and
        /// converter call the underlying type's members. When code of the project does run in them, they are still not
        /// proved and are not modelled either: verified code may not rely on them, and the generator writes no
        /// <c>[PureAxiom]</c> and no <c>Generated</c> entry for them. Other assemblies rely on these members only through
        /// their <c>Generated</c> entries, never <c>Checked</c> ones.
        /// </summary>
        ConstrainedStructTemplate,

        /// <summary>
        /// Shell-side code at the boundary: the <c>[InboundPort]</c> DTOs, gates and ports (mutable DTOs, a list of
        /// violations, untrusted input) and the <c>[Effects]</c> dispatch (I/O through the shell, async). It is not proved,
        /// and verified code may not rely on it: a call from verified code is refused unless the member is a
        /// <c>[PureAxiom]</c> (the effect factories).
        /// </summary>
        Boundary,
    }

    /// <summary>One kind of generator output left out of proof: the end of its hint name, who writes it, and why.</summary>
    internal sealed class Exemption
    {
        public Exemption(string hintSuffix, string generator, ExemptionKind kind)
        {
            HintSuffix = hintSuffix;
            Generator = generator;
            Kind = kind;
        }

        /// <summary>The end of the hint name of the files of this kind.</summary>
        public string HintSuffix { get; }

        /// <summary>The generator that writes them.</summary>
        public string Generator { get; }

        /// <summary>Why they are not proved (see <see cref="ExemptionKind"/>).</summary>
        public ExemptionKind Kind { get; }
    }

    /// <summary>The exempt output, by the end of its hint name. Keep it short: each entry widens what is trusted.</summary>
    internal static readonly ImmutableArray<Exemption> Exempt =
    [
        new(".Refined.g.cs", "TypeAliasGenerator (RefinedStructEmitter)", ExemptionKind.ConstrainedStructTemplate),
        new(".TypeAlias.g.cs", "TypeAliasGenerator (RefinedStructEmitter)", ExemptionKind.ConstrainedStructTemplate),
        new(".InboundPort.g.cs", "InboundPortGenerator", ExemptionKind.Boundary),
        new(".Gate.g.cs", "InboundPortGenerator", ExemptionKind.Boundary),
        new(".Effects.g.cs", "EffectsGenerator", ExemptionKind.Boundary),
    ];

    /// <summary>
    /// Generator output that is proved like the project's own code: the <c>[MapTo]</c> projections, the
    /// <c>[EffectiveFrom]</c> dispatchers and the <c>[ValueTable]</c> lookups.
    /// </summary>
    internal static readonly ImmutableArray<string> ProvedHintSuffixes = [".MapTo.g.cs", ".Dated.g.cs", ".ValueTable.g.cs"];

    /// <summary>Generator output that holds only <c>[assembly: VerifiableContractMetadata]</c> entries, no code.</summary>
    internal const string MetadataHintSuffix = ".ContractMetadata.g.cs";

    /// <summary>The end of every hint name a Verifiable generator gives a file.</summary>
    internal static readonly ImmutableArray<string> AllHintSuffixes =
        [.. ExemptHintSuffixes(), .. ProvedHintSuffixes, MetadataHintSuffix];

    /// <summary>The exemption of the generator file at <paramref name="path"/>, by the end of its name, or null when it is proved.</summary>
    internal static Exemption? Find(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var name = path!;
        return name.EndsWith(MetadataHintSuffix, StringComparison.Ordinal)
            ? null
            : Exempt.FirstOrDefault(e => name.EndsWith(e.HintSuffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Why code that is not the template's runs inside the template members of the constrained struct
    /// <paramref name="type"/> over <paramref name="underlying"/> (#332), or null when only the template and the type's own
    /// proved <c>IsValid</c> do. Then the members are not the generator's fixed template: the analyzer does not model them
    /// by their meaning, and the generator records no <c>Generated</c> entry and no <c>[PureAxiom]</c> for them.
    /// <list type="bullet">
    /// <item>The underlying type, or a type argument of it, is not .NET's: the generated <c>CompareTo</c>, <c>ToString</c>
    /// and its format overloads, the compiler's <c>Equals</c> and <c>GetHashCode</c> and the JSON converter call its members.</item>
    /// <item>An <c>IsValid</c> is not proved (<paramref name="isProved"/>): <c>From</c>, <c>TryFrom</c> and the positional
    /// constructor run it.</item>
    /// <item>A part the project wrote (a declaration not in <paramref name="isTemplate"/>) gives an instance field or
    /// property an initializer: in a record struct, every instance initializer runs in the positional constructor, which
    /// the template declares, so <c>From</c>, <c>TryFrom</c> and <c>new T(value)</c> run it.</item>
    /// <item>A part the project wrote implements <c>IComparable&lt;T&gt;.CompareTo</c> explicitly, so a call through the
    /// interface the template declares runs it instead of the template's <c>CompareTo</c>.</item>
    /// </list>
    /// </summary>
    internal static string? TemplateUserCodeReason(
        INamedTypeSymbol type,
        ITypeSymbol underlying,
        Func<SyntaxTree, bool> isTemplate,
        Func<ISymbol, bool> isProved,
        CancellationToken cancellationToken = default)
    {
        if (!IsFrameworkThroughout(underlying))
        {
            return $"its underlying type '{underlying.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not .NET's, and the " +
                "generated CompareTo and ToString, the compiler's Equals and GetHashCode and the JSON converter run its members, which are not proved there";
        }

        foreach (var member in type.GetMembers())
        {
            if (member.Name == "IsValid" && member is IMethodSymbol && !isProved(member))
            {
                return "its IsValid is not proved, and From, TryFrom and the generated constructor run it";
            }

            if (UserCodeOfMember(member, isTemplate, cancellationToken) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>The user code of <paramref name="member"/> (a part not in <paramref name="isTemplate"/>) that runs inside a template member.</summary>
    private static string? UserCodeOfMember(ISymbol member, Func<SyntaxTree, bool> isTemplate, CancellationToken cancellationToken)
    {
        if (member is IMethodSymbol method &&
            method.ExplicitInterfaceImplementations.Any(i => i.ContainingType.OriginalDefinition.ToDisplayString() == "System.IComparable<T>"))
        {
            return $"the project's part implements '{method.Name}' explicitly, which runs instead of the generated CompareTo through IComparable";
        }

        if (member.IsStatic)
        {
            return null;
        }

        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            if (!isTemplate(reference.SyntaxTree) &&
                reference.GetSyntax(cancellationToken) is VariableDeclaratorSyntax { Initializer: not null } or PropertyDeclarationSyntax { Initializer: not null })
            {
                return $"the initializer of '{member.Name}' in the project's part runs in the generated positional constructor, which From and TryFrom call";
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="type"/> and every type argument and element type in it are .NET's.</summary>
    private static bool IsFrameworkThroughout(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => IsFrameworkThroughout(array.ElementType),
        INamedTypeSymbol named => CheckedCodeRules.IsFramework(named) && named.TypeArguments.All(IsFrameworkThroughout),
        _ => false,
    };

    private static ImmutableArray<string> ExemptHintSuffixes()
    {
        var builder = ImmutableArray.CreateBuilder<string>(Exempt.Length);
        foreach (var exemption in Exempt)
        {
            builder.Add(exemption.HintSuffix);
        }

        return builder.ToImmutable();
    }
}
