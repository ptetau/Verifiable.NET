using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers;

namespace Verifiable.Query;

/// <summary>
/// <c>verifiable-query lock</c>: writes or refreshes <c>verifiable.lock.json</c> (what the spec pipeline calls after it
/// emits code), and with <c>--check</c> reports how the source differs from it. Hashes come from the same
/// <c>ContractFingerprint</c> the VER405-VER407 analyzer uses, so a lock written here is a lock the build accepts.
/// </summary>
internal static class LockCommand
{
    /// <summary>Outcome of a run: the exit code and what to print.</summary>
    internal sealed record Result(int ExitCode, string? Output, string? Error);

    /// <summary>A member with a contract, as found in source.</summary>
    internal sealed record Candidate(string Id, string Display, ContractFingerprint Fingerprint);

    public static string DefaultLockPath(string baseDir) => Path.Combine(baseDir, ContractLockFile.FileName);

    /// <summary>Every lockable member with a contract in source, leaving out only the Verifiable generators' own output, sorted by documentation ID.</summary>
    public static List<Candidate> Collect(Compilation compilation)
    {
        var found = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is not (BaseTypeDeclarationSyntax or BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax))
                {
                    continue;
                }

                if (model.GetDeclaredSymbol(node) is not { } symbol || ContractFingerprint.SymbolId(symbol) is not { } id || found.ContainsKey(id))
                {
                    continue;
                }

                if (ContractFingerprint.Compute(symbol, compilation) is { HasContract: true } fp)
                {
                    found[id] = new Candidate(id, ClauseCatalog.DisplaySymbol(symbol), fp);
                }
            }
        }

        return found.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Writes (or refreshes) the lock at <paramref name="lockPath"/>.</summary>
    public static Result Write(Compilation compilation, string lockPath, IReadOnlyList<string> patterns)
    {
        var existing = new List<(string Symbol, string Hash, string? Clause)>();
        if (patterns.Count > 0 && File.Exists(lockPath))
        {
            var parsed = ContractLockFile.Parse(File.ReadAllText(lockPath));
            if (parsed.Errors.Count > 0)
            {
                return new Result(3, null, string.Join(Environment.NewLine, parsed.Errors.Select(e => $"{ContractLockFile.FileName}: {e.Message}")));
            }

            existing.AddRange(parsed.Entries.Where(e => !MatchesAny(patterns, e.Symbol, e.Symbol)).Select(e => (e.Symbol, e.Hash, e.Clause)));
        }

        var fresh = Collect(compilation).Where(c => patterns.Count == 0 || MatchesAny(patterns, c.Id, c.Display)).ToList();
        if (patterns.Count > 0 && fresh.Count == 0 && existing.Count == 0)
        {
            return new Result(3, null, "No member with a contract matches --symbols " + string.Join(", ", patterns) + ".");
        }

        var entries = existing.Concat(fresh.Select(c => (c.Id, c.Fingerprint.Hash, c.Fingerprint.Clauses.Count > 0 ? string.Join(", ", c.Fingerprint.Clauses) : null)));
        var text = ContractLockFile.Serialize(entries);
        var dir = Path.GetDirectoryName(Path.GetFullPath(lockPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(lockPath, text, new UTF8Encoding(false));
        var written = AgentOutput.Envelope("lock", "lock", AgentOutcome.Proved, true, w =>
        {
            w.WriteString("mode", "write");
            w.WriteNumber("locked", entries.Count());
            w.WriteNumber("refreshed", fresh.Count);
            w.WriteString("file", AgentOutput.NormalizePath(lockPath));
            w.WriteStartArray("changed");
            w.WriteEndArray();
            w.WriteStartArray("missing");
            w.WriteEndArray();
            w.WriteStartArray("unlocked");
            w.WriteEndArray();
        });
        return new Result(0, written, null);
    }

    /// <summary>Compares the source with the lock at <paramref name="lockPath"/> and builds the JSON report.</summary>
    public static Result Check(Compilation compilation, string lockPath, string baseDir, IReadOnlyList<string> patterns)
    {
        if (!File.Exists(lockPath))
        {
            return new Result(3, null, $"Contract lock not found: '{lockPath}'.");
        }

        var lockFile = ContractLockFile.Parse(File.ReadAllText(lockPath));
        if (lockFile.Errors.Count > 0)
        {
            return new Result(3, null, string.Join(Environment.NewLine, lockFile.Errors.Select(e => $"{Path.GetFileName(lockPath)}: {e.Message}")));
        }

        var findings = ContractLockChecker.Check(compilation, lockFile)
            .Where(f => patterns.Count == 0 || MatchesAny(patterns, f.Entry.Symbol, f.Display))
            .OrderBy(f => f.Entry.Symbol, StringComparer.Ordinal)
            .ToList();
        var lockedIds = new HashSet<string>(lockFile.Entries.Select(e => e.Symbol), StringComparer.Ordinal);
        var unlocked = Collect(compilation).Where(c => !lockedIds.Contains(c.Id)).Where(c => patterns.Count == 0 || MatchesAny(patterns, c.Id, c.Display)).ToList();

        var outcome = findings.Count == 0 ? AgentOutcome.Proved : AgentOutcome.Refuted;
        var json = AgentOutput.Envelope("lock", "lock", outcome, true, w =>
        {
            w.WriteString("mode", "check");
            w.WriteNumber("locked", lockFile.Entries.Count);

            w.WriteStartArray("changed");
            foreach (var f in findings.Where(f => f.IsChanged))
            {
                var span = f.Actual!.Location.GetLineSpan();
                w.WriteStartObject();
                w.WriteString("symbol", f.Entry.Symbol);
                w.WriteString("display", f.Display);
                if (f.ClauseText is { } c) w.WriteString("clause", c); else w.WriteNull("clause");
                w.WriteString("expected", f.Entry.Hash);
                w.WriteString("actual", f.Actual.Hash);
                w.WriteString("file", RelativePath(span.Path, baseDir));
                w.WriteNumber("line", span.StartLinePosition.Line + 1);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("missing");
            foreach (var f in findings.Where(f => !f.IsChanged))
            {
                w.WriteStartObject();
                w.WriteString("symbol", f.Entry.Symbol);
                if (f.ClauseText is { } c) w.WriteString("clause", c); else w.WriteNull("clause");
                w.WriteString("reason", f.Reason);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("unlocked");
            foreach (var c in unlocked)
            {
                w.WriteStartObject();
                w.WriteString("symbol", c.Id);
                w.WriteString("display", c.Display);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });

        return new Result((int)outcome, json, null);
    }

    /// <summary>True if any pattern (with <c>*</c> as a wildcard, compared exactly otherwise) matches one of the names.</summary>
    internal static bool MatchesAny(IReadOnlyList<string> patterns, params string[] names) =>
        patterns.Any(p => names.Any(n => WildcardMatch(p, n)));

    private static bool WildcardMatch(string pattern, string text)
    {
        // Iterative glob match with '*' only.
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (p < pattern.Length && pattern[p] == text[t])
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }
        return p == pattern.Length;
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
