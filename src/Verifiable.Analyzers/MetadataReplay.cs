using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.GeneratorReplay;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Checks the file <c>ContractMetadataGenerator</c> adds against the whole compilation (#348). A source generator sees
/// the project's source and no other generator's output, so the entries it writes describe the project as if that
/// output were not there. Another generator can add a field or a constructor to a type, or a member or a type that
/// changes what a name or an overload in the project's code binds to (a constant of the same name in the type, a
/// nearer namespace, a better overload of a base constructor). No count of declarations catches that. So this runs the
/// generator's own extraction on the compilation without the Verifiable generators' output (which is what the generator
/// saw, plus every other generator's output) and compares, member by member, with what the generator wrote: a member
/// whose entries differ is reported (<c>VER108</c>). A member only the other output declares has no entries in the
/// generator's file, so other assemblies see it as unchecked, and it is not reported.
/// </summary>
internal static class MetadataReplay
{
    private const string AttributeLinePrefix = "[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(";

    /// <summary>The member ids whose entries differ, each with the kinds of entry that differ.</summary>
    internal static IEnumerable<(string MemberId, string Kinds)> Replay(Compilation compilation, CancellationToken cancellationToken)
    {
        // Every file at the generator's path, not only the first: another generator could add one there (#355), and
        // GeneratorOutputReplay reports it as well when its path has an extra part.
        var written = compilation.SyntaxTrees.Where(IsMetadataGeneratorOutput).ToList();
        if (written.Count == 0)
        {
            return [];
        }

        var verifiableOutput = compilation.SyntaxTrees
            .Where(t => VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(t) || VerifiableSymbolHelpers.IsVerifiedBuildOutput(t) ||
                VerifiableSymbolHelpers.IsEntryGuardOutput(t))
            .ToList();
        var seen = compilation.RemoveSyntaxTrees(verifiableOutput);
        var entries = ContractMetadataGenerator.EntriesFor(seen, cancellationToken)?.ToList() ?? [];
        var recomputed = ContractMetadataGenerator.Format(entries);
        var recomputedLines = new System.Lazy<Dictionary<string, List<(string Kind, string Line)>>>(() => LinesByMember(recomputed ?? string.Empty));
        return written
            .Select(tree => tree.GetText(cancellationToken).ToString())
            .Where(text => recomputed is null || !string.Equals(GeneratorOutputMarker.Stamp(recomputed), text, System.StringComparison.Ordinal))
            .SelectMany(text => Differences(LinesByMember(text), recomputedLines.Value))
            .Distinct()
            .ToList();
    }

    private static IEnumerable<(string MemberId, string Kinds)> Differences(
        Dictionary<string, List<(string Kind, string Line)>> written,
        Dictionary<string, List<(string Kind, string Line)>> recomputed)
    {
        foreach (var pair in written.OrderBy(p => p.Key, System.StringComparer.Ordinal))
        {
            var now = recomputed.TryGetValue(pair.Key, out var lines) ? lines : [];
            if (now.Select(l => l.Line).SequenceEqual(pair.Value.Select(l => l.Line), System.StringComparer.Ordinal))
            {
                continue;
            }

            var kinds = pair.Value.Concat(now)
                .Where(l => !pair.Value.Contains(l) || !now.Contains(l))
                .Select(l => l.Kind)
                .Distinct(System.StringComparer.Ordinal)
                .OrderBy(k => k, System.StringComparer.Ordinal);
            yield return (pair.Key, string.Join(", ", kinds) + " entries");
        }
    }

    /// <summary>The attribute lines of a file in the generator's format (one entry per line), by member id, in order.</summary>
    private static Dictionary<string, List<(string Kind, string Line)>> LinesByMember(string text)
    {
        var byMember = new Dictionary<string, List<(string Kind, string Line)>>(System.StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith(AttributeLinePrefix, System.StringComparison.Ordinal) ||
                SyntaxFactory.ParseCompilationUnit(line).AttributeLists.FirstOrDefault()?.Attributes.FirstOrDefault()?.ArgumentList is not { Arguments.Count: >= 2 } arguments ||
                arguments.Arguments[0].Expression is not LiteralExpressionSyntax id ||
                arguments.Arguments[1].Expression is not LiteralExpressionSyntax kind)
            {
                continue;
            }

            if (!byMember.TryGetValue(id.Token.ValueText, out var lines))
            {
                byMember[id.Token.ValueText] = lines = [];
            }

            lines.Add((kind.Token.ValueText, line));
        }

        return byMember;
    }

    /// <summary>Whether <paramref name="tree"/> is the file <c>ContractMetadataGenerator</c> adds.</summary>
    private static bool IsMetadataGeneratorOutput(SyntaxTree tree)
    {
        if (!VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree))
        {
            return false;
        }

        var parts = tree.FilePath.Split('/', '\\');
        return parts.Length >= 2 &&
            string.Equals(parts[parts.Length - 1], ContractMetadataGenerator.HintName, System.StringComparison.Ordinal) &&
            string.Equals(parts[parts.Length - 2], VerifiableSymbolHelpers.GeneratorAssemblyName + "." + nameof(ContractMetadataGenerator), System.StringComparison.Ordinal);
    }
}
