using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.GeneratorReplay;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Checks every file at a Verifiable generator's output path against what that generator writes for the whole
/// compilation (#354, #355). The analyzers leave such a file out of proof (or prove it as the generator's), and other
/// assemblies believe the <c>[VerifiableContractMetadata]</c> in it as the generator's. Two things could make that wrong:
/// <list type="bullet">
/// <item>Another source generator's output, which no Verifiable generator sees, changes what the file means: a better
/// constructor overload for a <c>[MapTo]</c> projection, a constant that the contracts an <c>[EffectiveFrom]</c>
/// dispatcher repeats bind to (#354). The generators decide from what they see, so this replays them, from their own code
/// compiled into the analyzers, on the compilation without the Verifiable generators' output (what they saw, plus every
/// other generator's output). A file whose text differs from the replay's is reported.</item>
/// <item>Another generator adds a file that only poses as a Verifiable generator's: a hint name with <c>/</c> in it gives
/// it a path that ends like one, and the marker is a hash anyone can compute (#355). Its path has more parts than the
/// genuine files' (they all share one root, the folder Roslyn puts generated files in), and no Verifiable generator
/// writes it, so it is reported either way.</item>
/// </list>
/// The contract metadata generator's own file is replayed member by member (<see cref="MetadataReplay"/>), since that
/// generator also describes other generators' members when it sees them. A <c>VerifiedBuildGenerator</c> file is checked
/// to hold exactly the one <c>CheckedBuild</c> entry that generator writes: a withheld entry beside it wins over a positive
/// one (<see cref="CheckedCodeRules.WithheldPrefix"/>), so a second one changes nothing a caller believes.
/// </summary>
internal static class GeneratorOutputReplay
{
    /// <summary>A file at a Verifiable generator's path that is not what it writes, with why.</summary>
    internal sealed record Finding(SyntaxTree Tree, string Generator, string Problem);

    /// <summary>The files at a Verifiable generator's output path that are not what it writes for this compilation.</summary>
    internal static List<Finding> Check(Compilation compilation, CancellationToken cancellationToken)
    {
        var ours = compilation.SyntaxTrees
            .Where(t => VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(t) || VerifiableSymbolHelpers.IsVerifiedBuildOutput(t))
            .ToList();
        var findings = new List<Finding>();
        if (ours.Count == 0)
        {
            return findings;
        }

        // Roslyn puts every generator's files in one folder, <root>/<generator assembly>/<generator type>/<hint name>, and
        // the Verifiable generators' hint names have no '/'. A file with more parts sits in another generator's folder.
        var root = ours.Select(t => Root(t.FilePath)).OrderBy(r => r.Length).First();
        var replayed = new System.Lazy<Dictionary<(string Generator, string HintName), string>>(
            () => Replay(compilation.RemoveSyntaxTrees(ours), cancellationToken));
        foreach (var tree in ours)
        {
            var generator = VerifiableSymbolHelpers.VerifiableGeneratorOf(tree.FilePath) ?? nameof(VerifiedBuildGenerator);
            var problem = !string.Equals(Root(tree.FilePath), root, System.StringComparison.Ordinal)
                ? "its path has more parts than the other Verifiable generator files' (a hint name with '/' in it), so another generator wrote it"
                : ProblemOf(compilation, tree, generator, replayed, cancellationToken);
            if (problem is not null)
            {
                findings.Add(new Finding(tree, generator, problem));
            }
        }

        return findings;
    }

    private static string? ProblemOf(
        Compilation compilation, SyntaxTree tree, string generator,
        System.Lazy<Dictionary<(string Generator, string HintName), string>> replayed, CancellationToken cancellationToken)
    {
        var text = tree.GetText(cancellationToken).ToString();
        var hintName = tree.FilePath.Substring(tree.FilePath.LastIndexOfAny(['/', '\\']) + 1);
        switch (generator)
        {
            case nameof(VerifiedBuildGenerator):
                return IsCheckedBuildFile(compilation, text) ? null : "it is not the one CheckedBuild entry that generator writes";
            case nameof(ContractMetadataGenerator):
                // Its entries are replayed member by member (MetadataReplay), since in the whole compilation the generator
                // also describes other generators' members; here only that the file holds nothing else.
                return HoldsOnlyMetadata(text) ? null : "it holds more than the [VerifiableContractMetadata] entries that generator writes";
        }

        if (!replayed.Value.TryGetValue((generator, hintName), out var expected))
        {
            return "that generator writes no such file for this compilation";
        }

        return string.Equals(expected, text, System.StringComparison.Ordinal)
            ? null
            : "that generator writes it differently when it sees the other source generators' output, which changes what the code it describes means (" + FirstDifference(text, expected) + ")";
    }

    /// <summary>
    /// What the Verifiable generators (but the contract metadata generator, see <see cref="MetadataReplay"/>) write for
    /// <paramref name="seen"/>, by generator and hint name: their own code, compiled into the analyzers, run as Roslyn runs
    /// them, with the parse options of the compilation's own files. They read no build options and no additional files.
    /// </summary>
    private static Dictionary<(string Generator, string HintName), string> Replay(Compilation seen, CancellationToken cancellationToken)
    {
        var parseOptions = seen.SyntaxTrees.Select(t => t.Options).OfType<CSharpParseOptions>().FirstOrDefault() ?? CSharpParseOptions.Default;
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [
                new TypeAliasGenerator().AsSourceGenerator(),
                new InboundPortGenerator().AsSourceGenerator(),
                new MapToGenerator().AsSourceGenerator(),
                new DatedRulesGenerator().AsSourceGenerator(),
                new EffectsGenerator().AsSourceGenerator(),
            ],
            parseOptions: parseOptions);
        var run = driver.RunGenerators(seen, cancellationToken).GetRunResult();
        var files = new Dictionary<(string, string), string>();
        foreach (var result in run.Results)
        {
            var generator = result.Generator.GetGeneratorType().Name;
            foreach (var source in result.GeneratedSources)
            {
                files[(generator, source.HintName)] = source.SourceText.ToString();
            }
        }

        return files;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a file <c>VerifiedBuildGenerator</c> writes for <paramref name="compilation"/>:
    /// the one <c>CheckedBuild</c> entry of this assembly, positive (this format) or withheld, and nothing else.
    /// </summary>
    private static bool IsCheckedBuildFile(Compilation compilation, string text)
    {
        if (compilation.AssemblyName is not { Length: > 0 } name)
        {
            return false;
        }

        var entry = CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<AttributeSyntax>().FirstOrDefault();
        if (entry?.ArgumentList is not { Arguments.Count: 3 } arguments ||
            arguments.Arguments[2].Expression is not LiteralExpressionSyntax value ||
            !value.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return false;
        }

        var stated = value.Token.ValueText;
        return (string.Equals(stated, CheckedCodeRules.CheckedBuildFormat, System.StringComparison.Ordinal) ||
                stated.StartsWith(CheckedCodeRules.WithheldPrefix, System.StringComparison.Ordinal)) &&
            string.Equals(text, GeneratorOutputMarker.Stamp(VerifiedBuildGenerator.Source(name, stated)), System.StringComparison.Ordinal);
    }

    /// <summary>Whether <paramref name="text"/> declares nothing but <c>[assembly: VerifiableContractMetadata]</c> attributes.</summary>
    private static bool HoldsOnlyMetadata(string text) =>
        CSharpSyntaxTree.ParseText(text).GetRoot() is CompilationUnitSyntax { Members.Count: 0, Usings.Count: 0, Externs.Count: 0 } unit &&
        unit.AttributeLists.All(list =>
            list.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) == true &&
            list.Attributes.All(a => string.Equals(a.Name.ToString(), "global::Verifiable.Contracts.VerifiableContractMetadata", System.StringComparison.Ordinal)));

    /// <summary>The path up to the generator assembly's folder (the last three parts removed), with its separator.</summary>
    private static string Root(string path)
    {
        var end = path.Length;
        for (var i = 0; i < 3 && end > 0; i++)
        {
            end = path.LastIndexOfAny(['/', '\\'], end - 1) is var at && at >= 0 ? at : 0;
        }

        return path.Substring(0, end);
    }

    /// <summary>The first line where <paramref name="written"/> and <paramref name="expected"/> differ, shortened.</summary>
    private static string FirstDifference(string written, string expected)
    {
        var a = written.Split('\n');
        var b = expected.Split('\n');
        for (var i = 0; i < System.Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i].TrimEnd('\r') : string.Empty;
            var y = i < b.Length ? b[i].TrimEnd('\r') : string.Empty;
            if (!string.Equals(x, y, System.StringComparison.Ordinal))
            {
                return $"line {(i + 1).ToString(CultureInfo.InvariantCulture)}: '{Short(x)}' where it writes '{Short(y)}'";
            }
        }

        return "the line ends differ";
    }

    private static string Short(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length <= 100 ? trimmed : trimmed.Substring(0, 97) + "...";
    }
}
