using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Shared;

/// <summary>
/// What may be relied on as checked code (#250), shared by the analyzers (which refuse a use of code that was not
/// checked) and the generators (which record, for other assemblies, which members their build checked). Everything
/// here is decided from symbols and syntax: never from an attribute a person can write (<c>[CompilerGenerated]</c>) or
/// from a namespace name.
/// </summary>
internal static class CheckedCodeRules
{
    /// <summary>A member whose code the library's build checked. Believed only with the <see cref="CheckedBuildKind"/> entry.</summary>
    internal const string CheckedKind = "Checked";

    /// <summary>
    /// A member the compiler wrote that runs no code of anyone (<see cref="IsTrivialCompilerWritten"/>). Written from the
    /// library's source, where the shape shows it; metadata shows only <c>[CompilerGenerated]</c>, which anyone can write.
    /// </summary>
    internal const string CompilerWrittenKind = "CompilerWritten";

    /// <summary>
    /// A member a Verifiable generator wrote into the library (#305): the analyzer models some of them by their meaning, not
    /// by their bodies (a type alias's <c>From</c>, its widening and its relational operators). Written only by the
    /// generator that emitted the member (<c>RefinedStructEmitter</c>), for exactly the members it emitted, never from a
    /// signature. Believed only with the <see cref="CheckedBuildKind"/> entry, like <see cref="CheckedKind"/>.
    /// </summary>
    internal const string GeneratedKind = "Generated";

    /// <summary>
    /// The library's build ran the Verifiable analyzers with every proof check at full strength, so its
    /// <see cref="CheckedKind"/> entries mean what they say. Written only by <c>VerifiedBuildGenerator</c>, which ships in
    /// the analyzers' own assembly: a build without that assembly writes none.
    /// </summary>
    internal const string CheckedBuildKind = "CheckedBuild";

    /// <summary>
    /// The format of what a <see cref="CheckedBuildKind"/> entry promises, the first part of its value
    /// (<see cref="CheckedBuildStamp"/>). The second guard beside the version, for local builds that share a version string
    /// and differ in their rules for "checked". Raise it whenever those rules change. 1: #250. 2: #305 (a weakened diagnostic anywhere in
    /// the project withholds the entry, not only in <c>[Verifiable]</c> code; the generator's members carry <see cref="GeneratedKind"/> entries).
    /// 3: #332 (<see cref="CheckedKind"/> is written only for code the build proved: the <c>[MapTo]</c>, <c>[EffectiveFrom]</c>
    /// and <c>[ValueTable]</c> output is proved now, where format 2 recorded an unproved <c>[MapTo]</c> projection as checked;
    /// a constrained struct's generated members carry <see cref="GeneratedKind"/> entries and no <see cref="CheckedKind"/>
    /// ones, and its <c>Equality</c> entry says when its Equals compares exactly <c>Value</c>).
    /// 4: #339, #343 (a constrained struct's <see cref="GeneratedKind"/> entries are written only when the template runs no
    /// code of the project: no initializer of the project's part, an underlying type the template is built for, an
    /// <c>IsValid</c> that is proved and not a <c>[PureAxiom]</c>, and no part another generator added; format 3 was
    /// written by builds that recorded such members as the generator's).
    /// 5: #343, #348 (a constrained struct's <c>ToString(format)</c> and <c>ToString(format, provider)</c>, and its
    /// <c>ToString()</c> unless the underlying one is modelled as total, carry no <see cref="GeneratedKind"/> entry; a type with
    /// <c>Equality</c>, <c>Copy</c>, <c>Deconstruct</c> or <c>Construct</c> entries and a part that may shape its state which
    /// the generator did not see fails its build with <c>VER108</c>; format 4 was written by builds that recorded both).
    /// 6: #354, #355 (a <c>[MapTo]</c> mapping exports entries only when its projection binds to the constructor and members
    /// it was built from, all public for a public mapping; every file of the Verifiable generators, the metadata the
    /// <c>[MapTo]</c>, <c>[EffectiveFrom]</c>, <c>[ValueTable]</c> and constrained-type generators write for their own files
    /// included, is what they write for the whole compilation, or the build fails with <c>VER108</c>; format 5 was written by
    /// builds that could record entries another generator's output, or an overload callers do not see, made wrong).
    /// 7: #391 (a member the compiler wrote carries a <see cref="CheckedKind"/> entry only when every .NET member it calls is
    /// one the BCL manifest lists, as the analyzers trust it; format 6 was written by builds that trusted every .NET member).
    /// 9: #410 (using a member of an interface requires its static initialization to be checked; format 7 was written by
    /// builds that never asked, so a member they record may rely on an interface whose static constructor throws). 8 is
    /// left to another change in flight, so the two cannot merge as one number.
    /// 10: #402, #403 (a proof assumes of a value only what the entry check enforces: nothing deeper than eight parts, of a
    /// <c>Result</c> only the <c>Value</c> of a success; format 9 was written by builds that proved on facts nothing checked).
    /// 11: #412 and #415 (a member of an extension block runs the static initialization of its static class, and the
    /// initializer of a field-like event, or of the implementing part of a partial property, is one; format 9 was written
    /// by builds that looked at neither, so a member or type they record may throw).
    /// 13: #411 (a static virtual or static abstract member called through a type parameter is refused; format 11 was
    /// written by builds that proved it by the interface's member, though the type argument's runs). 12 was never
    /// used.
    /// 14: #409 (a proved member that hands on a value read deep inside another proves every part its reader assumes, to
    /// eight parts below a type parameter of the declared type; format 13 was written by builds that took such a part on
    /// its type).
    /// 15: #330 (an unproved finalizer of a <c>[Verifiable]</c> class is an error; format 14 and earlier builds recorded
    /// such a class's constructors as checked).
    /// 16: #428 and #426 (a static or auto-property of proved code that nothing sets is an error, and what is read out of a
    /// <c>Result</c>'s <c>Error</c> is proved where it is handed on; format 15 and earlier builds recorded code that read
    /// such a member, or handed such an error on unchecked, as checked).
    /// 18: #363 (the classifier believes a trust attribute only from <c>Verifiable.Contracts</c>; format 16 and earlier builds
    /// accepted a module initializer or a finalizer, or left a member unset, on the word of a look-alike). 17 was not used.
    /// 19: #330 (a member the compiler wrote that calls a member with a <c>Spec.Requires</c> carries no
    /// <see cref="CheckedKind"/> entry; format 18 and earlier builds recorded it, and no caller checked the precondition).
    /// 21: #426 and #330 (an operand of a user-defined operator or conversion is proved not null like an argument, and a
    /// variable passed by reference that a later operand can change is refused; format 19 and earlier builds recorded such
    /// code as checked). 20 was not used.
    /// 22: #366 (every <see langword="default"/> of an alias struct in checked code and every write of an alias's
    /// <c>Value</c> is <c>VER008</c>; format 21 and earlier builds recorded code that made a default in a holding struct, a
    /// member left unset or an <c>...OrDefault</c> result, or wrote <c>Value</c>, as checked).
    /// 23: #366 (a static that its type's own initialization can read before it is set is an error; format 22 and earlier
    /// builds recorded code that read such a static as checked).
    /// 25: #364 (a .NET struct nested in a generic compares its containing type's values with their <c>Equals</c>; format 23
    /// and earlier builds recorded code that did so through a throwing one as checked). 24 was not used.
    /// 26: #366 (each constructor records the members it may leave unset, and a creation of a library's type with no such
    /// record is refused; format 25 and earlier builds recorded none).
    /// 27: #364 (a write of a <c>[NonDefault]</c> member by <c>with</c> or a later assignment, and a value with such a member
    /// handed to proved code, is checked; format 26 and earlier builds recorded code that handed one on with a default array).
    /// 28: #366 (a constructor that ends with a construction check is not recorded as checked; format 26 and earlier builds
    /// recorded it, so a caller was proved to create a value it throws on).
    /// 29: #364 (what a static is set to is checked where it is set; format 28 and earlier builds recorded a library whose
    /// static held a value nothing had checked).
    /// 30: #366 (such a constructor is recorded again, with a <c>Builds</c> entry that a creation must show; format 29 and earlier builds
    /// recorded neither).
    /// 31: #330 (format 30 and earlier builds believed a look-alike <c>[GeneratedRegex]</c>, so a member recorded as checked
    /// may call code nothing proved; and a <c>[SuppressMessage]</c> naming <c>VER110</c> added by a generator hid it).
    /// 32: #366 (a type with a rule that is not proved is not recorded as built only through its check; format 31 and
    /// earlier builds recorded one that had another, proved, rule).
    /// 33: #366 (a class that lets <see langword="this"/> out before it is finished is not recorded as content that cannot
    /// change; format 32 and earlier builds recorded it, so a holder of one could be changed after its check).
    /// </summary>
    internal const string CheckedBuildFormat = "33";

    /// <summary>
    /// The package version of this Verifiable (#394): the informational version of the assembly that holds this code, which
    /// no project that uses it can set, pre-release label included. A <c>+commit</c> suffix is build metadata, not part of
    /// a package version (NuGet ignores it), so it is left out.
    /// </summary>
    internal static readonly string VerifiableVersion =
        typeof(CheckedCodeRules).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion.Split('+')[0];

    /// <summary>
    /// The value of the positive <see cref="CheckedBuildKind"/> entry, <c>format;version</c>. A caller believes a library's
    /// <see cref="CheckedKind"/> entries only when the library's value is exactly its own: the same package version (#394).
    /// </summary>
    internal static readonly string CheckedBuildStamp = CheckedBuildFormat + ";" + VerifiableVersion;

    /// <summary>
    /// The prefix of the value of the <see cref="CheckedBuildKind"/> entry <c>VerifiedBuildGenerator</c> writes when it
    /// withholds the positive one (<c>withheld:&lt;reason&gt;</c>, #250). An assembly that carries it, or any other
    /// <see cref="CheckedBuildKind"/> entry that is not exactly its own with this <see cref="CheckedBuildStamp"/>, is not
    /// a checked build, even beside a positive entry (one written by hand, which a generator's output path does not
    /// make genuine), and nothing it records is believed: no <see cref="CheckedKind"/> and no <see cref="CompilerWrittenKind"/> entry.
    /// </summary>
    internal const string WithheldPrefix = "withheld:";

    /// <summary>
    /// The withheld reasons that say the source holds metadata written by hand: a file at a Verifiable generator's
    /// output path, or a <c>[VerifiableContractMetadata]</c> in source. <c>VerifiedBuildGenerator</c> looks for these
    /// first, so a build with either says so whatever else it lacks.
    /// </summary>
    internal const string WithheldForFileAtGeneratorPath = "file-at-generator-path";

    /// <inheritdoc cref="WithheldForFileAtGeneratorPath"/>
    internal const string WithheldForHandWrittenMetadata = "hand-written-metadata";

    /// <summary>
    /// The withheld reason for an assembly built under the name of the <c>Verifiable.Contracts</c> library (#250): its own
    /// types pass for the library's, so callers believe neither its <c>Checked</c> nor its <c>CompilerWritten</c> entries.
    /// </summary>
    internal const string WithheldForContractsAssemblyName = "contracts-assembly-name";

    // The one place another assembly's metadata entries are read (#394, MetadataGateTests): every reader goes through
    // BelievedEntries, or, to refuse and report only, UnbelievedObligations.

    private static IEnumerable<AttributeData> Entries(IAssemblySymbol assembly) => assembly.GetAttributes().Where(IsMetadataEntry);

    private static bool IsCheckedBuildEntry(AttributeData attribute) => attribute.ConstructorArguments[1].Value is CheckedBuildKind;

    /// <summary>
    /// Whether the record of <paramref name="assembly"/> is believed: it has a <see cref="CheckedBuildKind"/> entry, and
    /// every one it has is its own, with this build's <see cref="CheckedBuildStamp"/>. A withheld one (#250), another
    /// version or format, or another assembly's name beside it makes the whole record unbelieved.
    /// </summary>
    internal static bool IsRecordBelieved(IAssemblySymbol assembly)
    {
        var builds = Entries(assembly).Where(IsCheckedBuildEntry).ToList();
        return builds.Count > 0 && builds.TrueForAll(a =>
            string.Equals(a.ConstructorArguments[0].Value as string, assembly.Name, StringComparison.Ordinal) &&
            string.Equals(a.ConstructorArguments[2].Value as string, CheckedBuildStamp, StringComparison.Ordinal));
    }

    /// <summary>The metadata entries of <paramref name="assembly"/> that may be used: none unless its record is believed (#394).</summary>
    internal static IEnumerable<AttributeData> BelievedEntries(IAssemblySymbol assembly) =>
        IsRecordBelieved(assembly) ? Entries(assembly).Where(a => !IsCheckedBuildEntry(a)) : [];

    /// <summary>
    /// What the entries of an unbelieved record may still do: make this build refuse or report, never prove (none when
    /// the record is believed). Of each entry: the member ID it names, so that a use which would read its contract is
    /// refused; its kind, so that a precondition it states is still one (<c>VER008</c>); and why the library could not
    /// export it, if it says so. No expression is read, so nothing here can be assumed.
    /// </summary>
    internal static IEnumerable<(string Id, string? Kind, string? NotExported)> UnbelievedObligations(IAssemblySymbol assembly)
    {
        if (IsRecordBelieved(assembly))
        {
            yield break;
        }

        foreach (var attribute in Entries(assembly).Where(a => !IsCheckedBuildEntry(a)))
        {
            if (attribute.ConstructorArguments[0].Value is string id)
            {
                var notExported = attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "NotExported", StringComparison.Ordinal)).Value.Value as string;
                yield return (id, attribute.ConstructorArguments[1].Value as string, notExported);
            }
        }
    }

    /// <summary>
    /// What the refusal says of <paramref name="assembly"/> when its own <see cref="CheckedBuildKind"/> entry is the record
    /// of another Verifiable (another version or format, or none named: #306, #394), else null. Wording only: such an
    /// entry is distrusted all the same (<see cref="IsRecordBelieved"/>).
    /// </summary>
    internal static string? OtherBuildReason(IAssemblySymbol assembly)
    {
        string? other = null;
        foreach (var attribute in assembly.GetAttributes())
        {
            var arguments = attribute.ConstructorArguments;
            if (!IsMetadataEntry(attribute) || arguments[1].Value is not CheckedBuildKind ||
                !string.Equals(arguments[0].Value as string, assembly.Name, StringComparison.Ordinal) ||
                arguments[2].Value is not string value)
            {
                continue;
            }

            // Beside its own positive entry, another one is not an outdated build: it is the other entry that is wrong.
            if (string.Equals(value, CheckedBuildStamp, StringComparison.Ordinal))
            {
                return null;
            }

            other = OtherBuildSentence(value) ?? other;
        }

        return other;
    }

    /// <summary>The sentence for a record <c>format</c> or <c>format;version</c> that is not this build's, else null.</summary>
    private static string? OtherBuildSentence(string value)
    {
        var parts = value.Split(';');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var format))
        {
            return null;
        }

        var theirs = parts.Length == 2 ? parts[1] : null;
        var current = int.Parse(CheckedBuildFormat, CultureInfo.InvariantCulture);
        var age = theirs is null || format < current ? "an older" : "another";
        if (format > current)
        {
            age = "a newer";
        }

        var fix = format > current ? "update Verifiable here, or rebuild that assembly with this version" : "rebuild it with this version";
        return $"built with {age} Verifiable (Verifiable version {theirs ?? "not recorded"}, checked-build format {parts[0]}; " +
            $"this is version {VerifiableVersion}, which needs {CheckedBuildFormat}), so none of it is believed here: {fix}. ";
    }

    /// <summary>
    /// Whether <paramref name="path"/> has the shape of a file a Verifiable generator adds to a compilation
    /// (<c>&lt;base&gt;/&lt;assembly&gt;/&lt;generator type&gt;/&lt;hint&gt;</c>, the assembly <c>Verifiable.Generators</c>,
    /// <c>Verifiable.Analyzers</c> or <c>Verifiable.Analyzers.Bootstrap</c> and the type in a <c>Verifiable</c> namespace).
    /// A generator never sees another generator's files, so a file of this shape in a generator's own input was written
    /// by hand to pose as generated code (#250).
    /// </summary>
    internal static bool LooksLikeVerifiableGeneratorFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var parts = path!.Split('/', '\\');
        if (parts.Length < 3)
        {
            return false;
        }

        var generator = parts[parts.Length - 2];
        var assembly = parts[parts.Length - 3];
        return assembly is "Verifiable.Generators" or "Verifiable.Analyzers" or "Verifiable.Analyzers.Bootstrap" &&
               generator.StartsWith("Verifiable.", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="assembly"/>, as a generator sees it (its source only, without any generator's output),
    /// declares a <c>[VerifiableContractMetadata]</c> attribute: one written by hand (#250). Such an attribute would be
    /// believed by other assemblies, so a build with one records nothing as checked. <paramref name="generatedTree"/>,
    /// the file a generator is adding itself, is not the source's.
    /// </summary>
    internal static bool HasHandWrittenContractMetadata(IAssemblySymbol assembly, SyntaxTree? generatedTree = null) =>
        assembly.GetAttributes().Any(attr =>
            // By name, not by assembly (#250): a look-alike written by hand withholds the build too. Readers believe only
            // the contracts library's attribute (ContractsName).
            string.Equals(attr.AttributeClass?.ToDisplayString(), "Verifiable.Contracts.VerifiableContractMetadataAttribute", StringComparison.Ordinal) &&
            (generatedTree is null || attr.ApplicationSyntaxReference?.SyntaxTree != generatedTree));

    // The public key tokens of the assemblies of .NET and its Microsoft packages (ECMA, Microsoft, Microsoft (web),
    // netstandard, System.Private.CoreLib, Microsoft.Extensions).
    private static readonly HashSet<string> FrameworkKeyTokens = new(
        ["b77a5c561934e089", "b03f5f7f11d50a3a", "31bf3856ad364e35", "cc7b13ffcd2ddd51", "7cec85d7bea7798e", "adb9793829ddae60"],
        StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="assembly"/> is part of .NET (or a Microsoft package): decided by its name and the public key
    /// it is signed with, so a user type in a <c>System</c> namespace is not taken for the framework.
    /// </summary>
    internal static bool IsFrameworkAssembly(IAssemblySymbol? assembly)
    {
        if (assembly is null || assembly is ISourceAssemblySymbol)
        {
            return false;
        }

        return FrameworkAssemblies.GetValue(assembly, a => ComputeIsFrameworkAssembly(a) ? FrameworkMark : NotFrameworkMark) == FrameworkMark;
    }

    private static readonly object FrameworkMark = new();
    private static readonly object NotFrameworkMark = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, object> FrameworkAssemblies = new();

    private static bool ComputeIsFrameworkAssembly(IAssemblySymbol assembly)
    {
        var identity = assembly.Identity;
        var name = identity.Name;
        if (!(name is "mscorlib" or "netstandard" or "System" ||
              name.StartsWith("System.", StringComparison.Ordinal) ||
              name.StartsWith("Microsoft.", StringComparison.Ordinal)))
        {
            return false;
        }

        var token = identity.PublicKeyToken;
        if (token.IsDefaultOrEmpty)
        {
            return false;
        }

        return FrameworkKeyTokens.Contains(string.Concat(token.Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>Whether <paramref name="symbol"/> is declared in .NET (see <see cref="IsFrameworkAssembly"/>).</summary>
    internal static bool IsFramework(ISymbol symbol) => IsFrameworkAssembly(symbol.OriginalDefinition.ContainingAssembly);

    /// <summary>
    /// The name of the definition of <paramref name="symbol"/>, as <c>OriginalDefinition.ToDisplayString()</c> gives it
    /// (<c>System.Collections.Immutable.ImmutableArray&lt;T&gt;</c>), when it is declared in .NET (<see cref="IsFramework"/>);
    /// the empty string for a symbol of any other assembly, or for none (#250). The prover gives a framework type or member
    /// its meaning by this name, so a type of the same name declared anywhere else (in source, or in a library that puts
    /// it in a <c>System</c> namespace) must never match it.
    /// </summary>
    internal static string FrameworkName(ISymbol? symbol) =>
        symbol is not null && IsFramework(symbol) ? symbol.OriginalDefinition.ToDisplayString() : string.Empty;

    /// <summary>
    /// The namespace of <paramref name="symbol"/> when it is declared in .NET (<see cref="IsFramework"/>), else the empty
    /// string: a namespace says nothing of who wrote a type, only its assembly does (#250).
    /// </summary>
    internal static string FrameworkNamespace(ISymbol? symbol) =>
        symbol is not null && IsFramework(symbol) ? symbol.ContainingNamespace?.ToDisplayString() ?? string.Empty : string.Empty;

    internal const string GeneratedRegexAttributeName = "System.Text.RegularExpressions.GeneratedRegexAttribute";

    /// <summary>Whether <paramref name="attribute"/> is .NET's <c>[GeneratedRegex]</c>, not a type of the same name (#330).</summary>
    internal static bool IsGeneratedRegexAttribute(INamedTypeSymbol? attribute) =>
        string.Equals(FrameworkName(attribute), GeneratedRegexAttributeName, StringComparison.Ordinal);

    /// <summary>Whether <paramref name="path"/> has the shape of the path Roslyn gives the Regex generator's file.</summary>
    internal static bool IsRegexGeneratorPath(string? path)
    {
        var parts = (path ?? string.Empty).Split('/', '\\');
        return parts.Length >= 3 &&
            string.Equals(parts[parts.Length - 3], "System.Text.RegularExpressions.Generator", StringComparison.Ordinal) &&
            string.Equals(parts[parts.Length - 2], "System.Text.RegularExpressions.Generator.RegexGenerator", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether every body of the parameterless method or property <paramref name="member"/> is the Regex generator's (#330):
    /// each declaration is <see langword="partial"/>, and one with a body is in that generator's file. Metadata does not say
    /// who wrote a body, so for a member of another assembly it is what that assembly's checked build recorded.
    /// </summary>
    internal static bool HasRegexGeneratorBody(ISymbol member)
    {
        if (member.DeclaringSyntaxReferences.IsEmpty)
        {
            return member.OriginalDefinition is { ContainingAssembly: { } assembly } definition &&
                definition.GetDocumentationCommentId() is { Length: > 0 } id &&
                GeneratedByAssembly.GetValue(assembly, static a => RecordedIds(a, GeneratedKind)).Contains(id);
        }

        var declarations = (member.ContainingType?.DeclaringSyntaxReferences ?? ImmutableArray<SyntaxReference>.Empty)
            .SelectMany(r => r.GetSyntax() is TypeDeclarationSyntax type ? type.Members : default)
            .Where(d => Declares(d, member.Name))
            .ToList();
        return declarations.Count > 0 && declarations.TrueForAll(d =>
            d.Modifiers.Any(SyntaxKind.PartialKeyword) && (!HasBody(d) || IsRegexGeneratorPath(d.SyntaxTree.FilePath)));
    }

    private static bool Declares(MemberDeclarationSyntax declaration, string name) => declaration switch
    {
        MethodDeclarationSyntax method => method.ParameterList.Parameters.Count == 0 && string.Equals(method.Identifier.ValueText, name, StringComparison.Ordinal),
        PropertyDeclarationSyntax property => string.Equals(property.Identifier.ValueText, name, StringComparison.Ordinal),
        _ => false,
    };

    private static bool HasBody(MemberDeclarationSyntax declaration) => declaration switch
    {
        MethodDeclarationSyntax method => method.Body is not null || method.ExpressionBody is not null,
        PropertyDeclarationSyntax property => property.ExpressionBody is not null ||
            property.AccessorList?.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null) == true,
        _ => false,
    };

    /// <summary>The simple name of the <c>Verifiable.Contracts</c> assembly.</summary>
    internal const string ContractsAssemblyName = "Verifiable.Contracts";

    /// <summary>
    /// Whether <paramref name="assembly"/> is the <c>Verifiable.Contracts</c> assembly: decided by the assembly's name, never
    /// by the namespace of a type (#250). A type in namespace <c>Verifiable.Contracts</c> declared in the compilation's own
    /// source (it wins over the library's, with only CS0436) or in any other assembly is user code: its <c>Spec</c>, its
    /// <c>Result</c>, its <c>Unit</c>, its attributes are given no meaning. An assembly built under the name
    /// <c>Verifiable.Contracts</c> is refused by <c>VerifiedBuildGenerator</c> (VER108, and its <c>CheckedBuild</c> withheld);
    /// one that replaces the real library in a build is outside what a build can check (docs/trusted-core.md).
    /// </summary>
    internal static bool IsContractsAssembly(IAssemblySymbol? assembly) =>
        assembly is not null && string.Equals(assembly.Identity.Name, ContractsAssemblyName, StringComparison.Ordinal);

    /// <inheritdoc cref="IsContractsAssembly(IAssemblySymbol?)"/>
    internal static bool IsContractsAssembly(Compilation compilation, IAssemblySymbol? assembly) => IsContractsAssembly(assembly);

    /// <summary>Whether <paramref name="symbol"/> is declared in the <c>Verifiable.Contracts</c> assembly (<see cref="IsContractsAssembly(IAssemblySymbol?)"/>).</summary>
    internal static bool IsContracts(ISymbol? symbol) => symbol is not null && IsContractsAssembly(symbol.OriginalDefinition.ContainingAssembly);

    /// <summary>
    /// <c>symbol.ToDisplayString()</c> when <paramref name="symbol"/> is declared in the <c>Verifiable.Contracts</c>
    /// assembly, else the empty string (#250): the analyzers and generators give a contracts type, member or attribute its
    /// meaning by this name, so one of the same name declared anywhere else must never match it.
    /// </summary>
    internal static string ContractsName(ISymbol? symbol) =>
        symbol is not null && IsContracts(symbol) ? symbol.ToDisplayString() : string.Empty;

    /// <summary>
    /// The name by which an attribute class is believed: its display name, except that a <c>Verifiable.Contracts</c> name
    /// counts only from that assembly (#250). .NET's own, such as <c>[GeneratedCode]</c>, count by name.
    /// </summary>
    internal static string BelievedAttributeName(INamedTypeSymbol? attribute) =>
        attribute?.ToDisplayString() is { } name && (!name.StartsWith("Verifiable.Contracts.", StringComparison.Ordinal) || IsContracts(attribute))
            ? name
            : string.Empty;

    /// <summary>As <see cref="ContractsName"/>, for the definition (<c>Verifiable.Contracts.Result&lt;T, TError&gt;</c>).</summary>
    internal static string ContractsDefinitionName(ISymbol? symbol) =>
        symbol is not null && IsContracts(symbol) ? symbol.OriginalDefinition.ToDisplayString() : string.Empty;

    /// <summary>
    /// Whether the compiler wrote <paramref name="method"/> and it runs no code of anyone: an auto-property's accessor, a
    /// positional record property's accessor, a record's <c>EqualityContract</c> getter, or a struct's implicit
    /// parameterless constructor. Decided from source (the declaration's shape, and <see cref="ISymbol.IsImplicitlyDeclared"/>);
    /// for a member read from metadata it is false, except the struct constructor, which metadata does not hold at all.
    /// </summary>
    internal static bool IsTrivialCompilerWritten(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        if (method.MethodKind == MethodKind.Constructor)
        {
            // No explicit parameterless constructor: `new S()` zeroes the struct (a struct with field initializers
            // must declare a constructor, CS8983).
            return method.IsImplicitlyDeclared && method.Parameters.Length == 0 && method.ContainingType is { IsValueType: true };
        }

        if (PlainPropertyOf(method) is not { } property)
        {
            return false;
        }

        if (method.IsImplicitlyDeclared)
        {
            // A positional record property (declared by its parameter), or the record's EqualityContract.
            return property.IsImplicitlyDeclared ? IsEqualityContractGetter(method, property) : IsDeclaredByParameters(property);
        }

        // An auto-property: every accessor without a body. Not a partial property's declaring part (whose accessors
        // are written in its other part).
        return !method.DeclaringSyntaxReferences.IsDefaultOrEmpty && !IsPartialMember(property) &&
            property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is PropertyDeclarationSyntax declaration && IsAutoPropertyDeclaration(declaration));
    }

    /// <summary>
    /// The property of <paramref name="method"/> when it is an accessor of a property (not an indexer) of a class or
    /// struct, with code of its own: neither abstract nor extern. Null otherwise.
    /// </summary>
    private static IPropertySymbol? PlainPropertyOf(IMethodSymbol method)
    {
        if (method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet) || method.AssociatedSymbol is not IPropertySymbol { IsIndexer: false } property)
        {
            return null;
        }

        if (method.IsAbstract || method.IsExtern)
        {
            return null;
        }

        return method.ContainingType is { TypeKind: TypeKind.Class or TypeKind.Struct } ? property : null;
    }

    private static bool IsEqualityContractGetter(IMethodSymbol method, IPropertySymbol property) =>
        string.Equals(property.Name, "EqualityContract", StringComparison.Ordinal) && method.MethodKind == MethodKind.PropertyGet && method.ContainingType.IsRecord;

    /// <summary>A positional record property: every declaration of it is a parameter of the record.</summary>
    private static bool IsDeclaredByParameters(IPropertySymbol property) =>
        !property.DeclaringSyntaxReferences.IsDefaultOrEmpty &&
        property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is ParameterSyntax);

    /// <summary>An auto-property's declaration: accessors, none with a body, and no expression body.</summary>
    internal static bool IsAutoPropertyDeclaration(PropertyDeclarationSyntax declaration)
    {
        if (declaration.ExpressionBody is not null || declaration.AccessorList is null)
        {
            return false;
        }

        return !declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword) || m.IsKind(SyntaxKind.ExternKeyword) || m.IsKind(SyntaxKind.AbstractKeyword)) &&
            !declaration.AccessorList.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null);
    }

    /// <summary>
    /// The initializers of <paramref name="member"/>: code that static initialization (a static member) or construction
    /// runs. The one list of the analyzers and the generators, so that no kind of member is missed by one of them (#415).
    /// Decided by the shape of the declaration, not the kind of the symbol: a field, a property and a field-like event have
    /// one declarator or declaration each. A constant has none, since its value runs no code. A partial property's symbol
    /// holds only its defining part, while the initializer may be on the implementing one, so its type's parts are searched.
    /// </summary>
    internal static IEnumerable<EqualsValueClauseSyntax> Initializers(ISymbol member, System.Threading.CancellationToken cancellationToken = default)
    {
        if (member is IFieldSymbol { IsConst: true })
        {
            return [];
        }

        var declarations = member.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken));
        if (member is IPropertySymbol property && IsPartialMember(property))
        {
            declarations = declarations.Concat(property.ContainingType.DeclaringSyntaxReferences
                .SelectMany(r => r.GetSyntax(cancellationToken) is TypeDeclarationSyntax t ? t.Members.OfType<PropertyDeclarationSyntax>() : [])
                .Where(p => p.ExplicitInterfaceSpecifier is null && string.Equals(p.Identifier.ValueText, property.Name, StringComparison.Ordinal)));
        }

        return declarations
            .Select(syntax => syntax switch
            {
                VariableDeclaratorSyntax variable => variable.Initializer,
                PropertyDeclarationSyntax declaration => declaration.Initializer,
                _ => null,
            })
            .OfType<EqualsValueClauseSyntax>()
            .Distinct();
    }

    /// <summary>
    /// True when <paramref name="member"/> (a property, indexer, event, method or constructor, or an accessor of one) is
    /// declared <see langword="partial"/> (#252, #266): its defining declaration has no body, so nothing may be decided from its shape
    /// (an auto-property's look, a stored member). Decided from the <see langword="partial"/> modifier on a member declaration, never
    /// a type's (a primary constructor is declared by its type), since the Roslyn the analyzers and generators build
    /// against predates <c>IPropertySymbol.PartialImplementationPart</c>. <c>VerifiableSymbolHelpers.IsPartialMember</c>
    /// and the generators' export share it.
    /// </summary>
    internal static bool IsPartialMember(ISymbol member)
    {
        if (member is IMethodSymbol { AssociatedSymbol: { } owner })
        {
            member = owner;
        }

        if (member is IMethodSymbol { IsPartialDefinition: true } or IMethodSymbol { PartialDefinitionPart: not null })
        {
            return true;
        }

        foreach (var reference in member.OriginalDefinition.DeclaringSyntaxReferences)
        {
            // A primary constructor is declared by its type's declaration, whose `partial` is the type's, not the constructor's.
            if (reference.GetSyntax() is MemberDeclarationSyntax declaration and not BaseTypeDeclarationSyntax &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The members the compiler-written body of <paramref name="method"/> calls, for a member the compiler wrote that runs
    /// code (a record's <c>ToString</c>, <c>PrintMembers</c>, <c>GetHashCode</c>, <c>Equals</c>, <c>==</c>, <c>!=</c>,
    /// <c>Deconstruct</c>, clone and copy constructor; a class's implicit constructor). False, with the reason, when a
    /// callee cannot be named, because it depends on the runtime type of a value (a member of an unsealed type, an
    /// interface, a type parameter). Field and property initializers are not callees: see the caller.
    /// </summary>
    internal static bool TryGetSynthesizedCallees(IMethodSymbol method, out ImmutableArray<IMethodSymbol> callees, out string why)
    {
        method = method.OriginalDefinition;
        callees = ImmutableArray<IMethodSymbol>.Empty;
        var type = method.ContainingType;
        if (type is null || !method.IsImplicitlyDeclared)
        {
            why = "it is not a member the compiler wrote";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<IMethodSymbol>();
        var named = method.MethodKind switch
        {
            // Only the static initializers run; the caller checks those.
            MethodKind.StaticConstructor => None(out why),
            MethodKind.Constructor => TryAddConstructorCallees(method, type, builder, out why),
            MethodKind.PropertyGet or MethodKind.PropertySet => IsTrivialCompilerWritten(method)
                ? None(out why)
                : Unknown($"'{method.Name}' is an accessor the compiler wrote that is not known", out why),
            _ => type.IsRecord
                ? TryAddRecordMemberCallees(method, type, builder, out why)
                : Unknown($"'{method.Name}' is a member the compiler wrote that is not known", out why),
        };
        if (named)
        {
            callees = builder.ToImmutable();
        }

        return named;
    }

    /// <summary>A member that calls nothing.</summary>
    private static bool None(out string why)
    {
        why = string.Empty;
        return true;
    }

    /// <summary>A member whose callees cannot be named, for the reason <paramref name="reason"/>.</summary>
    private static bool Unknown(string reason, out string why)
    {
        why = reason;
        return false;
    }

    private static bool TryAddConstructorCallees(IMethodSymbol method, INamedTypeSymbol type, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        why = string.Empty;
        if (IsTrivialCompilerWritten(method))
        {
            return true;
        }

        // A record's copy constructor calls the base record's; a class's implicit constructor calls the base
        // class's parameterless one. Both run no other code but the field initializers (the caller's to check).
        if (type.BaseType is not { } baseType || baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            return true;
        }

        var isCopy = method.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type);
        var baseCtor = isCopy
            ? baseType.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, baseType))
            : baseType.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        if (baseCtor is null)
        {
            return Unknown($"the base constructor of '{type.Name}' cannot be named", out why);
        }

        builder.Add(baseCtor);
        return true;
    }

    /// <summary>The callees of a member the compiler wrote for the record <paramref name="type"/>.</summary>
    private static bool TryAddRecordMemberCallees(IMethodSymbol method, INamedTypeSymbol type, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        // A record class's base record; a record struct has none (its base type is ValueType).
        var baseRecord = type.IsRecord && !type.IsValueType && type.BaseType is { SpecialType: not SpecialType.System_Object } b ? b : null;
        switch (method.Name)
        {
            case "ToString" when method.Parameters.Length == 0:
                return TryAddFound(FindMember(type, "PrintMembers", 1), $"the PrintMembers of '{type.Name}' cannot be found", builder, out why);

            case "PrintMembers":
                return TryAddPrintMembersCallees(type, baseRecord, builder, out why);

            case "GetHashCode" when method.Parameters.Length == 0:
                return TryAddEqualityCallees(type, baseRecord, isHash: true, builder, out why);

            case "Equals" when method.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type):
                return TryAddEqualityCallees(type, baseRecord, isHash: false, builder, out why);

            case "Equals" when method.Parameters.Length == 1:
            case "op_Equality":
            case "op_Inequality":
                // The equality operators and the object overload of Equals call the virtual typed Equals: on a record
                // that is not sealed, a derived record's may run.
                if (!type.IsValueType && !type.IsSealed)
                {
                    return Unknown($"'{type.Name}' is not sealed, so a derived record's Equals may run", out why);
                }

                return TryAddFound(TypedEquals(type), $"the Equals of '{type.Name}' cannot be found", builder, out why);

            case "Deconstruct":
                return TryAddDeconstructCallees(method, type, builder, out why);

            case "<Clone>$":
                if (!type.IsSealed)
                {
                    return Unknown($"'{type.Name}' is not sealed, so a derived record's clone may run", out why);
                }

                return TryAddFound(
                    type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, type)),
                    $"the copy constructor of '{type.Name}' cannot be found",
                    builder,
                    out why);

            default:
                return Unknown($"'{method.Name}' is a member the compiler wrote that is not known", out why);
        }
    }

    /// <summary>Adds <paramref name="callee"/>; false, with <paramref name="missing"/>, when it was not found.</summary>
    private static bool TryAddFound(IMethodSymbol? callee, string missing, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        if (callee is null)
        {
            return Unknown(missing, out why);
        }

        builder.Add(callee);
        return None(out why);
    }

    /// <summary>The <c>Equals(T)</c> of <paramref name="type"/>, taking a value of <paramref name="type"/> itself.</summary>
    private static IMethodSymbol? TypedEquals(INamedTypeSymbol type) =>
        type.GetMembers("Equals").OfType<IMethodSymbol>().FirstOrDefault(m =>
            m.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, type));

    private static bool TryAddPrintMembersCallees(INamedTypeSymbol type, INamedTypeSymbol? baseRecord, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        if (baseRecord is not null &&
            !TryAddFound(FindMember(baseRecord, "PrintMembers", 1), $"the PrintMembers of '{baseRecord.Name}' cannot be found", builder, out why))
        {
            return false;
        }

        // The compiler prints each public instance field and readable property the record declares: it reads
        // the property, then appends the value, which calls its ToString.
        foreach (var member in type.GetMembers())
        {
            if (!member.IsStatic && member.DeclaredAccessibility == Accessibility.Public && !TryAddPrintedMember(member, builder, out why))
            {
                return false;
            }
        }

        return None(out why);
    }

    /// <summary>The callees of printing <paramref name="member"/>: its getter, if a property, and its value's <c>ToString</c>.</summary>
    private static bool TryAddPrintedMember(ISymbol member, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        ITypeSymbol valueType;
        if (member is IPropertySymbol { IsIndexer: false, GetMethod: { } getter } property && !string.Equals(property.Name, "EqualityContract", StringComparison.Ordinal))
        {
            builder.Add(getter);
            valueType = property.Type;
        }
        else if (member is IFieldSymbol { IsConst: false, IsImplicitlyDeclared: false } field)
        {
            valueType = field.Type;
        }
        else
        {
            return None(out why);
        }

        if (!TryResolveOverride(valueType, "ToString", out var toString, out why))
        {
            return false;
        }

        if (toString is not null)
        {
            builder.Add(toString);
        }

        return true;
    }

    /// <summary>The callees of a record's <c>GetHashCode</c> (<paramref name="isHash"/>) or <c>Equals(T)</c>.</summary>
    private static bool TryAddEqualityCallees(INamedTypeSymbol type, INamedTypeSymbol? baseRecord, bool isHash, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        if (baseRecord is not null)
        {
            var baseMember = isHash ? FindMember(baseRecord, "GetHashCode", 0) : TypedEquals(baseRecord);
            if (!TryAddFound(baseMember, $"the {(isHash ? "GetHashCode" : "Equals")} of '{baseRecord.Name}' cannot be found", builder, out why))
            {
                return false;
            }
        }

        // A class record also compares (or hashes) its EqualityContract, a virtual property a record may write.
        if (!type.IsValueType && type.GetMembers("EqualityContract").OfType<IPropertySymbol>().FirstOrDefault() is { GetMethod: { } contract })
        {
            builder.Add(contract);
        }

        return TryAddFieldEqualityCallees(type, isHash, builder, out why);
    }

    /// <summary>
    /// <c>EqualityComparer&lt;T&gt;.Default</c> compares (or hashes) each instance field the record declares, including
    /// the backing fields of its properties, with the field type's own <c>Equals</c> or <c>GetHashCode</c>.
    /// </summary>
    private static bool TryAddFieldEqualityCallees(INamedTypeSymbol type, bool isHash, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        foreach (var fieldType in type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst).Select(f => f.Type))
        {
            var resolved = isHash
                ? TryResolveOverride(fieldType, "GetHashCode", out var callee, out why)
                : TryResolveEquals(fieldType, out callee, out why);
            if (!resolved)
            {
                return false;
            }

            if (callee is not null)
            {
                builder.Add(callee);
            }
        }

        return None(out why);
    }

    /// <summary>
    /// A record's <c>Deconstruct</c> reads the property each of its parameters is named after: its own, or one it inherits
    /// when the parameter is passed on to the base record (<c>record D(int X) : B(X)</c>). One that a subclass may override
    /// is chosen at run time.
    /// </summary>
    private static bool TryAddDeconstructCallees(IMethodSymbol method, INamedTypeSymbol type, ImmutableArray<IMethodSymbol>.Builder builder, out string why)
    {
        foreach (var name in method.Parameters.Select(parameter => parameter.Name))
        {
            IPropertySymbol? property = null;
            for (var declaring = type; declaring is not null && property is null; declaring = declaring.BaseType)
            {
                property = declaring.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            }

            if (property is not { GetMethod: { } getter })
            {
                return Unknown($"the property '{name}' of '{type.Name}' cannot be found", out why);
            }

            if (MayRunAnotherOverride(getter, type))
            {
                return Unknown($"the property '{name}' of '{type.Name}' may be overridden, so which one runs is chosen at run time", out why);
            }

            builder.Add(getter);
        }

        return None(out why);
    }

    /// <summary>Whether a subclass of <paramref name="type"/> may override <paramref name="member"/>, so another body may run for it.</summary>
    private static bool MayRunAnotherOverride(IMethodSymbol member, ITypeSymbol type)
    {
        var dispatched = member.IsVirtual || member.IsAbstract || member.IsOverride;
        var exact = member.IsSealed || type.IsSealed || type.IsValueType;
        return dispatched && !exact;
    }

    private static IMethodSymbol? FindMember(INamedTypeSymbol type, string name, int parameters) =>
        type.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == parameters);

    /// <summary>
    /// The <paramref name="name"/> (<c>ToString</c> or <c>GetHashCode</c>) a value of <paramref name="valueType"/> runs:
    /// the member of <see langword="object"/> or <c>ValueType</c> when the type writes none (#391: the generator asks the manifest about it), null for an enum, a string or an array. False when it depends on the runtime type.
    /// </summary>
    private static bool TryResolveOverride(ITypeSymbol valueType, string name, out IMethodSymbol? callee, out string why)
    {
        callee = null;
        why = string.Empty;
        valueType = valueType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : valueType;
        if (!IsClosedType(valueType, out why))
        {
            return false;
        }

        if (valueType.TypeKind is TypeKind.Enum or TypeKind.Array or TypeKind.Delegate || valueType.SpecialType == SpecialType.System_String)
        {
            return true;
        }

        for (var cur = valueType as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
        {
            if (cur.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
            {
                // A type with no override of its own runs object's (or ValueType's) member (#391): a callee like any other .NET member.
                callee = cur.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0);
                return true;
            }

            if (cur.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0 && m.IsOverride) is { } found)
            {
                callee = found;
                return true;
            }
        }

        return true;
    }

    /// <summary>The <c>Equals</c> that <c>EqualityComparer&lt;T&gt;.Default</c> runs for <paramref name="valueType"/>.</summary>
    private static bool TryResolveEquals(ITypeSymbol valueType, out IMethodSymbol? callee, out string why)
    {
        callee = null;
        valueType = valueType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : valueType;
        if (!IsClosedType(valueType, out why))
        {
            return false;
        }

        if (valueType.TypeKind is TypeKind.Enum or TypeKind.Array or TypeKind.Delegate || valueType.SpecialType == SpecialType.System_String)
        {
            return true;
        }

        // IEquatable<T>.Equals when the type implements it, else the Equals(object) override.
        if (valueType.AllInterfaces.FirstOrDefault(i => string.Equals(FrameworkName(i), "System.IEquatable<T>", StringComparison.Ordinal) &&
                SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], valueType)) is { } equatable &&
            equatable.GetMembers("Equals").FirstOrDefault() is { } interfaceEquals &&
            valueType.FindImplementationForInterfaceMember(interfaceEquals) is IMethodSymbol implementation)
        {
            callee = implementation;
            return true;
        }

        callee = FindEqualsObject(valueType as INamedTypeSymbol);
        return true;
    }

    private static bool IsEqualsObject(IMethodSymbol method, bool declaredAtRoot)
    {
        if (method.IsStatic || !declaredAtRoot && !method.IsOverride)
        {
            return false;
        }

        return method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Object;
    }

    /// <summary>The <c>Equals(object)</c> a value of <paramref name="type"/> runs: its nearest override, else <c>ValueType</c>'s or <see langword="object"/>'s (#391).</summary>
    private static IMethodSymbol? FindEqualsObject(INamedTypeSymbol? type)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            var atRoot = cur.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;
            var found = cur.GetMembers("Equals").OfType<IMethodSymbol>().FirstOrDefault(m => IsEqualsObject(m, atRoot));
            if (found is not null || atRoot)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the members a value of <paramref name="type"/> runs are those of <paramref name="type"/> itself: a struct, an
    /// enum, a sealed class, a string or an array. A framework type that holds values of other types and passes the call
    /// on to them (a tuple, <c>KeyValuePair</c>) is closed only when those types are.
    /// </summary>
    private static bool IsClosedType(ITypeSymbol type, out string why)
    {
        why = string.Empty;
        switch (type)
        {
            case ITypeParameterSymbol:
                why = $"a value of the type parameter '{type.Name}' may be of any type";
                return false;
            case IArrayTypeSymbol:
                return true;
            case INamedTypeSymbol named:
                if (named.TypeKind is TypeKind.Interface || !named.IsValueType && !named.IsSealed && named.SpecialType != SpecialType.System_String)
                {
                    why = $"a value of '{named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' may be of a derived type, whose member may be anywhere";
                    return false;
                }

                return !IsPassingOn(named) || ArePartsClosed(named, out why);
            default:
                why = $"a value of '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' may be of any type";
                return false;
        }
    }

    /// <summary>A framework type that holds values of other types and passes the call on to them (a tuple, <c>KeyValuePair</c>).</summary>
    private static bool IsPassingOn(INamedTypeSymbol named) =>
        named.IsTupleType || FrameworkName(named) is "System.Collections.Generic.KeyValuePair<TKey, TValue>" or "System.Tuple";

    /// <summary>Whether the parts of <paramref name="named"/> (see <see cref="IsPassingOn"/>) are closed framework types, enums or arrays.</summary>
    private static bool ArePartsClosed(INamedTypeSymbol named, out string why)
    {
        why = string.Empty;
        foreach (var argument in named.TypeArguments)
        {
            if (!IsClosedType(argument, out why))
            {
                return false;
            }
        }

        if (named.TypeArguments.Any(a => !IsFramework(a) && a.TypeKind is not (TypeKind.Enum or TypeKind.Array)))
        {
            why = $"'{named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' passes the call on to its parts";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the Verifiable generator writes the four relational operators (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>,
    /// <c>&gt;=</c>) for a <c>[TypeAlias]</c> or <c>[Refined]</c> type over <paramref name="underlying"/>
    /// (<c>RefinedStructEmitter</c>). The analyzer recognises those operators of another assembly by this rule too (#305):
    /// over any other type, an operator of that shape is the project's own.
    /// </summary>
    internal static bool GeneratedAliasHasRelationalOperators(ITypeSymbol underlying) =>
        RelationalAliasTypes.Contains(underlying.SpecialType);

    private static readonly ImmutableHashSet<SpecialType> RelationalAliasTypes = ImmutableHashSet.Create(
        SpecialType.System_Int32, SpecialType.System_Int64, SpecialType.System_UInt32, SpecialType.System_UInt64, SpecialType.System_Int16,
        SpecialType.System_UInt16, SpecialType.System_Byte, SpecialType.System_SByte, SpecialType.System_Decimal, SpecialType.System_Single,
        SpecialType.System_Double, SpecialType.System_Char);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, ImmutableHashSet<string>> CompilerWrittenByAssembly = new();

    /// <summary>
    /// Whether <paramref name="method"/>, read from another assembly's metadata, is recorded there as a member the
    /// compiler wrote (an auto-property's accessor, a record's synthesized member): so it has the meaning the language
    /// gives it. Metadata shows only <c>[CompilerGenerated]</c>, which anyone can write, so nothing else says so.
    /// </summary>
    internal static bool IsRecordedCompilerWritten(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        return method.ContainingAssembly is { } assembly &&
            method.GetDocumentationCommentId() is { Length: > 0 } id &&
            CompilerWrittenByAssembly.GetValue(assembly, static a => RecordedIds(a, CompilerWrittenKind)).Contains(id);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, ImmutableHashSet<string>> GeneratedByAssembly = new();

    /// <summary>
    /// Whether <paramref name="method"/>, read from another assembly's metadata, is recorded there as written by a
    /// Verifiable generator (<see cref="GeneratedKind"/>), in a checked build. A constructed generic method is never one:
    /// the entry names the definition, which is not what such a call runs as written.
    /// </summary>
    internal static bool IsRecordedGenerated(IMethodSymbol method) =>
        !method.IsGenericMethod &&
        method.OriginalDefinition is { ContainingAssembly: { } assembly } definition &&
        definition.GetDocumentationCommentId() is { Length: > 0 } id &&
        GeneratedByAssembly.GetValue(assembly, static a => RecordedIds(a, GeneratedKind)).Contains(id);

    /// <summary>
    /// The entries of <paramref name="kind"/> that <paramref name="assembly"/> carries, by member ID: none unless its
    /// record is believed (<see cref="BelievedEntries"/>).
    /// </summary>
    internal static ImmutableHashSet<string> RecordedIds(IAssemblySymbol assembly, string kind)
    {
        var ids = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var attribute in BelievedEntries(assembly))
        {
            if (IsTrueEntryOfKind(attribute.ConstructorArguments, kind, out var id))
            {
                ids.Add(id);
            }
        }

        return ids.ToImmutable();
    }

    /// <summary>A <c>VerifiableContractMetadata</c> attribute of the contracts library, with its three arguments.</summary>
    private static bool IsMetadataEntry(AttributeData attribute) =>
        string.Equals(ContractsName(attribute.AttributeClass), "Verifiable.Contracts.VerifiableContractMetadataAttribute", StringComparison.Ordinal) &&
        attribute.ConstructorArguments.Length >= 3;

    /// <summary>An entry (<paramref name="id"/>, <paramref name="kind"/>, <c>"true"</c>).</summary>
    private static bool IsTrueEntryOfKind(ImmutableArray<TypedConstant> arguments, string kind, out string id)
    {
        id = arguments[0].Value as string ?? string.Empty;
        if (arguments[0].Value is not string || arguments[1].Value is not string entryKind || arguments[2].Value is not string value)
        {
            return false;
        }

        return string.Equals(value, "true", StringComparison.Ordinal) && string.Equals(entryKind, kind, StringComparison.Ordinal);
    }
}
