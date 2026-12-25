using System.Collections.Generic;
using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Writes the <c>CheckedBuild</c> entry (#250): the assembly attribute that tells other assemblies this build ran the
/// Verifiable analyzers with every check at full strength, so they may believe its <c>Checked</c> entries. It ships in
/// the analyzers' own assembly, so a build that leaves that assembly out (removes it from <c>@(Analyzer)</c>) writes no
/// entry, and its <c>Checked</c> entries count for nothing.
/// </summary>
/// <remarks>
/// A generator cannot see whether the analyzers ran or what they reported, so the entry is left out of every build
/// that could pass without them checking everything (a withheld entry, <c>withheld:&lt;reason&gt;</c>, is written in its
/// place, <see cref="CheckedCodeRules.WithheldPrefix"/>, which a caller believes over any positive entry beside it):
/// <list type="bullet">
/// <item>analyzers skipped (<c>RunAnalyzers</c> or <c>RunAnalyzersDuringBuild</c> false, <c>_SkipAnalyzers</c> true) or a
/// design-time build (where <c>VerifiableIdeLiveProving=cache-only</c> skips proof);</item>
/// <item>a proof error allowed to pass (<c>VerifiableAllowWeakenedProofs</c>, <c>VerifiableAllowMissingZ3</c>) or proof
/// limited to some methods (<c>VerifiableScope</c>);</item>
/// <item>any Verifiable diagnostic lowered or switched off, by <c>&lt;NoWarn&gt;</c>, a ruleset, an <c>.editorconfig</c>
/// or <c>.globalconfig</c> severity (also a category or bulk one), a <c>#pragma warning disable</c> or a
/// <c>[SuppressMessage]</c>: the same audit <c>VER107</c> runs (<see cref="ProofSuppressionAuditor.WeakensAnyCheck"/>), so
/// switching <c>VER107</c> off does not hide it;</item>
/// <item>a module initializer that is neither <c>[Verifiable]</c> nor trusted by hand
/// (<see cref="RuntimeCalledCode.IsAccepted"/>): it runs before any code of the assembly that another assembly calls;</item>
/// <item>any of <see cref="RequiredProperties"/> not visible to the compiler (taken out of <c>CompilerVisibleProperty</c>);</item>
/// <item>an option that adds an assumption about callers (<c>VerifiableClosedEnums</c>,
/// <c>VerifiableNonDefaultImmutableArrays</c>, or <c>verifiable.non_default_immutable_arrays</c> for any file);</item>
/// <item>a file at a Verifiable generator's output path, or a <c>[VerifiableContractMetadata]</c>, in the source: either
/// was written by hand, since a generator sees no generator's output.</item>
/// </list>
/// It also reports, as <c>VER108</c>, every file of the source at a Verifiable generator's output path, which the
/// analyzers cannot tell from generated output.
/// The positive entry's value is <see cref="CheckedCodeRules.CheckedBuildStamp"/> (the format and the Verifiable package
/// version), and a caller believes it only when both are its own (#394). A build without the analyzers' assembly writes neither entry and reports nothing, so one that
/// writes every entry by hand is believed: that remains a trust boundary (docs/trusted-core.md).
/// A build that forces these properties to the values of a checked build (a <c>.globalconfig</c> that sets
/// <c>build_property.RunAnalyzers = true</c> while the analyzers are off) is not detected: a generator sees only these
/// values, and nothing in the compilation shows whether the analyzers run. That is deliberate subversion, like writing
/// the entry by hand without the analyzers (docs/trusted-core.md).
/// What the build runs besides is trusted: other analyzers, generators and diagnostic suppressors run code inside the
/// compiler and could change anything.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class VerifiedBuildGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var input = context.CompilationProvider.Combine(context.AnalyzerConfigOptionsProvider);
        context.RegisterImplementationSourceOutput(input, static (spc, pair) =>
        {
            var (compilation, options) = pair;

            ReportSourceFiles(spc, compilation);

            if (CheckedCodeRules.IsContractsAssembly(compilation.Assembly))
            {
                spc.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.AssemblyNamedLikeContracts, Location.None, compilation.Assembly.Identity.Name));
            }

            if (compilation.GetTypeByMetadataName("Verifiable.Contracts.VerifiableContractMetadataAttribute") is null ||
                compilation.AssemblyName is not { Length: > 0 } name)
            {
                return;
            }

            // A build that is not checked says so (#250): a caller distrusts an assembly with this entry even beside a
            // positive one, which a file written by hand could carry (CheckedCodeRules.WithheldPrefix).
            var withheld = WithheldReason(compilation, options, spc.CancellationToken);
            ReportWithheld(spc, compilation, options, withheld);
            spc.AddSource(
                HintName,
                GeneratorOutputMarker.Stamp(Source(name, withheld is null ? CheckedCodeRules.CheckedBuildStamp : CheckedCodeRules.WithheldPrefix + withheld)));
        });
    }

    /// <summary>The hint name of the file this generator adds.</summary>
    internal const string HintName = "VerifiableCheckedBuild.g.cs";

    /// <summary>
    /// The text of the file this generator adds (before its marker line): the one <c>CheckedBuild</c> entry of the assembly
    /// <paramref name="assemblyName"/>, with the value <paramref name="value"/>. Nothing else is ever in it, which the
    /// analyzer checks of every file at this generator's path (#355).
    /// </summary>
    internal static string Source(string assemblyName, string value) =>
        "// <auto-generated />\n" +
        "[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(" +
        Literal(assemblyName) + ", \"" + CheckedCodeRules.CheckedBuildKind + "\", " + Literal(value) + ")]\n";

    /// <summary>
    /// Tells the library's author that this build is not recorded as checked (<c>VER109</c>, a warning, #306): every
    /// project that uses the library gets <c>VER101</c> at each use, and nothing in this build would otherwise say why.
    /// Not for a design-time build (an IDE's, which ships nothing).
    /// </summary>
    private static void ReportWithheld(SourceProductionContext spc, Compilation compilation, AnalyzerConfigOptionsProvider options, string? withheld)
    {
        if (withheld is null || IsSet(options.GlobalOptions, "DesignTimeBuild", value: true))
        {
            return;
        }

        var (cause, fix) = DescribeWithheld(withheld, compilation, options, spc.CancellationToken);
        spc.ReportDiagnostic(Diagnostic.Create(
            VerifiableDescriptors.CheckedBuildWithheld,
            Location.None,
            $"This build is not recorded as checked (CheckedBuild = withheld:{withheld}): {cause}. Projects that use '{compilation.AssemblyName}' " +
            $"get VER101 at every use of it, since they believe none of its entries. {fix}"));
    }

    /// <summary>What the <paramref name="reason"/> means for this build, and how to undo it.</summary>
    private static (string Cause, string Fix) DescribeWithheld(string reason, Compilation compilation, AnalyzerConfigOptionsProvider options, System.Threading.CancellationToken ct)
    {
        const string RemoveFix = "Remove it to get the checked status back.";
        return reason switch
        {
            "diagnostics-weakened" => (
                ProofSuppressionAuditor.FirstWeakening(compilation, options, Suppressions(compilation, ct), ct) ?? "a Verifiable diagnostic is lowered or switched off",
                "Remove the setting (VER107 reports it only in files with [Verifiable] code; this check looks at every file, also vendored or generated ones)."),
            "analyzers-skipped" => ("the Verifiable analyzers did not run (RunAnalyzers or RunAnalyzersDuringBuild is false, or _SkipAnalyzers is true)", RemoveFix),
            "proofs-weakened" => ("VerifiableAllowWeakenedProofs, VerifiableAllowMissingZ3 or VerifiableScope is set", RemoveFix),
            "caller-assumptions" => ("VerifiableClosedEnums, VerifiableNonDefaultImmutableArrays or verifiable.non_default_immutable_arrays adds an assumption about callers", RemoveFix),
            "module-initializer" => ("a [ModuleInitializer] method is neither [Verifiable] nor trusted by hand, and it runs before any code that other assemblies call", "Mark it [Verifiable] (or [PureAxiom] to trust it by hand)."),
            CheckedCodeRules.WithheldForFileAtGeneratorPath => (
                "a file in the source is at the output path of a Verifiable generator (VER108)", "Move or rename the file."),
            CheckedCodeRules.WithheldForHandWrittenMetadata => (
                "the source holds a [VerifiableContractMetadata] written by hand (VER108)", "Remove the attribute."),
            CheckedCodeRules.WithheldForContractsAssemblyName => (
                "the assembly is named like the Verifiable contracts library (VER108)", "Rename the assembly."),
            _ => ($"the property '{reason.Substring(reason.IndexOf(':') + 1)}' does not reach the compiler, so the build cannot be told checked", "Add it back to CompilerVisibleProperty (Verifiable.NET.props lists it)."),
        };
    }

    /// <summary>
    /// The build properties this generator decides from. Each must reach it (as a <c>CompilerVisibleProperty</c>, which
    /// <c>Verifiable.NET.props</c> lists): a build that hides one, by removing it from <c>CompilerVisibleProperty</c>, may
    /// have set it to anything, so it is not checked (#250).
    /// </summary>
    internal static readonly string[] RequiredProperties =
    [
        "RunAnalyzers", "RunAnalyzersDuringBuild", "_SkipAnalyzers", "DesignTimeBuild",
        ProofSuppressionAuditor.AllowWeakenedProofsProperty, "VerifiableAllowMissingZ3", ProofSuppressionAuditor.ScopeProperty,
        ClosedEnumsProperty, NonDefaultImmutableArraysProperty,
    ];

    /// <summary>Proves every enum value is a named member: an assumption about code outside the library (#250).</summary>
    internal const string ClosedEnumsProperty = "VerifiableClosedEnums";

    /// <summary>Proves every <c>ImmutableArray</c> is not default: an assumption about code outside the library (#250).</summary>
    internal const string NonDefaultImmutableArraysProperty = "VerifiableNonDefaultImmutableArrays";

    /// <summary>The <c>.editorconfig</c> key that sets <see cref="NonDefaultImmutableArraysProperty"/> for one file.</summary>
    internal const string NonDefaultImmutableArraysKey = "verifiable.non_default_immutable_arrays";

    /// <summary>Whether a build of <paramref name="compilation"/> with <paramref name="options"/> passes only when every Verifiable check passed at full strength.</summary>
    internal static bool IsCheckedBuild(Compilation compilation, AnalyzerConfigOptionsProvider options, System.Threading.CancellationToken ct) =>
        WithheldReason(compilation, options, ct) is null;

    /// <summary>
    /// Why a build of <paramref name="compilation"/> with <paramref name="options"/> is not a checked build (one that passes
    /// only when every Verifiable check passed at full strength), as a short word written into the withheld entry; null
    /// when it is one.
    /// </summary>
    internal static string? WithheldReason(Compilation compilation, AnalyzerConfigOptionsProvider options, System.Threading.CancellationToken ct)
    {
        // These two first: a caller believes nothing of a build that holds metadata written by hand, whatever else it
        // lacks (CheckedCodeRules.WithheldForFileAtGeneratorPath).
        // A file at the path a Verifiable generator's output has is left out of analysis when it carries a valid
        // stamp, and a generator never sees another generator's output: one here was written by hand to pass as
        // generated code, so its code is not checked.
        if (compilation.SyntaxTrees.Any(t => CheckedCodeRules.LooksLikeVerifiableGeneratorFile(t.FilePath)))
        {
            return CheckedCodeRules.WithheldForFileAtGeneratorPath;
        }

        // An assembly named like the contracts library, whose own types pass for the library's (VER108).
        if (CheckedCodeRules.IsContractsAssembly(compilation.Assembly))
        {
            return CheckedCodeRules.WithheldForContractsAssemblyName;
        }

        // A [VerifiableContractMetadata] written by hand says what it likes about the assembly (VER108).
        if (CheckedCodeRules.HasHandWrittenContractMetadata(compilation.Assembly))
        {
            return CheckedCodeRules.WithheldForHandWrittenMetadata;
        }

        var global = options.GlobalOptions;
        if (RequiredProperties.FirstOrDefault(p => Value(global, p) is null) is { } hidden)
        {
            return "hidden-property:" + hidden;
        }

        if (IsSet(global, "RunAnalyzers", value: false) ||
            IsSet(global, "RunAnalyzersDuringBuild", value: false) ||
            IsSet(global, "_SkipAnalyzers", value: true) ||
            IsSet(global, "DesignTimeBuild", value: true))
        {
            return "analyzers-skipped";
        }

        if (IsSet(global, ProofSuppressionAuditor.AllowWeakenedProofsProperty, value: true) ||
            IsSet(global, "VerifiableAllowMissingZ3", value: true) ||
            Smt.VerifiableSmtAnalyzer.ParseScope(Value(global, ProofSuppressionAuditor.ScopeProperty)) is not null)
        {
            return "proofs-weakened";
        }

        // An option that adds an assumption proves the library's code only for the callers it assumes (every enum value
        // named, no default ImmutableArray), which the library cannot promise of callers in other assemblies.
        if (IsSet(global, ClosedEnumsProperty, value: true) ||
            IsSet(global, NonDefaultImmutableArraysProperty, value: true) ||
            compilation.SyntaxTrees.Any(t => IsTrue(options.GetOptions(t), NonDefaultImmutableArraysKey)))
        {
            return "caller-assumptions";
        }

        if (RuntimeCalledCode.ModuleInitializers(compilation).Any(m => !RuntimeCalledCode.IsAccepted(compilation, m)))
        {
            return "module-initializer";
        }

        return ProofSuppressionAuditor.WeakensAnyCheck(compilation, options, Suppressions(compilation, ct), ct) ? "diagnostics-weakened" : null;
    }

    /// <summary>
    /// The errors about files of the project's own source: a generator sees no generator's output, the analyzers see both.
    /// </summary>
    private static void ReportSourceFiles(SourceProductionContext spc, Compilation compilation)
    {
        // A generator sees only the source, never a generator's output: a file at the path a Verifiable generator's
        // output has was written by hand to pass as one, with a stamp copied from a real one (#250). The analyzers
        // see generated files too, so only a generator can tell it apart; it is an error wherever it is.
        foreach (var tree in compilation.SyntaxTrees.Where(t => CheckedCodeRules.LooksLikeVerifiableGeneratorFile(t.FilePath) || CheckedCodeRules.IsRegexGeneratorPath(t.FilePath)))
        {
            spc.ReportDiagnostic(Diagnostic.Create(
                CheckedCodeRules.IsRegexGeneratorPath(tree.FilePath) ? VerifiableDescriptors.FileAtRegexGeneratorPath : VerifiableDescriptors.FileAtGeneratorOutputPath,
                Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(0, 0)),
                tree.FilePath));
        }

        if (!CheckedCodeRules.IsContractsAssembly(compilation.Assembly))
        {
            foreach (var tree in compilation.SyntaxTrees.Where(t => ProofSuppressionAuditor.HidesContractsCode(compilation.GetSemanticModel(t), spc.CancellationToken)))
            {
                spc.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.VerifiableDiagnosticSuppressed, Location.None,
                    $"`#pragma warning disable` with no IDs in '{tree.FilePath}', a file of this project that looks generated, hides the errors of its code"));
            }
        }
    }

    /// <summary>The <c>[SuppressMessage]</c> attributes of the project's source.</summary>
    private static System.Collections.Concurrent.ConcurrentBag<ProofSuppressionAuditor.AttributeFinding> Suppressions(Compilation compilation, System.Threading.CancellationToken ct)
    {
        System.Collections.Concurrent.ConcurrentBag<ProofSuppressionAuditor.AttributeFinding> found = [];
        foreach (var tree in compilation.SyntaxTrees)
        {
            ProofSuppressionAuditor.CollectAttributes(compilation.GetSemanticModel(tree), found, ct);
        }

        return found;
    }

    private static string? Value(AnalyzerConfigOptions options, string property) =>
        options.TryGetValue("build_property." + property, out var raw) ? raw : null;

    private static bool IsTrue(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out var raw) &&
        (string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || string.Equals(raw?.Trim(), "1", StringComparison.Ordinal));

    private static bool IsSet(AnalyzerConfigOptions options, string property, bool value)
    {
        var raw = Value(options, property)?.Trim();
        return value
            ? string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "1", StringComparison.Ordinal)
            : string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "0", StringComparison.Ordinal);
    }

    private static string Literal(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
