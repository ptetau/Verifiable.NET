using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;

namespace Verifiable.Query;

/// <summary>
/// Builds the <c>verifiable-query holes</c> JSON array: one record per <c>Spec.Hole</c>, in file and line order. The
/// records are the same ones the build prints with <c>VERIFIABLE_AGENT=1</c>.
/// </summary>
internal static class HoleReport
{
    /// <summary>The report JSON, the number of holes, and an error message when the manifest could not be read.</summary>
    internal sealed record Result(string Json, int HoleCount, string? ErrorMessage);

    public static Result Build(Compilation compilation, string baseDir, string? manifestPath)
    {
        ClauseManifest? manifest = null;
        if (manifestPath is not null)
        {
            if (!File.Exists(manifestPath))
            {
                return new Result(string.Empty, 0, $"Clause manifest not found: '{manifestPath}'.");
            }

            manifest = ClauseManifest.Parse(File.ReadAllText(manifestPath));
            if (manifest.Errors.Count > 0)
            {
                var lines = manifest.Errors.Select(e => $"{Path.GetFileName(manifestPath)}: {e.Message}");
                return new Result(string.Empty, 0, string.Join(Environment.NewLine, lines));
            }
        }

        var holes = HoleCatalog.Holes(ClauseCatalog.CollectAll(compilation));
        var records = holes.Select(h =>
        {
            var text = h.Clause is null ? null : manifest?.Clauses.FirstOrDefault(c => c.Id == h.Clause)?.Text;
            return "  " + HoleCatalog.Record(compilation, h, text, RelativePath(h.Location.GetLineSpan().Path, baseDir));
        });

        var json = holes.Count == 0 ? "[]" : "[\n" + string.Join(",\n", records) + "\n]";
        return new Result(json, holes.Count, null);
    }

    private static string RelativePath(string path, string baseDir)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var rel = Path.IsPathRooted(path) ? Path.GetRelativePath(baseDir, path) : path;
        return rel.Replace('\\', '/');
    }
}
