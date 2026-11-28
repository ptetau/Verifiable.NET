using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;

namespace Verifiable.Query;

/// <summary>
/// Reads spec clause IDs (requirement R1, built in <see cref="ClauseCatalog"/>) for the agent commands:
/// which symbols carry a clause, for <c>check --clause</c> and <c>pack --clause</c>, and the clause text
/// from the manifest, for context packs.
/// </summary>
internal static class ClauseScope
{
    /// <summary><c>Type.Member</c> names of the symbols whose contracts or rules carry any of <paramref name="clauses"/>.</summary>
    public static List<string> SymbolsFor(Compilation compilation, IReadOnlyCollection<string> clauses) =>
        ClauseCatalog.CollectAll(compilation)
            .Where(c => c.Clause is not null && clauses.Contains(c.Clause))
            .Select(c => Name(c.Symbol))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    private static string Name(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { MethodKind: MethodKind.Constructor } m => $"{m.ContainingType.Name}.{m.ContainingType.Name}",
        IMethodSymbol m => $"{m.ContainingType?.Name}.{m.Name}",
        INamedTypeSymbol t => t.Name,
        _ => symbol.ContainingType is { } t ? $"{t.Name}.{symbol.Name}" : symbol.Name,
    };

    /// <summary>
    /// Clause ID to text, from <paramref name="manifestPath"/> or the <c>verifiable.clauses.json</c> beside the
    /// project or files. Empty when there is no readable manifest.
    /// </summary>
    public static Dictionary<string, string?> ManifestTexts(string? project, IReadOnlyList<string> files, string? manifestPath)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        manifestPath ??= Candidates(project, files).FirstOrDefault(File.Exists);
        if (manifestPath is null || !File.Exists(manifestPath)) return map;
        var manifest = ClauseManifest.Parse(File.ReadAllText(manifestPath));
        if (manifest.Errors.Count > 0) return map;
        foreach (var c in manifest.Clauses) map[c.Id] = c.Text;
        return map;
    }

    /// <summary>
    /// The files <c>dotnet build</c> would pass as AdditionalFiles: the clause manifest (or
    /// <paramref name="manifestPath"/>) and the contract lock, from beside the project or the files.
    /// </summary>
    public static List<string> AdditionalFiles(string? project, IReadOnlyList<string> files, string? manifestPath)
    {
        var list = new List<string>();
        var manifest = manifestPath ?? Candidates(project, files).FirstOrDefault(File.Exists);
        if (manifest is not null && File.Exists(manifest)) list.Add(Path.GetFullPath(manifest));
        var lockFile = Candidates(project, files)
            .Select(c => Path.Combine(Path.GetDirectoryName(c)!, ContractLockFile.FileName))
            .FirstOrDefault(File.Exists);
        if (lockFile is not null) list.Add(Path.GetFullPath(lockFile));
        return list;
    }

    private static IEnumerable<string> Candidates(string? project, IReadOnlyList<string> files)
    {
        if (!string.IsNullOrWhiteSpace(project))
        {
            var full = Path.GetFullPath(project!);
            var dir = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            if (dir is not null) yield return Path.Combine(dir, ClauseManifest.FileName);
        }
        foreach (var f in files)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(f));
            if (dir is not null) yield return Path.Combine(dir, ClauseManifest.FileName);
        }
    }
}
