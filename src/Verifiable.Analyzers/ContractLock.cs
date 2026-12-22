using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>One entry of <c>verifiable.lock.json</c>: a member and the hash of its contract.</summary>
internal sealed class LockEntry
{
    public LockEntry(string symbol, string hash, string? clause, int start, int length)
    {
        Symbol = symbol;
        Hash = hash;
        Clause = clause;
        Start = start;
        Length = length;
    }

    /// <summary>The documentation comment ID, for example <c>M:Ns.T.Book(Ns.Schedule,Ns.Booking)</c>.</summary>
    public string Symbol { get; }

    /// <summary><c>sha256:</c> and 64 lowercase hex digits.</summary>
    public string Hash { get; }

    /// <summary>The spec clause the pipeline recorded, for the message only.</summary>
    public string? Clause { get; }

    /// <summary>Offset of the entry in the file text.</summary>
    public int Start { get; }

    /// <summary>Length of the entry in the file text.</summary>
    public int Length { get; }
}

/// <summary>
/// The contract lock, <c>verifiable.lock.json</c>:
/// <c>{ "version": 3, "locked": [ { "symbol": "M:Ns.T.Book(...)", "hash": "sha256:...", "clause": "C3" } ] }</c>.
/// Written by the spec pipeline (through <c>verifiable-query lock</c>) and checked by <c>ContractLockAnalyzer</c>.
/// </summary>
/// <remarks>
/// Version 1 hashed only the contract's own tokens. Version 2 hashes also covered the helpers, constants and checking
/// attributes the contract depends on (<see cref="ContractDependencies"/>). Version 3 hashes also cover the rules of the
/// types the contract uses, <c>[GeneratedCode]</c>, <c>Spec</c> calls and constraint attributes however they are written,
/// indexers and both parts of a partial member (#147). An older hash means something else, so an older file is rejected
/// (VER407) with a message to rewrite it, instead of reporting every entry as changed.
/// </remarks>
internal sealed class ContractLockFile
{
    /// <summary>The file name that marks an <c>AdditionalFiles</c> item as the lock (matched case-insensitively).</summary>
    public const string FileName = "verifiable.lock.json";

    /// <summary>The only format version accepted.</summary>
    public const int Version = 3;

    /// <summary>The message for a lock written in an older format, whose hashes cover less than format 3 hashes do.</summary>
    public static string OldFormatMessage(int version) =>
        $"This contract lock is format {version}, whose hashes cover less than format {Version} hashes: " +
        (version == 1 ? "only each contract's own tokens. " : "not the rules of the types the contract uses, nor [GeneratedCode], indexers or Spec calls written without `Spec.`. ") +
        $"Format {Version} covers the contract, the helpers it expands, the constants it reads, the attributes that change whether and how the member is checked, " +
        "and the rules ([TypeAlias], [Refined], [Invariant]) of the types it uses, so the old hashes cannot be compared. " +
        "Review the locked contracts, then rewrite the whole lock with `verifiable-query lock <project>` (without --symbols).";

    private ContractLockFile(List<LockEntry> entries, List<ManifestError> errors, bool isOldFormat = false)
    {
        Entries = entries;
        Errors = errors;
        IsOldFormat = isOldFormat;
    }

    /// <summary>True if the file is a lock of an older format (then <see cref="Errors"/> holds <see cref="OldFormatMessage"/>).</summary>
    public bool IsOldFormat { get; }

    /// <summary>The valid entries, in file order.</summary>
    public IReadOnlyList<LockEntry> Entries { get; }

    /// <summary>Everything wrong with the file. When this is not empty the lock must not be used.</summary>
    public IReadOnlyList<ManifestError> Errors { get; }

    /// <summary>True if <paramref name="path"/> names a lock file.</summary>
    public static bool IsLockPath(string? path) =>
        path is not null &&
        string.Equals(System.IO.Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for <c>sha256:</c> followed by 64 lowercase hex digits.</summary>
    public static bool IsValidHash(string? hash)
    {
        const string prefix = "sha256:";
        if (hash is null || hash.Length != prefix.Length + 64 || !hash.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }
        for (var i = prefix.Length; i < hash.Length; i++)
        {
            var c = hash[i];
            if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Reads the lock from its text.</summary>
    public static ContractLockFile Parse(string text)
    {
        var entries = new List<LockEntry>();
        var errors = new List<ManifestError>();
        var root = new ClauseManifest.JsonReader(text, "The contract lock").ReadDocument(out var parseError);
        if (parseError is { } pe)
        {
            errors.Add(pe);
            return new ContractLockFile(entries, errors);
        }

        if (root is not { Kind: ClauseManifest.JKind.Object } ||
            root.Find("locked") is not { Kind: ClauseManifest.JKind.Array } list)
        {
            errors.Add(new ManifestError("The contract lock must be a JSON object with a \"locked\" array.", 0, Math.Min(text.Length, 1)));
            return new ContractLockFile(entries, errors);
        }

        var version = root.Find("version");
        var versionText = version is { Kind: ClauseManifest.JKind.Other } ? text.Substring(version.Start, version.End - version.Start) : null;
        var versionStart = version?.Start ?? 0;
        var versionLength = Math.Max((version?.End ?? 1) - (version?.Start ?? 0), 1);
        if (versionText is "1" or "2")
        {
            errors.Add(new ManifestError(OldFormatMessage(versionText[0] - '0'), versionStart, versionLength));
            return new ContractLockFile(entries, errors, isOldFormat: true);
        }
        if (versionText != Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            errors.Add(new ManifestError($"The contract lock needs \"version\": {Version}.", versionStart, versionLength));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.Items)
        {
            var length = Math.Max(item.End - item.Start, 1);
            if (item.Kind != ClauseManifest.JKind.Object ||
                item.Find("symbol") is not { Kind: ClauseManifest.JKind.String } symbolNode ||
                string.IsNullOrWhiteSpace(symbolNode.Text))
            {
                errors.Add(new ManifestError("Every locked entry needs a non-empty \"symbol\" string, for example { \"symbol\": \"M:Ns.T.Book(Ns.Schedule)\", \"hash\": \"sha256:...\" }.", item.Start, length));
                continue;
            }

            var symbol = symbolNode.Text!;
            if (item.Find("hash") is not { Kind: ClauseManifest.JKind.String } hashNode || !IsValidHash(hashNode.Text))
            {
                errors.Add(new ManifestError($"The hash of \"{symbol}\" must be \"sha256:\" followed by 64 lowercase hex digits.", item.Start, length));
                continue;
            }

            if (!seen.Add(symbol))
            {
                errors.Add(new ManifestError($"Symbol \"{symbol}\" appears more than once in the contract lock.", symbolNode.Start, Math.Max(symbolNode.End - symbolNode.Start, 1)));
                continue;
            }

            var clause = item.Find("clause") is { Kind: ClauseManifest.JKind.String } c && c.Text!.Length > 0 ? c.Text : null;
            entries.Add(new LockEntry(symbol, hashNode.Text!, clause, item.Start, length));
        }

        return new ContractLockFile(entries, errors);
    }

    /// <summary>The lock file text for <paramref name="entries"/>: sorted by symbol, two-space indent, LF line ends, final newline.</summary>
    public static string Serialize(IEnumerable<(string Symbol, string Hash, string? Clause)> entries)
    {
        var sorted = entries.OrderBy(e => e.Symbol, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        sb.Append("{\n  \"version\": ").Append(Version).Append(",\n  \"locked\": [");
        for (var i = 0; i < sorted.Count; i++)
        {
            var e = sorted[i];
            sb.Append(i == 0 ? "\n" : ",\n");
            sb.Append("    { \"symbol\": ").Append(Quote(e.Symbol)).Append(", \"hash\": ").Append(Quote(e.Hash));
            if (e.Clause is not null)
            {
                sb.Append(", \"clause\": ").Append(Quote(e.Clause));
            }
            sb.Append(" }");
        }
        sb.Append(sorted.Count == 0 ? "]" : "\n  ]").Append("\n}\n");
        return sb.ToString();
    }

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}

/// <summary>A lock entry that no longer matches the source.</summary>
internal sealed class LockFinding
{
    public LockFinding(LockEntry entry, ISymbol? symbol, ContractFingerprint? actual, string? reason)
    {
        Entry = entry;
        Symbol = symbol;
        Actual = actual;
        Reason = reason;
    }

    /// <summary>The lock entry.</summary>
    public LockEntry Entry { get; }

    /// <summary>The member, or <see langword="null"/> when it is gone.</summary>
    public ISymbol? Symbol { get; }

    /// <summary>The contract found now; <see langword="null"/> for a missing member.</summary>
    public ContractFingerprint? Actual { get; }

    /// <summary>For a missing member, why it counts as missing.</summary>
    public string? Reason { get; }

    /// <summary>True if the member exists but its contract changed (VER405); false if it is gone (VER406).</summary>
    public bool IsChanged => Actual is not null;

    /// <summary>Readable member name: the display form for a source member, the documentation ID when it is gone.</summary>
    public string Display => Symbol is not null ? ClauseCatalog.DisplaySymbol(Symbol) : Entry.Symbol;

    /// <summary>The clause for the message: the one the lock recorded, else those the contract names now.</summary>
    public string? ClauseText => Entry.Clause ?? (Actual is { Clauses.Count: > 0 } a ? string.Join(", ", a.Clauses) : null);
}

/// <summary>Compares a lock with a compilation. The analyzer and <c>verifiable-query lock --check</c> both call it.</summary>
internal static class ContractLockChecker
{
    /// <summary>The entries whose member is gone or whose contract hash differs, in lock order.</summary>
    public static List<LockFinding> Check(Compilation compilation, ContractLockFile lockFile)
    {
        var result = new List<LockFinding>();
        var ids = new HashSet<string>(lockFile.Entries.Select(e => e.Symbol), StringComparer.Ordinal);
        foreach (var entry in lockFile.Entries)
        {
            var symbol = Resolve(compilation, entry.Symbol);
            // A changed parameter list changes the documentation ID, so the old ID finds nothing. If exactly one
            // other overload of the same name is not locked under its own ID, it is the same member with a new
            // signature: that is a changed contract (VER405), not a vanished member.
            symbol ??= SameNameOverload(compilation, entry.Symbol, ids);
            if (symbol is null)
            {
                result.Add(new LockFinding(entry, null, null, "no member with that documentation ID exists in this project"));
                continue;
            }

            var actual = ContractFingerprint.Compute(symbol, compilation);
            if (actual is null)
            {
                result.Add(new LockFinding(entry, null, null, "it is not a method, constructor, operator, property or type declared in source"));
                continue;
            }

            if (!string.Equals(actual.Hash, entry.Hash, StringComparison.Ordinal))
            {
                result.Add(new LockFinding(entry, symbol, actual, null));
            }
        }
        return result;
    }

    private static ISymbol? SameNameOverload(Compilation compilation, string id, HashSet<string> lockedIds)
    {
        if (id.Length < 3 || id[0] != 'M' || id[1] != ':')
        {
            return null;
        }

        var open = id.IndexOf('(');
        var head = open < 0 ? id.Substring(2) : id.Substring(2, open - 2);
        var dot = head.LastIndexOf('.');
        if (dot <= 0)
        {
            return null;
        }

        var name = head.Substring(dot + 1).Replace('#', '.');
        if (Resolve(compilation, "T:" + head.Substring(0, dot)) is not INamedTypeSymbol type)
        {
            return null;
        }

        var candidates = type.GetMembers(name)
            .OfType<IMethodSymbol>()
            .Where(m => ContractFingerprint.SymbolId(m) is { } mid && !lockedIds.Contains(mid) && m.Locations.Any(l => l.IsInSource && compilation.ContainsSyntaxTree(l.SourceTree)))
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>The member of this compilation's source with documentation ID <paramref name="id"/>, or <see langword="null"/>.</summary>
    public static ISymbol? Resolve(Compilation compilation, string id)
    {
        try
        {
            var symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId(id, compilation);
            return symbol is not null && symbol.Locations.Any(l => l.IsInSource && compilation.ContainsSyntaxTree(l.SourceTree)) ? symbol : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
