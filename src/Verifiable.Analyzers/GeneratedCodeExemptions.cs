using System;
using System.Collections.Generic;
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
        /// runs in them, the underlying type is one the template is built for, and the generator saw every part of the type
        /// (<see cref="TemplateUserCodeReason"/>, <see cref="UnseenPartsReason"/>): an instance initializer of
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
    /// <item>The underlying type is .NET's but not one the template is built for (<see cref="IsTemplateUnderlyingType"/>,
    /// #343): <c>Comparer&lt;T&gt;.Default</c> throws for a type that is not comparable (<c>ImmutableList&lt;int&gt;</c>), and
    /// over a type that is not sealed (<c>Exception</c>) <c>CompareTo</c>, <c>ToString</c>, <c>Equals</c> and
    /// <c>GetHashCode</c> run a derived type's overrides.</item>
    /// <item>An <c>IsValid</c> is not proved (<paramref name="isProved"/>), or is a <c>[PureAxiom]</c> or <see langword="extern"/>, whose
    /// body nothing checks (#343): <c>From</c>, <c>TryFrom</c> and the positional constructor run it.</item>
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

        if (!IsTemplateUnderlyingType(underlying))
        {
            return $"its underlying type '{underlying.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not one the template is built for " +
                "(a number, char, bool, string, Guid or a date or time type): the generated CompareTo may throw for it, and CompareTo, ToString, Equals and " +
                "GetHashCode may run a derived type's code (#343)";
        }

        foreach (var member in type.GetMembers())
        {
            if (member.Name == "IsValid" && member is IMethodSymbol isValid && (!isProved(member) || IsAssumed(isValid)))
            {
                return "its IsValid is not proved (a [PureAxiom] or extern one is assumed, not proved), and From, TryFrom and the generated constructor run it";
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

        return member.DeclaringSyntaxReferences.Any(r => !isTemplate(r.SyntaxTree) && HasInitializer(r.GetSyntax(cancellationToken)))
            ? $"the initializer of '{member.Name}' in the project's part runs in the generated positional constructor, which From and TryFrom call"
            : null;
    }

    /// <summary>
    /// The prefix of the line in the template output that says how many declarations of the type the generator saw
    /// (<see cref="TemplatePartsLine"/>): the generator sees only the project's source, not another generator's output.
    /// </summary>
    internal const string TemplatePartsPrefix = "// Verifiable: declarations of this type the generator saw: ";

    /// <summary>
    /// The line <c>RefinedStructEmitter</c> writes into the template output of <paramref name="type"/>, as the generator
    /// sees it: how many declarations the type has there (#339). A part another generator adds is invisible to the
    /// generator, which decides from what it sees whether the template runs only its own code and the proved
    /// <c>IsValid</c>, and which <c>Generated</c>/<c>Equality</c> entries and <c>[PureAxiom]</c>s it writes. The analyzer
    /// sees every part, and refuses the type when it has more than this line says (<see cref="UnseenPartsReason"/>).
    /// </summary>
    internal static string TemplatePartsLine(INamedTypeSymbol type) =>
        TemplatePartsPrefix + type.DeclaringSyntaxReferences.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Why the constrained struct <paramref name="type"/>, as the analyzer sees it (every part, from every generator), has
    /// a part its template's generator did not see, or null when it has none (#339). Each declaration is either in
    /// template output (<paramref name="isTemplate"/>) or counted among those the generator saw; a type with no template
    /// output is not the generator's, and nothing of it is trusted, so it has no reason here.
    /// </summary>
    internal static string? UnseenPartsReason(INamedTypeSymbol type, Func<SyntaxTree, bool> isTemplate, CancellationToken cancellationToken = default)
    {
        // The template of the type itself is the one whose declaration of the type carries the parts line. Another
        // template file may declare the type too, as a plain wrapper around a constrained struct nested in it (#348): the
        // generator writes nothing into that declaration but the nested type, so it is neither this type's template nor
        // a part the project wrote.
        var templates = new List<int?>();
        var others = 0;
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (!isTemplate(reference.SyntaxTree))
            {
                others++;
            }
            else if (DeclaredPartsLine(reference.GetSyntax(cancellationToken), TemplatePartsPrefix) is var line && line.Found)
            {
                templates.Add(line.Count);
            }
        }

        if (templates.Count == 0)
        {
            return null;
        }

        if (templates.Count > 1)
        {
            return $"'{type.Name}' is declared in {templates.Count} files that pass for the Verifiable template output, and only one is the generator's";
        }

        var seen = templates[0];
        return seen == others
            ? null
            : $"'{type.Name}' has a part the Verifiable generator did not see (it saw {seen?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, " +
              $"the compilation has {others.ToString(System.Globalization.CultureInfo.InvariantCulture)}): " +
              "another source generator added it, and its code may run in the generated members, which the generator modelled and recorded for other assemblies without it; " +
              "declare the whole type in the project's own source, or do not make it a [TypeAlias]/[Refined] type";
    }

    /// <summary>
    /// The prefix of the line <c>ContractMetadataGenerator</c> writes into its output for each type it writes
    /// <c>Equality</c>, <c>Copy</c>, <c>Deconstruct</c> or <c>Construct</c> entries for (#348): the type's documentation ID
    /// and how many of its declarations that may shape its state (<see cref="MayShapeState"/>) the generator saw.
    /// </summary>
    internal const string StatePartsPrefix = "// Verifiable: declarations that may shape the state of ";

    /// <summary>The line <see cref="StatePartsPrefix"/> heads, for the type <paramref name="typeId"/>.</summary>
    internal static string StatePartsLine(string typeId, int count) =>
        StatePartsPrefix + typeId + " " + count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The type IDs and counts of the lines <see cref="StatePartsLine"/> writes in <paramref name="text"/>. A count that
    /// does not parse is null; the caller then takes the type as having a part the generator did not see.
    /// </summary>
    internal static IEnumerable<(string TypeId, int? Count)> StatePartsLines(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(StatePartsPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = line.Substring(StatePartsPrefix.Length);
            var space = rest.LastIndexOf(' ');
            yield return space <= 0 ? (rest, null) : (rest.Substring(0, space), ParseCount(rest.Substring(space + 1)));
        }
    }

    /// <summary>
    /// Whether the type declaration <paramref name="declaration"/> may change what the generator records about the
    /// type's state and construction (#348): its <c>Equality</c> (the fields the compiler's <c>Equals</c> compares),
    /// <c>Copy</c> (that <c>with</c> runs the compiler's copy constructor), <c>Deconstruct</c> (the compiler's) and
    /// <c>Construct</c> entries (what each constructor stores). It may unless it declares nothing but methods of other
    /// names, static fields and properties, and nested types, with no attributes, base list or parameter list: an
    /// instance field, property or event adds state the compiler's <c>Equals</c> compares and an initializer each
    /// constructor runs, a constructor or operator is code the entries do not describe, and <c>Equals</c>,
    /// <c>GetHashCode</c>, <c>Deconstruct</c>, <c>PrintMembers</c> or an explicit interface member replaces what the
    /// compiler writes. Another generator's part that only implements a <see langword="static"/> partial method
    /// (<c>[GeneratedRegex]</c>, <c>[LoggerMessage]</c>) shapes nothing.
    /// </summary>
    internal static bool MayShapeState(SyntaxNode declaration)
    {
        if (declaration is not TypeDeclarationSyntax type)
        {
            return true;
        }

        if (type.AttributeLists.Count > 0 || type.BaseList is not null || type.ParameterList is not null)
        {
            return true;
        }

        foreach (var member in type.Members)
        {
            if (MemberMayShapeState(member))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MemberMayShapeState(MemberDeclarationSyntax member) => member switch
    {
        BaseTypeDeclarationSyntax or DelegateDeclarationSyntax => false,
        MethodDeclarationSyntax method => method.ExplicitInterfaceSpecifier is not null ||
            method.Identifier.ValueText is "Equals" or "GetHashCode" or "Deconstruct" or "PrintMembers",
        BaseFieldDeclarationSyntax or PropertyDeclarationSyntax => !IsStatic(member),
        _ => true,
    };

    private static bool IsStatic(MemberDeclarationSyntax member) =>
        member.Modifiers.Any(m => m.ValueText is "static" or "const");

    /// <summary>
    /// Why <paramref name="type"/>, as the analyzer sees it (every part, from every generator), has a declaration that may
    /// shape its state (<see cref="MayShapeState"/>) which <c>ContractMetadataGenerator</c> did not see, or null (#348).
    /// <paramref name="seen"/> is the count its line gives (null when it wrote none, or one that does not parse). The
    /// generator sees the project's source and no generator's output; the Verifiable generators' own output
    /// (<paramref name="isVerifiableOutput"/>) shapes no state of a type the project declares (a constrained struct's
    /// template is checked by <see cref="UnseenPartsReason"/>), so it is not counted.
    /// </summary>
    internal static string? UnseenStatePartsReason(INamedTypeSymbol type, int? seen, Func<SyntaxTree, bool> isVerifiableOutput, CancellationToken cancellationToken = default)
    {
        var shaping = type.DeclaringSyntaxReferences.Count(r => !isVerifiableOutput(r.SyntaxTree) && MayShapeState(r.GetSyntax(cancellationToken)));
        return seen == shaping
            ? null
            : $"'{type.Name}' has a part the Verifiable generator did not see that may add state or code ({(seen is { } n ? $"it saw {n.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "it recorded none")}, " +
              $"the compilation has {shaping.ToString(System.Globalization.CultureInfo.InvariantCulture)}): another source generator added it, and the generator recorded for other assemblies " +
              "which fields its Equals compares, how 'with' copies it, how it deconstructs and what its constructors store without it; " +
              "declare the whole type in the project's own source, or keep the other generator's part to static members and nested types";
    }

    /// <summary>
    /// The parts line (a comment starting with <paramref name="prefix"/>) that leads <paramref name="declaration"/>, the
    /// declaration of a type, and the count it gives (null when the count does not parse); not found when there is none.
    /// </summary>
    private static (bool Found, int? Count) DeclaredPartsLine(SyntaxNode declaration, string prefix)
    {
        foreach (var trivia in declaration.GetLeadingTrivia())
        {
            var text = trivia.ToString().Trim();
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return (true, ParseCount(text.Substring(prefix.Length)));
            }
        }

        return (false, null);
    }

    private static int? ParseCount(string text) =>
        int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) ? count : null;

    /// <summary>
    /// Why the template member <paramref name="method"/> of a constrained struct over <paramref name="underlying"/> is not
    /// one the template vouches for, though the generator wrote it, or null when it is (#343). Its <c>ToString</c>s call the
    /// underlying type's, which may throw where a direct call is refused:
    /// <list type="bullet">
    /// <item><c>ToString(string?)</c> and <c>ToString(string?, IFormatProvider?)</c> pass on a format the underlying type
    /// may not know (<c>FormatException</c>, <c>"Z"</c> for an <see langword="int"/>) and a provider whose code runs.</item>
    /// <item><c>ToString()</c> formats by the current culture, whose patterns may make it throw (a <c>DateTime</c>'s
    /// <c>ShortDatePattern</c> of <c>"'"</c>), unless the underlying type's <c>ToString()</c> is modelled as total: the
    /// manifest lists it with no argument gate and nothing it throws (<see langword="bool"/>, <see langword="char"/>,
    /// <c>Guid</c>, <c>TimeSpan</c>). A <see langword="string"/> alias's returns <c>Value</c> and calls nothing.</item>
    /// </list>
    /// Such a member gets no <c>Generated</c> entry, and verified code may not rely on it; it calls <c>Value</c>'s own
    /// members instead, which the prover models or refuses.
    /// </summary>
    internal static string? UntrustedTemplateMemberReason(IMethodSymbol method, ITypeSymbol underlying)
    {
        if (method.IsStatic || !string.Equals(method.Name, "ToString", StringComparison.Ordinal))
        {
            return null;
        }

        var shown = underlying.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (method.Parameters.Length > 0)
        {
            return $"the generated '{method.Name}' with a format passes it on to '{shown}.ToString', which throws FormatException for a format it does not know " +
                "and runs the format provider's code; format 'Value' instead, with a format and provider the prover models";
        }

        return underlying.SpecialType == SpecialType.System_String || HasTotalToString(underlying)
            ? null
            : $"the generated ToString() calls '{shown}.ToString()', which formats by the current culture and is not modelled as total (a culture's " +
              "patterns can make it throw); format 'Value' instead, with CultureInfo.InvariantCulture";
    }

    /// <summary>Whether the parameterless <c>ToString()</c> of <paramref name="type"/> is in the manifest with no argument gate and nothing it throws.</summary>
    private static bool HasTotalToString(ITypeSymbol type) =>
        type.GetMembers("ToString").OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0) is { } toString &&
        Verifiable.Analyzers.Bcl.BclManifest.Find(toString) is { ArgumentGate: null, Throws.Length: 0 } entry &&
        entry.Use != Verifiable.Analyzers.Bcl.BclUse.Spec;

    /// <summary>Whether <paramref name="method"/>'s body is assumed rather than proved: a <c>[PureAxiom]</c> (by name, as the gatekeeper skips it) or <see langword="extern"/>.</summary>
    private static bool IsAssumed(IMethodSymbol method) =>
        method.IsExtern ||
        method.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "Verifiable.Contracts.PureAxiomAttribute", StringComparison.Ordinal));

    /// <summary>
    /// Whether the template is built for <paramref name="underlying"/> (#343): a .NET number, <see langword="char"/>,
    /// <see langword="bool"/>, <see langword="string"/>, <c>Guid</c>, or a date or time type. Each is sealed (a struct, or
    /// <see langword="string"/>), and comparable, so <c>Comparer&lt;T&gt;.Default</c>, <c>ToString</c>, <c>Equals</c> and
    /// <c>GetHashCode</c> run .NET's own code for it.
    /// </summary>
    internal static bool IsTemplateUnderlyingType(ITypeSymbol underlying) =>
        TemplateSpecialTypes.Contains(underlying.SpecialType) || TemplateFrameworkTypes.Contains(CheckedCodeRules.FrameworkName(underlying));

    private static readonly ImmutableHashSet<SpecialType> TemplateSpecialTypes = ImmutableHashSet.Create(
        SpecialType.System_Boolean, SpecialType.System_Char, SpecialType.System_SByte, SpecialType.System_Byte, SpecialType.System_Int16,
        SpecialType.System_UInt16, SpecialType.System_Int32, SpecialType.System_UInt32, SpecialType.System_Int64, SpecialType.System_UInt64,
        SpecialType.System_Decimal, SpecialType.System_Single, SpecialType.System_Double, SpecialType.System_String, SpecialType.System_DateTime);

    private static readonly ImmutableHashSet<string> TemplateFrameworkTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal, "System.Guid", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan");

    private static bool HasInitializer(SyntaxNode declaration) =>
        declaration is VariableDeclaratorSyntax { Initializer: not null } or PropertyDeclarationSyntax { Initializer: not null };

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
