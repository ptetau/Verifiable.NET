using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Verifiable.Core;

namespace Verifiable.Analyzers.Smt;

// Out-of-process Z3 execution is an intentional architectural boundary (§5.1) to avoid native P/Invoke AssemblyLoadContext crashes.
#pragma warning disable RS1035

internal sealed record SmtQueryResult(
    SmtStatus Status,
    string QueryHash,
    IReadOnlyDictionary<string, string> Model,
    string? ErrorMessage);

internal sealed record SmtDetailedResult(
    SmtStatus Status,
    string QueryHash,
    IReadOnlyDictionary<string, string> Model,
    IReadOnlyList<string> UnsatCore,
    string? ErrorMessage);

internal static class Z3SolverRunner
{
    private const string DoneSentinel = "__VERIFIABLE_DONE__";

    /// <summary>
    /// The second try for a query that plain <c>(check-sat)</c> left undecided (issue #160). It gets half the query's
    /// timeout and at least 500 ms. A fixed 500 ms was too little on a busy machine: the tactic needs about 0.1 s on an idle
    /// one, and a loaded CI runner starved it past 500 ms.
    /// </summary>
    private static string RetryCheckSat(int timeoutMs) =>
        $"(check-sat-using (try-for (then simplify solve-eqs smt) {RetryTimeoutMs(timeoutMs).ToString(System.Globalization.CultureInfo.InvariantCulture)}))";

    private static int RetryTimeoutMs(int timeoutMs) => Math.Max(500, timeoutMs / 2);

    /// <summary>Whether a script converts between Ints and bit-vectors, which the int-blasting retry is for.</summary>
    internal static bool MixesIntsAndBitVectors(string scriptBody) =>
        scriptBody.Contains("bv2int", StringComparison.Ordinal) || scriptBody.Contains("int2bv", StringComparison.Ordinal);
    private const string ModelSentinel = "__VERIFIABLE_MODEL_DONE__";
    private const string CoreSentinel = "__VERIFIABLE_CORE_DONE__";
    private const int DefaultTimeoutMs = 2500;

    // Regular-expression constraints are much slower for Z3 than the rest (a Unicode `\d` is a union of 37 ranges), and a
    // proof that takes about 2 s on a developer machine can run past 2.5 s on a shared CI runner. A longer limit
    // only turns a spurious "unknown" into the real answer; it cannot make a refuted obligation look proved.
    private const int RegexTimeoutMs = 10000;

    private static readonly ConcurrentDictionary<string, SmtQueryResult> MemoryCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SmtDetailedResult> DetailedMemoryCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, WorkerPool> PoolsByIdentity = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> UnixChmodChecked = new(StringComparer.Ordinal);

    /// <summary>
    /// Test seam: when set on the current async flow, discovery behaves as if no Z3 is installed.
    /// </summary>
    internal static readonly AsyncLocal<bool> SimulateMissingSolver = new();

    public static string? DiscoverZ3Path(string? msbuildZ3Path = null, string? sourceFilePath = null)
    {
        if (SimulateMissingSolver.Value)
        {
            return null;
        }

        var envPath = Environment.GetEnvironmentVariable("VERIFIABLE_Z3_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        if (!string.IsNullOrWhiteSpace(msbuildZ3Path) && File.Exists(msbuildZ3Path))
        {
            return Path.GetFullPath(msbuildZ3Path);
        }

        var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "z3.exe" : "z3";

        if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            var dir = Path.GetDirectoryName(sourceFilePath);
            for (var depth = 0; depth < 7 && !string.IsNullOrEmpty(dir); depth++)
            {
                var candidate = Path.Combine(dir!, ".tools", "z3", exeName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }

                dir = Path.GetDirectoryName(dir);
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            var homeCandidate = Path.Combine(userProfile, ".verifiable", "z3", exeName);
            if (File.Exists(homeCandidate))
            {
                return Path.GetFullPath(homeCandidate);
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var entry in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(entry)) continue;
                try
                {
                    var candidate = Path.Combine(entry.Trim(), exeName);
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        return null;
    }

    /// <summary>
    /// SHA-256 of the UTF-16 code units of <paramref name="text"/>, as lowercase hex. The code units are hashed
    /// directly: <c>Encoding.UTF8</c> would turn every unpaired surrogate into U+FFFD, so two different keys
    /// could hash alike.
    /// </summary>
    public static string ComputeSha256(string text)
    {
        var units = new byte[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            units[2 * i] = (byte)text[i];
            units[2 * i + 1] = (byte)(text[i] >> 8);
        }

        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(units);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("x2"));
        }
        return sb.ToString();
    }

    private const string EvalSentinel = "__VERIFIABLE_EVAL_DONE__";

    /// <summary>How long past Z3's own <c>:timeout</c> a worker may stay silent before it is declared stalled.</summary>
    private const int DefaultHardWaitExtraMs = 10000;

    /// <summary>Text that starts the error of a stalled worker; <see cref="WorkerPool"/> retries on it.</summary>
    private const string StallMessagePrefix = "Z3 exceeded wall-clock timeout";

    /// <summary>
    /// Test seam: on the current thread, a shorter silence limit for a worker. Queries run on the calling thread, so
    /// this does not affect tests running in parallel.
    /// </summary>
#pragma warning disable CS0649 // only the tests assign it
    [ThreadStatic] internal static int? HardWaitExtraMsOverride;
#pragma warning restore CS0649

    /// <summary>Test seam: runs one query on the solver at <paramref name="z3Path"/>, with no discovery and no caches.</summary>
    internal static SmtQueryResult RunUncached(
        string z3Path,
        string smtScriptBody,
        int timeoutMs,
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null)
    {
        var pool = PoolFor(z3Path);
        return pool.RunQuery(smtScriptBody, ComputeSha256(smtScriptBody), timeoutMs, satEvalExprs);
    }

    /// <summary>
    /// The worker pool for the Z3 at <paramref name="z3Path"/>. Pools are keyed by the full <see cref="Z3Identity"/>,
    /// not by the path, so a replaced binary (or libz3) gets fresh workers, and a worker started from the old binary
    /// is never asked a question whose answer will be cached under the new identity.
    /// </summary>
    private static WorkerPool PoolFor(string z3Path) =>
        PoolsByIdentity.GetOrAdd(Z3Identity(z3Path), _ => new WorkerPool(z3Path));

    /// <summary>Test seam: the pool object used for <paramref name="z3Path"/> right now (same object only for the same identity).</summary>
    internal static object PoolObjectFor(string z3Path) => PoolFor(z3Path);

    private static long _queries;
    private static long _memoryHits;
    private static long _diskHits;
    private static long _solverRuns;

    /// <summary>How many proof queries were asked, and how many were answered from each cache or by Z3.</summary>
    internal readonly record struct SolverStats(long Queries, long MemoryCacheHits, long DiskCacheHits, long SolverRuns);

    internal static SolverStats GetStats() => new(
        Interlocked.Read(ref _queries), Interlocked.Read(ref _memoryHits),
        Interlocked.Read(ref _diskHits), Interlocked.Read(ref _solverRuns));

    internal static void ResetStats()
    {
        Interlocked.Exchange(ref _queries, 0);
        Interlocked.Exchange(ref _memoryHits, 0);
        Interlocked.Exchange(ref _diskHits, 0);
        Interlocked.Exchange(ref _solverRuns, 0);
    }

    public static SmtQueryResult Execute(
        string smtScriptBody,
        string? msbuildZ3Path = null,
        string? sourceFilePath = null,
        int timeoutMs = DefaultTimeoutMs,
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null)
    {
        var z3Path = DiscoverZ3Path(msbuildZ3Path, sourceFilePath);
        if (z3Path is null)
        {
            return new SmtQueryResult(SmtStatus.SolverUnavailable, string.Empty, new Dictionary<string, string>(), "Z3 binary not found.");
        }

        if (timeoutMs == DefaultTimeoutMs && smtScriptBody.Contains("str.in_re", StringComparison.Ordinal))
        {
            timeoutMs = RegexTimeoutMs;
        }

        Interlocked.Increment(ref _queries);
        var hashInput = BuildHashInput(Z3Identity(z3Path), string.Empty, timeoutMs, smtScriptBody, satEvalExprs);
        var hash = ComputeSha256(hashInput);
        if (MemoryCache.TryGetValue(hash, out var cached))
        {
            Interlocked.Increment(ref _memoryHits);
            return cached;
        }

        if (TryLoadDiskCache(hash, out var diskCached))
        {
            Interlocked.Increment(ref _diskHits);
            MemoryCache.TryAdd(hash, diskCached!);
            return diskCached!;
        }

        Interlocked.Increment(ref _solverRuns);
        var pool = PoolFor(z3Path);
        var result = pool.RunQuery(smtScriptBody, hash, timeoutMs, satEvalExprs);

        if (ProofKernel.IsCacheable(result.Status))
        {
            MemoryCache.TryAdd(hash, result);
            TrySaveDiskCache(hash, result);
        }

        return result;
    }

    public static SmtDetailedResult ExecuteWithUnsatCore(
        string smtScriptBody,
        string? msbuildZ3Path = null,
        string? sourceFilePath = null,
        int timeoutMs = 5000,
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null)
    {
        var z3Path = DiscoverZ3Path(msbuildZ3Path, sourceFilePath);
        if (z3Path is null)
        {
            return new SmtDetailedResult(
                SmtStatus.SolverUnavailable,
                string.Empty,
                new Dictionary<string, string>(),
                Array.Empty<string>(),
                "Z3 binary not found.");
        }

        var hashInput = BuildHashInput(Z3Identity(z3Path), "CORE", timeoutMs, smtScriptBody, satEvalExprs);
        var hash = ComputeSha256(hashInput);
        if (DetailedMemoryCache.TryGetValue(hash, out var cached))
        {
            return cached;
        }

        var pool = PoolFor(z3Path);
        var result = pool.RunDetailedQuery(smtScriptBody, hash, timeoutMs, produceUnsatCore: true, satEvalExprs);

        if (ProofKernel.IsCacheable(result.Status))
        {
            DetailedMemoryCache.TryAdd(hash, result);
        }

        return result;
    }

    /// <summary>
    /// The text a solver answer is cached under. The layout (one length-prefixed field per part) is fixed by
    /// <see cref="SolverPlumbingKernel.CacheKeyMaterial"/>, which is proved to give different queries different keys.
    /// </summary>
    internal static string BuildHashInput(
        string solverIdentity,
        string mode,
        int timeoutMs,
        string smtScriptBody,
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs)
    {
        var evals = new StringBuilder();
        if (satEvalExprs is not null)
        {
            foreach (var (k, e) in satEvalExprs)
            {
                evals.Append(SolverPlumbingKernel.CacheKeyEvalEntry(k, e));
            }
        }

        return SolverPlumbingKernel.CacheKeyMaterial(
            solverIdentity,
            mode,
            timeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            smtScriptBody,
            evals.ToString());
    }

    private static readonly Lazy<SignedAnswerCache?> DiskCache =
        new(() => SignedAnswerCache.Open(SignedAnswerCache.DefaultDirectory()));

    private static bool TryLoadDiskCache(string hash, out SmtQueryResult? result)
    {
        result = null;
        return DiskCache.Value?.TryLoad(hash, out result) == true;
    }

    private static void TrySaveDiskCache(string hash, SmtQueryResult result) =>
        DiskCache.Value?.Save(hash, result);

    private static readonly System.Reflection.MethodInfo? ResolveLinkTargetMethod =
        typeof(File).GetMethod("ResolveLinkTarget", new[] { typeof(string), typeof(bool) });

    /// <summary>
    /// Identifies the Z3 binary by its resolved path, size and timestamp, so replacing Z3 (directly or behind a
    /// symlink) invalidates cached answers. A <c>libz3</c> that the executable may load dynamically (one beside it, or
    /// in a <c>LD_LIBRARY_PATH</c>/<c>DYLD_LIBRARY_PATH</c> folder) is part of the identity too, with its path, size,
    /// timestamp and SHA-256, because the answers come from that library's code. Computed on every query: a long-lived
    /// compiler server may outlive a Z3 upgrade (the library hashes are remembered per size and timestamp).
    /// </summary>
    internal static string Z3Identity(string z3Path)
    {
        try
        {
            var target = ResolveLink(z3Path);
            var info = new FileInfo(target);
            return $"{z3Path}|{target}|{info.Length}|{info.LastWriteTimeUtc.Ticks}{DynamicLibraryIdentity(z3Path, target)}";
        }
        catch
        {
            // Cannot tell which binary this is: never share an identity (or a cached answer) with another process or run.
            return $"{z3Path}|unreadable|{UnreadableIdentityNonce}";
        }
    }

    private static readonly string UnreadableIdentityNonce = Guid.NewGuid().ToString("N");

    private static string ResolveLink(string path) =>
        ResolveLinkTargetMethod?.Invoke(null, new object[] { path, true }) is FileSystemInfo resolved ? resolved.FullName : path;

    private static readonly ConcurrentDictionary<string, string> LibraryHashes = new(StringComparer.Ordinal);

    private static string DynamicLibraryIdentity(string z3Path, string target)
    {
        var folders = new List<string>();
        void Add(string? f)
        {
            if (!string.IsNullOrWhiteSpace(f) && !folders.Contains(f!)) folders.Add(f!);
        }

        Add(Path.GetDirectoryName(Path.GetFullPath(z3Path)));
        Add(Path.GetDirectoryName(target));
        foreach (var variable in new[] { "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH" })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(value)) continue;
            foreach (var f in value!.Split(Path.PathSeparator)) Add(f.Trim());
        }

        var sb = new StringBuilder();
        foreach (var folder in folders)
        {
            string[] files;
            try { files = Directory.GetFiles(folder, "libz3*"); }
            catch { continue; }

            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (!(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".dylib", StringComparison.Ordinal)
                    || name.Contains(".so", StringComparison.Ordinal)))
                {
                    continue; // libz3.a and the like are not loaded at run time
                }

                var lib = ResolveLink(file);
                var li = new FileInfo(lib);
                var stamp = $"{lib}|{li.Length}|{li.LastWriteTimeUtc.Ticks}";
                var hash = LibraryHashes.GetOrAdd(stamp, _ => HashFile(lib));
                sb.Append("|lib:").Append(file).Append('|').Append(stamp).Append('|').Append(hash);
            }
        }

        return sb.ToString();
    }

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        var bytes = sha.ComputeHash(stream);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    internal static Dictionary<string, string> ParseModel(string modelOutput)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(modelOutput))
        {
            return result;
        }

        var pos = 0;
        var len = modelOutput.Length;
        while (pos < len)
        {
            var idx = modelOutput.IndexOf("(define-fun ", pos, StringComparison.Ordinal);
            if (idx < 0) break;

            var form = ReadBalancedForm(modelOutput, idx, out var nextPos);
            pos = nextPos > idx ? nextPos : idx + 12;
            if (form is null) continue;

            if (TryParseDefineFun(form, out var name, out var valueText))
            {
                result[name] = valueText;
            }
        }

        return result;
    }

    /// <summary>
    /// Index just past the string literal that starts at <paramref name="start"/> (a <c>"</c>). In SMT-LIB 2.6
    /// output the only escape inside a literal is <c>""</c>; a backslash is an ordinary character, so a value
    /// such as <c>"C:\"</c> ends at its last quote.
    /// </summary>
    private static int SkipStringLiteral(string text, int start, int limit)
    {
        var i = start + 1;
        while (i < limit)
        {
            if (text[i] == '"')
            {
                if (i + 1 < limit && text[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return limit;
    }

    private static string? ReadBalancedForm(string text, int start, out int endPos)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                i = SkipStringLiteral(text, i, text.Length) - 1;
            }
            else if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    endPos = i + 1;
                    return text.Substring(start, endPos - start);
                }
            }
        }

        endPos = text.Length;
        return null;
    }

    private static bool TryParseDefineFun(string form, out string name, out string value)
    {
        name = string.Empty;
        value = string.Empty;
        var tokens = TokenizeTopLevelChildren(form);
        // Expected: (define-fun <name> (<params>) <sort> <body...>)
        if (tokens.Count < 5 || tokens[0] != "define-fun")
        {
            return false;
        }

        // Only collect 0-arity bindings (constants)
        if (tokens[2] != "()")
        {
            return false;
        }

        name = tokens[1];
        value = FormatSmtValue(tokens[4]);
        return true;
    }

    private static List<string> TokenizeTopLevelChildren(string sexp)
    {
        var items = new List<string>();
        var i = 1; // skip outer '('
        var limit = sexp.Length - 1;
        while (i < limit)
        {
            while (i < limit && char.IsWhiteSpace(sexp[i])) i++;
            if (i >= limit) break;

            if (sexp[i] == '(')
            {
                var form = ReadBalancedForm(sexp, i, out var next);
                if (form is not null)
                {
                    items.Add(form);
                    i = next;
                }
                else
                {
                    break;
                }
            }
            else if (sexp[i] == '"')
            {
                var start = i;
                i = SkipStringLiteral(sexp, i, limit);
                items.Add(sexp.Substring(start, i - start));
            }
            else
            {
                var start = i;
                while (i < limit && !char.IsWhiteSpace(sexp[i]) && sexp[i] != '(' && sexp[i] != ')') i++;
                items.Add(sexp.Substring(start, i - start));
            }
        }

        return items;
    }

    internal static string FormatSmtValue(string raw)
    {
        raw = raw.Trim();
        if (!raw.StartsWith("(", StringComparison.Ordinal))
        {
            if (raw.StartsWith("#x", StringComparison.OrdinalIgnoreCase) &&
                ulong.TryParse(raw.Substring(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hexVal))
            {
                return raw.Length == 10 ? ((int)(uint)hexVal).ToString(System.Globalization.CultureInfo.InvariantCulture) : hexVal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            // The null case of a reference type's datatype.
            return raw.StartsWith("null-Dt_", StringComparison.Ordinal) ? "null" : raw;
        }

        if (SmtFloat.TryFormatModelValue(raw) is { } floatValue)
        {
            return floatValue;
        }

        var parts = TokenizeTopLevelChildren(raw);
        if (parts.Count == 2 && parts[0] == "-")
        {
            var inner = FormatSmtValue(parts[1]);
            return inner.StartsWith("-", StringComparison.Ordinal) ? inner.Substring(1) : "-" + inner;
        }

        if (parts.Count == 3 && parts[0] == "/")
        {
            var numStr = FormatSmtValue(parts[1]);
            var denStr = FormatSmtValue(parts[2]);
            if (decimal.TryParse(numStr, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
                decimal.TryParse(denStr, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var den) &&
                den != 0m)
            {
                var dec = num / den;
                return dec.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m";
            }
            return $"{numStr}/{denStr}";
        }

        if (parts.Count == 3 && parts[0] == "_" && parts[1].StartsWith("bv", StringComparison.Ordinal))
        {
            if (long.TryParse(parts[1].Substring(2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var bv))
            {
                if (parts[2] == "32")
                {
                    return unchecked((int)(uint)bv).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                return bv.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        if (parts.Count == 1 && parts[0] == "str-null")
        {
            return "null";
        }

        if (parts.Count == 2 && parts[0] == "str-val")
        {
            return parts[1];
        }

        if (parts.Count >= 2 && parts[0].StartsWith("mk-Dt_", StringComparison.Ordinal))
        {
            var typeName = parts[0].Substring("mk-Dt_".Length);
            var formattedArgs = new List<string>(parts.Count - 1);
            for (var k = 1; k < parts.Count; k++)
            {
                formattedArgs.Add(FormatSmtValue(parts[k]));
            }
            return $"{typeName}({string.Join(", ", formattedArgs)})";
        }

        return raw;
    }

    private sealed class WorkerPool
    {
        private readonly string _z3Path;
        private readonly SemaphoreSlim _semaphore;
        private readonly ConcurrentBag<Z3Worker> _workers = new();

        public WorkerPool(string z3Path)
        {
            _z3Path = z3Path;
            var maxWorkers = Math.Max(1, Math.Min(Environment.ProcessorCount, 4));
            _semaphore = new SemaphoreSlim(maxWorkers, maxWorkers);
        }

        public SmtQueryResult RunQuery(
            string scriptBody,
            string hash,
            int timeoutMs,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null)
        {
            var detailed = RunDetailedQuery(scriptBody, hash, timeoutMs, produceUnsatCore: false, satEvalExprs);
            return new SmtQueryResult(detailed.Status, detailed.QueryHash, detailed.Model, detailed.ErrorMessage);
        }

        /// <summary>
        /// Runs a query. A worker that stops answering for far longer than Z3's own time limit has stalled (the
        /// process, not the problem): the query is tried once more on a fresh worker. Asking again cannot change a
        /// definite answer, so this only turns a stall into the real result.
        /// </summary>
        public SmtDetailedResult RunDetailedQuery(
            string scriptBody,
            string hash,
            int timeoutMs,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null)
        {
            var result = RunDetailedQueryOnce(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs);
            if (IsStall(result))
            {
                result = RunDetailedQueryOnce(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs);
            }

            return result;
        }

        private static bool IsStall(SmtDetailedResult result) =>
            result.Status == SmtStatus.Unknown &&
            result.ErrorMessage is { } message &&
            message.StartsWith(StallMessagePrefix, StringComparison.Ordinal);

        private SmtDetailedResult RunDetailedQueryOnce(
            string scriptBody,
            string hash,
            int timeoutMs,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs)
        {
            _semaphore.Wait();
            Z3Worker? worker = null;
            var recycle = false;
            try
            {
                if (!_workers.TryTake(out worker) || !worker.IsAlive)
                {
                    worker?.Dispose();
                    worker = Z3Worker.Start(_z3Path);
                }

                return worker.ExecuteDetailed(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs, out recycle);
            }
            catch (Exception ex)
            {
                recycle = true;
                return new SmtDetailedResult(SmtStatus.Error, hash, new Dictionary<string, string>(), Array.Empty<string>(), ex.Message);
            }
            finally
            {
                if (worker is not null)
                {
                    if (recycle || !worker.IsAlive)
                    {
                        worker.Dispose();
                    }
                    else
                    {
                        _workers.Add(worker);
                    }
                }
                _semaphore.Release();
            }
        }
    }

    private sealed class Z3Worker : IDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _stdin;
        private readonly StreamReader _stdout;

        private Z3Worker(Process process)
        {
            _process = process;
            _stdin = process.StandardInput;
            _stdout = process.StandardOutput;
        }

        public bool IsAlive => !_process.HasExited;

        public static Z3Worker Start(string z3Path)
        {
            EnsureUnixExecutable(z3Path);
            var psi = new ProcessStartInfo
            {
                FileName = z3Path,
                Arguments = "-in",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start Z3 at '{z3Path}'.");
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginErrorReadLine();
            return new Z3Worker(process);
        }

        private static void EnsureUnixExecutable(string z3Path)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || !UnixChmodChecked.TryAdd(z3Path, 0))
            {
                return;
            }

            try
            {
                using var chmod = Process.Start(new ProcessStartInfo
                {
                    FileName = "/bin/chmod",
                    Arguments = $"+x \"{z3Path.Replace("\"", "\\\"")}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                });
                chmod?.WaitForExit(2000);
            }
            catch
            {
                // Best-effort permission fix; Process.Start(z3Path) will surface any remaining execution error.
            }
        }

        public SmtDetailedResult ExecuteDetailed(
            string scriptBody,
            string hash,
            int timeoutMs,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs,
            out bool shouldRecycle)
        {
            shouldRecycle = false;

            // Each sentinel carries a fresh nonce. A model value can never equal it, because nothing Z3 was
            // told mentions it, so a counterexample that prints a sentinel's base text cannot end a read early.
            var nonce = Guid.NewGuid().ToString("N");
            var doneSentinel = DoneSentinel + nonce;
            var coreSentinel = CoreSentinel + nonce;
            var modelSentinel = ModelSentinel + nonce;
            var evalSentinel = EvalSentinel + nonce;

            void WriteScript(int scriptTimeoutMs = 0, int bvSolver = 0)
            {
                _stdin.WriteLine("(reset)");
                // The solver for bit-vectors outlives (reset), so every script names the one it uses.
                _stdin.WriteLine($"(set-option :smt.bv.solver {bvSolver.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                _stdin.WriteLine($"(set-option :timeout {(scriptTimeoutMs > 0 ? scriptTimeoutMs : timeoutMs).ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                _stdin.WriteLine("(set-option :model true)");
                if (produceUnsatCore)
                {
                    _stdin.WriteLine("(set-option :produce-unsat-cores true)");
                }
                _stdin.WriteLine(scriptBody);
            }

            var hardWaitMs = timeoutMs + (HardWaitExtraMsOverride ?? DefaultHardWaitExtraMs);

            WriteScript();
            _stdin.WriteLine("(check-sat)");
            _stdin.WriteLine($"(echo \"{doneSentinel}\")");
            _stdin.Flush();

            var checkOutput = ReadUntilSentinel(doneSentinel, hardWaitMs, out var timedOut);
            if (timedOut)
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            var status = ParseStatus(checkOutput, out var errorLine);

            // Z3's default strategy sometimes gives up (timeout or incomplete) on a query that a preprocessing tactic
            // decides in milliseconds (issue #160). Only an undecided query pays for a second try, on a fresh solver
            // (after a gave-up check the same solver is slow), so a decided query is unchanged. A definite answer from
            // the tactic is as sound as any other; unknown stays unknown. Not with unsat cores: the tactic can name a
            // different core, and the core is shown to users.
            //
            // A query that ties Ints to bit-vectors (bv2int, int2bv: a collection size under [CheckedArithmetic], #184) is
            // one Z3's default bit-vector solver gives up on even when it is easy (i < n as vectors, n the vector of an Int
            // count, so (bv2int i) < count). Its int-blasting solver (smt.bv.solver 2) decides those at once, so such a
            // query gets that try before the tactic. As with the tactic, a definite answer is as sound as any other.
            if (status == SmtStatus.Unknown && !produceUnsatCore && MixesIntsAndBitVectors(scriptBody))
            {
                WriteScript(RetryTimeoutMs(timeoutMs), bvSolver: 2);
                _stdin.WriteLine("(check-sat)");
                _stdin.WriteLine($"(echo \"{doneSentinel}\")");
                _stdin.Flush();

                var bvOutput = ReadUntilSentinel(doneSentinel, hardWaitMs, out var bvTimedOut);
                if (bvTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                var bvStatus = ParseStatus(bvOutput, out var bvError);
                if (bvStatus == SmtStatus.Sat || bvStatus == SmtStatus.Unsat)
                {
                    status = bvStatus;
                    errorLine = bvError;
                }
            }

            if (status == SmtStatus.Unknown && !produceUnsatCore)
            {
                WriteScript();
                _stdin.WriteLine(RetryCheckSat(timeoutMs));
                _stdin.WriteLine($"(echo \"{doneSentinel}\")");
                _stdin.Flush();

                var retryOutput = ReadUntilSentinel(doneSentinel, hardWaitMs, out var retryTimedOut);
                if (retryTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                var retryStatus = ParseStatus(retryOutput, out var retryError);
                if (retryStatus == SmtStatus.Sat || retryStatus == SmtStatus.Unsat)
                {
                    status = retryStatus;
                    errorLine = retryError;
                }
            }

            if (status == SmtStatus.Error)
            {
                shouldRecycle = true;
                return new SmtDetailedResult(SmtStatus.Error, hash, new Dictionary<string, string>(), Array.Empty<string>(), errorLine ?? "Z3 returned an error.");
            }

            if (status == SmtStatus.Unsat)
            {
                if (!produceUnsatCore)
                {
                    return new SmtDetailedResult(SmtStatus.Unsat, hash, new Dictionary<string, string>(), Array.Empty<string>(), null);
                }

                _stdin.WriteLine("(get-unsat-core)");
                _stdin.WriteLine($"(echo \"{coreSentinel}\")");
                _stdin.Flush();

                var coreOutput = ReadUntilSentinel(coreSentinel, hardWaitMs, out var coreTimedOut);
                if (coreTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                var core = ParseUnsatCore(coreOutput);
                return new SmtDetailedResult(SmtStatus.Unsat, hash, new Dictionary<string, string>(), core, null);
            }

            if (status != SmtStatus.Sat)
            {
                return new SmtDetailedResult(status, hash, new Dictionary<string, string>(), Array.Empty<string>(), status == SmtStatus.Unknown ? "Z3 returned unknown." : null);
            }

            _stdin.WriteLine("(get-model)");
            _stdin.WriteLine($"(echo \"{modelSentinel}\")");
            _stdin.Flush();

            var modelOutput = ReadUntilSentinel(modelSentinel, hardWaitMs, out var modelTimedOut);
            if (modelTimedOut)
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            var model = ParseModel(modelOutput);

            if (satEvalExprs is { Count: > 0 })
            {
                var exprList = new StringBuilder();
                exprList.Append("(get-value (");
                for (var i = 0; i < satEvalExprs.Count; i++)
                {
                    if (i > 0) exprList.Append(' ');
                    exprList.Append(satEvalExprs[i].SmtExpr);
                }
                exprList.Append("))");

                _stdin.WriteLine(exprList.ToString());
                _stdin.WriteLine($"(echo \"{evalSentinel}\")");
                _stdin.Flush();

                var evalOutput = ReadUntilSentinel(evalSentinel, hardWaitMs, out var evalTimedOut);
                if (evalTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                MergeEvaluatedValues(evalOutput, satEvalExprs, model);
            }

            return new SmtDetailedResult(SmtStatus.Sat, hash, model, Array.Empty<string>(), null);
        }

        /// <summary>
        /// A worker that went silent part-way through an answer. The model, eval values or unsat core it owed are
        /// missing, so the answer is incomplete: it is reported as a stall (retried on a fresh worker, never
        /// cached) rather than as a sat or unsat answer that lacks its details.
        /// </summary>
        private static SmtDetailedResult Stalled(string hash, int hardWaitMs) =>
            new(SmtStatus.Unknown, hash, new Dictionary<string, string>(), Array.Empty<string>(), $"{StallMessagePrefix} ({hardWaitMs}ms).");

        private static void MergeEvaluatedValues(
            string evalOutput,
            IReadOnlyList<(string Key, string SmtExpr)> satEvalExprs,
            Dictionary<string, string> model)
        {
            if (string.IsNullOrWhiteSpace(evalOutput)) return;
            var openIdx = evalOutput.IndexOf('(');
            if (openIdx < 0) return;

            var form = ReadBalancedForm(evalOutput, openIdx, out _);
            if (form is null || form.StartsWith("(error", StringComparison.Ordinal)) return;

            var pairs = TokenizeTopLevelChildren(form);
            var count = Math.Min(pairs.Count, satEvalExprs.Count);
            for (var i = 0; i < count; i++)
            {
                var pairForm = pairs[i];
                if (!pairForm.StartsWith("(", StringComparison.Ordinal)) continue;
                var items = TokenizeTopLevelChildren(pairForm);
                if (items.Count >= 2)
                {
                    model[satEvalExprs[i].Key] = FormatSmtValue(items[1]);
                }
            }
        }

        private static IReadOnlyList<string> ParseUnsatCore(string coreOutput)
        {
            if (string.IsNullOrWhiteSpace(coreOutput))
            {
                return Array.Empty<string>();
            }

            var openIdx = coreOutput.IndexOf('(');
            if (openIdx < 0)
            {
                return Array.Empty<string>();
            }

            var form = ReadBalancedForm(coreOutput, openIdx, out _);
            if (form is null || form.StartsWith("(error", StringComparison.Ordinal))
            {
                return Array.Empty<string>();
            }

            var tokens = TokenizeTopLevelChildren(form);
            var list = new List<string>(tokens.Count);
            foreach (var tok in tokens)
            {
                if (!string.IsNullOrWhiteSpace(tok))
                {
                    list.Add(tok.Trim());
                }
            }
            return list;
        }

        private string ReadUntilSentinel(string sentinel, int timeoutMs, out bool timedOut)
        {
            var sb = new StringBuilder();
            var readTask = Task.Run(() =>
            {
                while (true)
                {
                    var line = _stdout.ReadLine();
                    if (line is null)
                    {
                        break;
                    }

                    var trimmed = line.Trim().Trim('"');
                    if (trimmed == sentinel)
                    {
                        break;
                    }

                    sb.AppendLine(line);
                }
            });

            if (!readTask.Wait(timeoutMs))
            {
                timedOut = true;
                try
                {
                    if (!_process.HasExited)
                    {
                        _process.Kill();
                    }
                }
                catch
                {
                    // Ignore kill races
                }
                return sb.ToString();
            }

            timedOut = false;
            return sb.ToString();
        }

        private static SmtStatus ParseStatus(string output, out string? error)
        {
            // Utility: split Z3's output into trimmed lines. Core: decide which line is the answer.
            var lines = ImmutableArrayOfTrimmedLines(output);
            var status = ProofKernel.ReadCheckSatAnswer(lines);

            error = null;
            if (status == SmtStatus.Error)
            {
                foreach (var line in lines)
                {
                    if (ProofKernel.ClassifyStatusLine(line) == SolverLine.Error)
                    {
                        error = line;
                        break;
                    }
                }

                error ??= $"Unexpected Z3 output: {output.Trim()}";
            }

            return status;
        }

        private static System.Collections.Immutable.ImmutableArray<string> ImmutableArrayOfTrimmedLines(string output)
        {
            var builder = System.Collections.Immutable.ImmutableArray.CreateBuilder<string>();
            using var reader = new StringReader(output);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                builder.Add(line.Trim());
            }

            return builder.ToImmutable();
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch
            {
                // Ignore
            }
            _process.Dispose();
        }
    }
}
