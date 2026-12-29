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
    string? ErrorMessage,
    long RlimitCount = 0,
    string? ReasonUnknown = null,
    bool CacheMiss = false);

internal sealed record SmtDetailedResult(
    SmtStatus Status,
    string QueryHash,
    IReadOnlyDictionary<string, string> Model,
    IReadOnlyList<string> UnsatCore,
    string? ErrorMessage,
    long RlimitCount = 0,
    string? ReasonUnknown = null,
    bool CacheMiss = false);

internal sealed record SolverCallContext(
    string Symbol,
    string Obligation,
    string Contract,
    string FilePath,
    int Line);

internal sealed record SolverProfileEntry(
    string Symbol,
    string Obligation,
    string Contract,
    string FilePath,
    int Line,
    string Status,
    string Source,
    long RlimitCount,
    string? ReasonUnknown);

internal static class Z3SolverRunner
{
    private const string DoneSentinel = "__VERIFIABLE_DONE__";
    private const string InfoSentinel = "__VERIFIABLE_INFO_DONE__";

    /// <summary>
    /// Deterministic Z3 resource budget for an ordinary proof obligation (about 3–7 s of solver work), replacing
    /// machine-speed-dependent wall-clock cutoffs so laptops and loaded CI runners produce the same verdict.
    /// </summary>
    internal const int DefaultRlimit = 15_000_000;

    /// <summary>Deterministic Z3 resource budget for queries containing <c>str.in_re</c> regular-expression constraints.</summary>
    internal const int RegexRlimit = 50_000_000;

    private const int DefaultBackstopTimeoutMs = 30_000;

    /// <summary>
    /// The default memory budget of one Z3 process, in MB (<c>-memory:N</c>). Z3 builds a string or array model value
    /// by value, so one query can ask for gigabytes; the work limit counts steps, not memory, and cannot stop that.
    /// </summary>
    internal const int DefaultMemoryMb = 1024;

    /// <summary>The largest budget accepted from configuration (a 64-bit Z3 allows more, but 1 TB is a typo).</summary>
    internal const int MaxMemoryMb = 1_048_576;

    /// <summary>
    /// The memory budget (MB) for Z3 queries the current thread starts, set by the analyzer from
    /// <c>VerifiableZ3MemoryMB</c> at the top of each action. Queries run on the calling thread, so it applies to every
    /// query an action makes, without passing it through each helper. Null means <see cref="DefaultMemoryMb"/>.
    /// </summary>
    [ThreadStatic] internal static int? MemoryBudgetMb;

    /// <summary>Sets the memory budget for queries the current thread starts from here on (see <see cref="MemoryBudgetMb"/>).</summary>
    internal static void SetMemoryBudget(int? memoryMb) => MemoryBudgetMb = memoryMb;

    internal static int ResolveMemoryMb(int? explicitMb)
    {
        if (explicitMb is > 0) return explicitMb.Value;
        return MemoryBudgetMb is > 0 ? MemoryBudgetMb.Value : DefaultMemoryMb;
    }

    /// <summary>Text Z3 prints when a process passes its <c>-memory</c> cap; the process exits right after.</summary>
    private const string MemoryOutLine = "(error \"out of memory\")";

    /// <summary>The reason given when Z3 flagged its own answer (#326): the answer is not acted on.</summary>
    internal const string ModelRejectedReason = "Z3 gave an answer that failed its own model check";

    /// <summary>The <c>:reason-unknown</c> Z3 gives when a tactic stops on its memory limit.</summary>
    private const string MemoryOutReason = "memout";

    internal static string MemoryOutMessage(int memoryMb) =>
        $"Z3 ran out of its {memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture)} MB memory budget (VerifiableZ3MemoryMB); the obligation is not proved. " +
        "Make the proof smaller (bound the string or array lengths it needs) or raise VerifiableZ3MemoryMB.";
    private const int RegexBackstopTimeoutMs = 60_000;

    /// <summary>
    /// A retry with a tactic. Under a deterministic <c>:rlimit</c>, the tactic runs under half the query's resource budget;
    /// under an explicit wall-clock timeout (with <c>rlimit == 0</c>), it uses <c>try-for</c> with half the timeout and at
    /// least 500 ms.
    /// </summary>
    private static string RetryCheckSat(string tactic, int timeoutMs, int rlimit) =>
        rlimit > 0
            ? $"(check-sat-using {tactic})"
            : $"(check-sat-using (try-for {tactic} {RetryTimeoutMs(timeoutMs).ToString(System.Globalization.CultureInfo.InvariantCulture)}))";

    /// <summary>The last try for a query that plain <c>(check-sat)</c> left undecided (issue #160).</summary>
    private const string PreprocessTactic = "(then simplify solve-eqs smt)";

    /// <summary>
    /// The first retry for an undecided query with floating-point terms (#311). Z3 decides a query of floating-point and
    /// bit-vector terms alone by turning it into bits up front, but once it has an Int or a Real too, plain
    /// <c>(check-sat)</c> leaves the floating-point terms to its lazy theory solver, which often runs out of budget on a
    /// multiplication or a division. This tactic does what the pure case does: <c>fpa2bv</c> rewrites floating-point terms
    /// into bit-vectors and <c>bit-blast</c> into bits, then the SMT solver works on the rest. Each step keeps the formula
    /// equisatisfiable (and maps a model back), so a definite answer means what it means for plain <c>(check-sat)</c>.
    /// </summary>
    private const string FloatBlastTactic = "(then simplify solve-eqs fpa2bv simplify bit-blast smt)";

    /// <summary>Whether a script has floating-point terms, which the floating-point retry is for.</summary>
    internal static bool UsesFloatingPoint(string scriptBody) =>
        scriptBody.Contains("(fp.", StringComparison.Ordinal) || scriptBody.Contains("(_ to_fp", StringComparison.Ordinal) ||
        scriptBody.Contains("Float64", StringComparison.Ordinal) || scriptBody.Contains("Float32", StringComparison.Ordinal) ||
        scriptBody.Contains("Float16", StringComparison.Ordinal) || scriptBody.Contains("FloatingPoint", StringComparison.Ordinal);

    private static int RetryTimeoutMs(int timeoutMs) => Math.Max(500, timeoutMs / 2);

    private static int RetryRlimit(int rlimit) => rlimit > 0 ? Math.Max(1_000_000, rlimit / 2) : 0;

    /// <summary>Whether a script converts between Ints and bit-vectors, which the int-blasting retry is for.</summary>
    internal static bool MixesIntsAndBitVectors(string scriptBody) =>
        scriptBody.Contains("bv2int", StringComparison.Ordinal) || scriptBody.Contains("int2bv", StringComparison.Ordinal);
    private const string ModelSentinel = "__VERIFIABLE_MODEL_DONE__";
    private const string CoreSentinel = "__VERIFIABLE_CORE_DONE__";
    private const int DefaultTimeoutMs = 2500;
    private const int RegexTimeoutMs = 10000;

    internal static readonly AsyncLocal<SolverCallContext?> CurrentCallContext = new();
    internal static readonly AsyncLocal<ConcurrentQueue<SolverProfileEntry>?> ActiveProfile = new();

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
    /// Start of the message for a Z3 process that died on its own (a segfault, an abort: not a stall we killed, not its memory cap).
    /// Z3 5.3.3 segfaults on some queries under <c>smt.bv.solver=2</c> (the int-blasting retry); see issue #294.
    /// </summary>
    private const string CrashMessagePrefix = "Z3 crashed";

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
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null,
        int? memoryMb = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pool = PoolFor(z3Path, ResolveMemoryMb(memoryMb));
        return pool.RunQuery(smtScriptBody, ComputeSha256(smtScriptBody), timeoutMs, satEvalExprs, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The worker pool for the Z3 at <paramref name="z3Path"/>. Pools are keyed by the full <see cref="Z3Identity"/>,
    /// not by the path, so a replaced binary (or libz3) gets fresh workers, and a worker started from the old binary
    /// is never asked a question whose answer will be cached under the new identity.
    /// </summary>
    private static WorkerPool PoolFor(string z3Path, int memoryMb) =>
        PoolsByIdentity.GetOrAdd(Z3Identity(z3Path) + "|memory=" + memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => new WorkerPool(z3Path, memoryMb));

    /// <summary>Test seam: the pool object used for <paramref name="z3Path"/> right now (same object only for the same identity).</summary>
    internal static object PoolObjectFor(string z3Path) => PoolFor(z3Path, ResolveMemoryMb(explicitMb: null));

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
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null,
        int? rlimit = null,
        string? cacheDirectory = null,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false,
        int? memoryMb = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var z3Path = DiscoverZ3Path(msbuildZ3Path, sourceFilePath);
        if (z3Path is null)
        {
            return cacheOnly
                ? new SmtQueryResult(SmtStatus.Unknown, string.Empty, new Dictionary<string, string>(), null, CacheMiss: true)
                : new SmtQueryResult(SmtStatus.SolverUnavailable, string.Empty, new Dictionary<string, string>(), "Z3 binary not found.");
        }

        var (effectiveRlimit, effectiveTimeoutMs) = ResolveBudget(smtScriptBody, timeoutMs, rlimit);
        var effectiveMemoryMb = ResolveMemoryMb(memoryMb);

        Interlocked.Increment(ref _queries);
        var solverKey = SignedAnswerCache.HasPortableKeyConfigured() ? Z3ContentIdentity(z3Path) : Z3Identity(z3Path);
        var hashInput = BuildHashInput(solverKey, string.Empty, effectiveTimeoutMs, smtScriptBody, satEvalExprs, effectiveRlimit, effectiveMemoryMb);
        var hash = ComputeSha256(hashInput);
        if (MemoryCache.TryGetValue(hash, out var cached))
        {
            Interlocked.Increment(ref _memoryHits);
            RecordProfile(cached, "memory");
            return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (TryLoadDiskCache(hash, cacheDirectory, out var diskCached))
        {
            Interlocked.Increment(ref _diskHits);
            MemoryCache.TryAdd(hash, diskCached!);
            RecordProfile(diskCached!, "disk");
            return diskCached!;
        }

        if (cacheOnly)
        {
            return new SmtQueryResult(SmtStatus.Unknown, hash, new Dictionary<string, string>(), null, CacheMiss: true);
        }

        cancellationToken.ThrowIfCancellationRequested();

        Interlocked.Increment(ref _solverRuns);
        var pool = PoolFor(z3Path, effectiveMemoryMb);
        var result = pool.RunQuery(smtScriptBody, hash, effectiveTimeoutMs, satEvalExprs, effectiveRlimit, cancellationToken);
        RecordProfile(result, "solver");

        if (ProofKernel.IsCacheable(result.Status))
        {
            MemoryCache.TryAdd(hash, result);
            TrySaveDiskCache(hash, cacheDirectory, result);
        }

        return result;
    }

    internal static void ClearMemoryCachesForTesting()
    {
        MemoryCache.Clear();
        DetailedMemoryCache.Clear();
    }

    private static void RecordProfile(SmtQueryResult result, string source)
    {
        if (ActiveProfile.Value is not { } queue || CurrentCallContext.Value is not { } ctx)
        {
            return;
        }

        queue.Enqueue(new SolverProfileEntry(
            ctx.Symbol,
            ctx.Obligation,
            ctx.Contract,
            ctx.FilePath,
            ctx.Line,
            result.Status.ToString().ToLowerInvariant(),
            source,
            result.RlimitCount,
            result.ReasonUnknown));
    }

    internal static (int Rlimit, int TimeoutMs) ResolveBudget(string smtScriptBody, int timeoutMs, int? rlimit)
    {
        var isRegex = smtScriptBody.Contains("str.in_re", StringComparison.Ordinal);
        if (rlimit is int explicitRlimit && explicitRlimit >= 0)
        {
            var backstop = timeoutMs == DefaultTimeoutMs && explicitRlimit > 0
                ? (isRegex ? RegexBackstopTimeoutMs : DefaultBackstopTimeoutMs)
                : timeoutMs;
            return (explicitRlimit, backstop);
        }

        var envRlimitText = Environment.GetEnvironmentVariable("VERIFIABLE_Z3_RLIMIT");
        if (int.TryParse(envRlimitText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var envRlimit) &&
            envRlimit >= 1)
        {
            var backstop = timeoutMs == DefaultTimeoutMs
                ? (isRegex ? RegexBackstopTimeoutMs : DefaultBackstopTimeoutMs)
                : timeoutMs;
            return (envRlimit, backstop);
        }

        if (timeoutMs == DefaultTimeoutMs)
        {
            return isRegex
                ? (RegexRlimit, RegexBackstopTimeoutMs)
                : (DefaultRlimit, DefaultBackstopTimeoutMs);
        }

        return (0, timeoutMs);
    }

    public static SmtDetailedResult ExecuteWithUnsatCore(
        string smtScriptBody,
        string? msbuildZ3Path = null,
        string? sourceFilePath = null,
        int timeoutMs = 5000,
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null,
        int? rlimit = null,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false,
        int? memoryMb = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var z3Path = DiscoverZ3Path(msbuildZ3Path, sourceFilePath);
        if (z3Path is null)
        {
            return cacheOnly
                ? new SmtDetailedResult(SmtStatus.Unknown, string.Empty, new Dictionary<string, string>(), Array.Empty<string>(), null, CacheMiss: true)
                : new SmtDetailedResult(
                    SmtStatus.SolverUnavailable,
                    string.Empty,
                    new Dictionary<string, string>(),
                    Array.Empty<string>(),
                    "Z3 binary not found.");
        }

        var effectiveRlimit = rlimit ?? (timeoutMs == 5000 ? DefaultRlimit : 0);
        var effectiveTimeoutMs = effectiveRlimit > 0 && timeoutMs == 5000 ? DefaultBackstopTimeoutMs : timeoutMs;

        var effectiveMemoryMb = ResolveMemoryMb(memoryMb);
        var hashInput = BuildHashInput(Z3Identity(z3Path), "CORE", effectiveTimeoutMs, smtScriptBody, satEvalExprs, effectiveRlimit, effectiveMemoryMb);
        var hash = ComputeSha256(hashInput);
        if (DetailedMemoryCache.TryGetValue(hash, out var cached))
        {
            return cached;
        }

        if (cacheOnly)
        {
            return new SmtDetailedResult(SmtStatus.Unknown, hash, new Dictionary<string, string>(), Array.Empty<string>(), null, CacheMiss: true);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var pool = PoolFor(z3Path, effectiveMemoryMb);
        var result = pool.RunDetailedQuery(smtScriptBody, hash, effectiveTimeoutMs, produceUnsatCore: true, satEvalExprs, effectiveRlimit, cancellationToken);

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
        IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs,
        int rlimit = 0,
        int memoryMb = 0)
    {
        var evals = new StringBuilder();
        if (satEvalExprs is not null)
        {
            foreach (var (k, e) in satEvalExprs)
            {
                evals.Append(SolverPlumbingKernel.CacheKeyEvalEntry(k, e));
            }
        }

        var budget = rlimit > 0
            ? $"rlimit={rlimit.ToString(System.Globalization.CultureInfo.InvariantCulture)};timeout={timeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : timeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (memoryMb > 0)
        {
            budget += ";memory=" + memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // Answers cached before Z3 was asked to check its models (#326) must not be read back as checked ones.
        budget += ";model_validate";

        return SolverPlumbingKernel.CacheKeyMaterial(
            solverIdentity,
            mode,
            budget,
            smtScriptBody,
            evals.ToString());
    }

    private static readonly ConcurrentDictionary<string, SignedAnswerCache?> DiskCaches = new(StringComparer.Ordinal);

    private static SignedAnswerCache? GetDiskCache(string? explicitDirectory)
    {
        var dir = !string.IsNullOrWhiteSpace(explicitDirectory)
            ? explicitDirectory!
            : Environment.GetEnvironmentVariable("VERIFIABLE_CACHE_DIR") ?? string.Empty;
        var secret = Environment.GetEnvironmentVariable("VERIFIABLE_CACHE_KEY") ?? string.Empty;
        var cacheKey = dir + "|" + secret;
        return DiskCaches.GetOrAdd(cacheKey, _ => SignedAnswerCache.OpenConfigured(explicitDirectory));
    }

    private static bool TryLoadDiskCache(string hash, string? cacheDirectory, out SmtQueryResult? result)
    {
        result = null;
        return GetDiskCache(cacheDirectory)?.TryLoad(hash, out result) == true;
    }

    private static void TrySaveDiskCache(string hash, string? cacheDirectory, SmtQueryResult result) =>
        GetDiskCache(cacheDirectory)?.Save(hash, result);

    private static readonly System.Reflection.MethodInfo? ResolveLinkTargetMethod =
        typeof(File).GetMethod("ResolveLinkTarget", new[] { typeof(string), typeof(bool) });

    /// <summary>
    /// Host-independent content identity (SHA-256 of the Z3 executable and any dynamically loaded <c>libz3</c>),
    /// used when <c>VERIFIABLE_CACHE_KEY</c> enables a portable CI cache shared across runner VMs.
    /// </summary>
    internal static string Z3ContentIdentity(string z3Path)
    {
        try
        {
            var target = ResolveLink(z3Path);
            var info = new FileInfo(target);
            var stamp = $"{target}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var exeHash = LibraryHashes.GetOrAdd(stamp, _ => HashFile(target));
            return $"z3-sha256:{exeHash}{DynamicLibraryContentHashes(z3Path, target)}";
        }
        catch
        {
            return $"unreadable|{UnreadableIdentityNonce}";
        }
    }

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

    private static string DynamicLibraryContentHashes(string z3Path, string target)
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

        var hashes = new List<string>();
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
                    continue;
                }

                var lib = ResolveLink(file);
                var li = new FileInfo(lib);
                var stamp = $"{lib}|{li.Length}|{li.LastWriteTimeUtc.Ticks}";
                var hash = LibraryHashes.GetOrAdd(stamp, _ => HashFile(lib));
                hashes.Add($"{name}:{hash}");
            }
        }

        return hashes.Count == 0 ? string.Empty : "|libs:" + string.Join(",", hashes);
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
            // A decimal is the only C# type modelled as a Real, and Z3 prints a whole Real as "999999.0".
            if (raw.Length > 2 && raw.IndexOf('.') > 0 &&
                decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var realValue))
            {
                return realValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m";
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
            var numStr = FormatSmtValue(parts[1]).TrimEnd('m');
            var denStr = FormatSmtValue(parts[2]).TrimEnd('m');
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

        if (parts.Count >= 2 && BuiltTypeName(parts[0]) is { } typeName)
        {
            var formattedArgs = new List<string>(parts.Count - 1);
            for (var k = 1; k < parts.Count; k++)
            {
                formattedArgs.Add(FormatSmtValue(parts[k]));
            }
            return $"{typeName}({string.Join(", ", formattedArgs)})";
        }

        return raw;
    }

    /// <summary>The type a constructor of the model builds (<c>mk-Dt_Name_1</c>, or <c>case_Dt_Name_1_Dt_Family_2</c> of a closed family), or null.</summary>
    private static string? BuiltTypeName(string constructor)
    {
        const string built = "mk-Dt_", ofFamily = "case_Dt_";
        if (constructor.StartsWith(built, StringComparison.Ordinal)) return constructor.Substring(built.Length);
        if (!constructor.StartsWith(ofFamily, StringComparison.Ordinal)) return null;
        var family = constructor.LastIndexOf("_Dt_", StringComparison.Ordinal);
        return family > ofFamily.Length ? constructor.Substring(ofFamily.Length, family - ofFamily.Length) : null;
    }

    private sealed class WorkerPool
    {
        private readonly string _z3Path;
        private readonly int _memoryMb;
        private readonly SemaphoreSlim _semaphore;
        private readonly ConcurrentBag<Z3Worker> _workers = new();

        public WorkerPool(string z3Path, int memoryMb)
        {
            _z3Path = z3Path;
            _memoryMb = memoryMb;
            var maxWorkers = Math.Max(1, Math.Min(Environment.ProcessorCount, 4));
            _semaphore = new SemaphoreSlim(maxWorkers, maxWorkers);
        }

        public SmtQueryResult RunQuery(
            string scriptBody,
            string hash,
            int timeoutMs,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null,
            int rlimit = 0,
            CancellationToken cancellationToken = default)
        {
            var detailed = RunDetailedQuery(scriptBody, hash, timeoutMs, produceUnsatCore: false, satEvalExprs, rlimit, cancellationToken);
            return new SmtQueryResult(
                detailed.Status,
                detailed.QueryHash,
                detailed.Model,
                detailed.ErrorMessage,
                detailed.RlimitCount,
                detailed.ReasonUnknown);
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
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs = null,
            int rlimit = 0,
            CancellationToken cancellationToken = default)
        {
            var result = RunDetailedQueryOnce(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs, rlimit, cancellationToken);
            if (IsStall(result))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = RunDetailedQueryOnce(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs, rlimit, cancellationToken);
            }

            if (IsCrash(result))
            {
                // A crash is the solver's bug, and in practice the int-blasting retry's: the same query without that retry
                // still gets its other strategies. If it crashes again, the answer stays undecided (never a proof).
                cancellationToken.ThrowIfCancellationRequested();
                result = RunDetailedQueryWithoutIntBlast(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs, rlimit, cancellationToken);
            }

            return result;
        }

        private SmtDetailedResult RunDetailedQueryWithoutIntBlast(
            string scriptBody,
            string hash,
            int timeoutMs,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs,
            int rlimit,
            CancellationToken cancellationToken)
        {
            Z3Worker.SetSkipIntBlastRetry(skip: true);
            try
            {
                return RunDetailedQueryOnce(scriptBody, hash, timeoutMs, produceUnsatCore, satEvalExprs, rlimit, cancellationToken);
            }
            finally
            {
                Z3Worker.SetSkipIntBlastRetry(skip: false);
            }
        }

        private static bool IsCrash(SmtDetailedResult result) =>
            result.Status == SmtStatus.Unknown &&
            result.ErrorMessage is { } message &&
            message.StartsWith(CrashMessagePrefix, StringComparison.Ordinal);

        /// <summary>
        /// Z3 stopped on its <c>-memory</c> cap and exited. The result is undecided, like a timeout (neither proved nor
        /// refuted, never cached), whatever else was read from the dead process.
        /// </summary>
        private static SmtDetailedResult MemoryOutResult(string hash, int memoryMb) =>
            new(SmtStatus.Unknown, hash, new Dictionary<string, string>(StringComparer.Ordinal), Array.Empty<string>(), MemoryOutMessage(memoryMb), ReasonUnknown: MemoryOutReason);

        /// <summary>Z3 died on its own mid-query. Undecided, like a timeout: neither proved nor refuted, never cached.</summary>
        private static SmtDetailedResult CrashResult(string hash, Z3Worker worker) =>
            new(SmtStatus.Unknown, hash, new Dictionary<string, string>(StringComparer.Ordinal), Array.Empty<string>(),
                $"{CrashMessagePrefix} while solving; the obligation is not proved{worker.DescribeExit()}.", ReasonUnknown: "crash");

        private static bool IsStall(SmtDetailedResult result) =>
            result.Status == SmtStatus.Unknown &&
            result.ErrorMessage is { } message &&
            message.StartsWith(StallMessagePrefix, StringComparison.Ordinal);

        private SmtDetailedResult RunDetailedQueryOnce(
            string scriptBody,
            string hash,
            int timeoutMs,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs,
            int rlimit,
            CancellationToken cancellationToken)
        {
            _semaphore.Wait(cancellationToken);
            Z3Worker? worker = null;
            var recycle = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_workers.TryTake(out worker) || !worker.IsAlive)
                {
                    worker?.Dispose();
                    worker = Z3Worker.Start(_z3Path, _memoryMb);
                }

                var result = worker.ExecuteDetailed(scriptBody, hash, timeoutMs, rlimit, produceUnsatCore, satEvalExprs, out recycle, cancellationToken);
                if (worker.MemoryOut)
                {
                    recycle = true;
                    return MemoryOutResult(hash, _memoryMb);
                }

                return result.Status == SmtStatus.Error && worker.Crashed ? CrashResult(hash, worker) : result;
            }
            catch (OperationCanceledException)
            {
                recycle = true;
                throw;
            }
            catch (Exception) when (worker is { MemoryOut: true })
            {
                // Writing to the dead process failed after it ran out of memory.
                recycle = true;
                return MemoryOutResult(hash, _memoryMb);
            }
            catch (Exception ex)
            {
                recycle = true;
                return worker is { Crashed: true }
                    ? CrashResult(hash, worker)
                    : new SmtDetailedResult(SmtStatus.Error, hash, new Dictionary<string, string>(), Array.Empty<string>(), ex.Message);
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
        private readonly int _memoryMb;
        private readonly StringBuilder _stderr = new();
        private volatile bool _killedByUs;

        /// <summary>Set on the calling thread while a query is retried after a Z3 crash: it skips the int-blasting retry (<c>smt.bv.solver=2</c>) that crashed.</summary>
        [ThreadStatic] private static bool _skipIntBlastRetry;

        public static void SetSkipIntBlastRetry(bool skip) => _skipIntBlastRetry = skip;

        /// <summary>Set when this worker's Z3 printed its out-of-memory error. The worker is then dead and its answers are void.</summary>
        public bool MemoryOut { get; private set; }

        private Z3Worker(Process process, int memoryMb)
        {
            _process = process;
            _memoryMb = memoryMb;
            _stdin = process.StandardInput;
            _stdout = process.StandardOutput;
        }

        public bool IsAlive => !_process.HasExited;

        public static Z3Worker Start(string z3Path, int memoryMb)
        {
            EnsureUnixExecutable(z3Path);
            var psi = new ProcessStartInfo
            {
                FileName = z3Path,
                Arguments = $"-memory:{memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture)} -in",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start Z3 at '{z3Path}'.");
            var worker = new Z3Worker(process, memoryMb);
            // Z3 prints its out-of-memory error on stderr, then exits, so stderr is kept (bounded) to read it back.
            process.ErrorDataReceived += (_, e) => worker.AppendStderr(e.Data);
            process.BeginErrorReadLine();
            return worker;
        }

        private void AppendStderr(string? line)
        {
            if (line is null) return;
            lock (_stderr)
            {
                if (_stderr.Length < 4096) _stderr.AppendLine(line);
            }
        }

        /// <summary>The stderr text read so far, once the process has exited and its error stream has been drained.</summary>
        private string DrainStderr()
        {
            try
            {
                if (_process.WaitForExit(5000))
                {
                    _process.WaitForExit();
                }
            }
            catch (InvalidOperationException)
            {
                // The process is already disposed or was never started: nothing more will arrive.
                return StderrSoFar();
            }

            return StderrSoFar();
        }

        /// <summary>Whether this worker's Z3 exited with a non-zero code or a signal, without being killed by us (call only after a failed query).</summary>
        public bool Crashed
        {
            get
            {
                try
                {
                    return !_killedByUs && _process.WaitForExit(2000) && _process.ExitCode != 0;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>How this worker's Z3 ended (its exit code and stderr), as a parenthesised suffix for a message.</summary>
        public string DescribeExit()
        {
            try
            {
                var stderr = DrainStderr().Trim();
                var detail = _process.HasExited ? "exit code " + _process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) : "still running";
                return stderr.Length > 0 ? $" (Z3 {detail}; stderr: {stderr})" : $" (Z3 {detail})";
            }
            catch (InvalidOperationException)
            {
                return " (Z3 process is gone)";
            }
        }

        private string StderrSoFar()
        {
            lock (_stderr)
            {
                return _stderr.ToString();
            }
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
            int rlimit,
            bool produceUnsatCore,
            IReadOnlyList<(string Key, string SmtExpr)>? satEvalExprs,
            out bool shouldRecycle,
            CancellationToken cancellationToken = default)
        {
            shouldRecycle = false;
            cancellationToken.ThrowIfCancellationRequested();
            var collectStats = ActiveProfile.Value is not null;

            // Each sentinel carries a fresh nonce. A model value can never equal it, because nothing Z3 was
            // told mentions it, so a counterexample that prints a sentinel's base text cannot end a read early.
            var nonce = Guid.NewGuid().ToString("N");
            var doneSentinel = DoneSentinel + nonce;
            var infoSentinel = InfoSentinel + nonce;
            var coreSentinel = CoreSentinel + nonce;
            var modelSentinel = ModelSentinel + nonce;
            var evalSentinel = EvalSentinel + nonce;

            void WriteScript(int scriptTimeoutMs = 0, int scriptRlimit = -1, int bvSolver = 0)
            {
                _stdin.WriteLine("(reset)");
                // Both :smt.bv.solver and :rlimit outlive (reset) in Z3, so every script sets both explicitly.
                var appliedRlimit = scriptRlimit >= 0 ? scriptRlimit : rlimit;
                _stdin.WriteLine($"(set-option :smt.bv.solver {bvSolver.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                _stdin.WriteLine($"(set-option :rlimit {appliedRlimit.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                _stdin.WriteLine($"(set-option :timeout {(scriptTimeoutMs > 0 ? scriptTimeoutMs : timeoutMs).ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                _stdin.WriteLine("(set-option :model true)");
                _stdin.WriteLine(ModelValidationKernel.ValidateModelOption);
                if (produceUnsatCore)
                {
                    _stdin.WriteLine("(set-option :produce-unsat-cores true)");
                }
                _stdin.WriteLine(scriptBody);
            }

            var hardWaitMs = timeoutMs + (HardWaitExtraMsOverride ?? DefaultHardWaitExtraMs);

            bool TryReadDiagnostics(bool includeReasonUnknown, out string? reason, out long rlimitSteps, out bool infoTimedOut)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reason = null;
                rlimitSteps = 0;
                if (includeReasonUnknown)
                {
                    _stdin.WriteLine("(get-info :reason-unknown)");
                }
                _stdin.WriteLine("(get-info :all-statistics)");
                _stdin.WriteLine($"(echo \"{infoSentinel}\")");
                _stdin.Flush();

                var infoOut = ReadUntilSentinel(infoSentinel, hardWaitMs, out infoTimedOut, cancellationToken);
                if (infoTimedOut) return false;

                if (includeReasonUnknown)
                {
                    reason = ParseReasonUnknown(infoOut);
                }
                rlimitSteps = ParseRlimitCount(infoOut);
                return true;
            }

            WriteScript();
            _stdin.WriteLine("(check-sat)");
            _stdin.WriteLine($"(echo \"{doneSentinel}\")");
            _stdin.Flush();

            var checkOutput = ReadUntilSentinel(doneSentinel, hardWaitMs, out var timedOut, cancellationToken);
            if (timedOut)
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            var status = ParseStatus(checkOutput, out var errorLine, out var modelRejected);
            string? unknownReason = null;
            long totalRlimit = 0;

            if (status == SmtStatus.Unknown || (collectStats && status is SmtStatus.Sat or SmtStatus.Unsat))
            {
                if (!TryReadDiagnostics(status == SmtStatus.Unknown, out unknownReason, out var stepCount, out var diagTimedOut))
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }
                totalRlimit += stepCount;
                unknownReason = ReasonUndecided(modelRejected, unknownReason);
            }

            // Asks again, on a fresh script, with another strategy. A definite answer replaces the undecided one; another
            // undecided answer adds its steps and keeps the first reason. False when the worker stalled.
            bool TryAgain(string checkSat, int scriptTimeoutMs, int bvSolver)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteScript(scriptTimeoutMs, RetryRlimit(rlimit), bvSolver);
                _stdin.WriteLine(checkSat);
                _stdin.WriteLine($"(echo \"{doneSentinel}\")");
                _stdin.Flush();

                var retryOutput = ReadUntilSentinel(doneSentinel, hardWaitMs, out var retryTimedOut, cancellationToken);
                if (retryTimedOut) return false;

                var retryStatus = ParseStatus(retryOutput, out var retryError, out var retryRejected);
                if (collectStats || retryStatus == SmtStatus.Unknown)
                {
                    if (!TryReadDiagnostics(retryStatus == SmtStatus.Unknown, out var retryReason, out var retrySteps, out _)) return false;
                    totalRlimit += retrySteps;
                    unknownReason ??= ReasonUndecided(retryRejected, retryReason);
                }

                if (retryStatus is SmtStatus.Sat or SmtStatus.Unsat)
                {
                    status = retryStatus;
                    errorLine = retryError;
                    unknownReason = null;
                }

                return true;
            }

            var retry = status == SmtStatus.Unknown && !produceUnsatCore;
            if (retry && UsesFloatingPoint(scriptBody) && !TryAgain(RetryCheckSat(FloatBlastTactic, timeoutMs, rlimit), 0, bvSolver: 0))
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            if (retry && status == SmtStatus.Unknown && !_skipIntBlastRetry && MixesIntsAndBitVectors(scriptBody) &&
                !TryAgain("(check-sat)", rlimit > 0 ? 0 : RetryTimeoutMs(timeoutMs), bvSolver: 2))
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            if (retry && status == SmtStatus.Unknown && !TryAgain(RetryCheckSat(PreprocessTactic, timeoutMs, rlimit), 0, bvSolver: 0))
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            if (status == SmtStatus.Error)
            {
                shouldRecycle = true;
                return new SmtDetailedResult(SmtStatus.Error, hash, new Dictionary<string, string>(), Array.Empty<string>(), errorLine ?? "Z3 returned an error.", totalRlimit);
            }

            if (status == SmtStatus.Unsat)
            {
                if (!produceUnsatCore)
                {
                    return new SmtDetailedResult(SmtStatus.Unsat, hash, new Dictionary<string, string>(), Array.Empty<string>(), null, totalRlimit);
                }

                cancellationToken.ThrowIfCancellationRequested();
                _stdin.WriteLine("(get-unsat-core)");
                _stdin.WriteLine($"(echo \"{coreSentinel}\")");
                _stdin.Flush();

                var coreOutput = ReadUntilSentinel(coreSentinel, hardWaitMs, out var coreTimedOut, cancellationToken);
                if (coreTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                var core = ParseUnsatCore(coreOutput);
                return new SmtDetailedResult(SmtStatus.Unsat, hash, new Dictionary<string, string>(), core, null, totalRlimit);
            }

            if (status != SmtStatus.Sat)
            {
                var unknownMsg = status == SmtStatus.Unknown
                    ? FormatUnknownMessage(unknownReason, totalRlimit, _memoryMb)
                    : null;
                return new SmtDetailedResult(status, hash, new Dictionary<string, string>(), Array.Empty<string>(), unknownMsg, totalRlimit, unknownReason);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _stdin.WriteLine("(get-model)");
            _stdin.WriteLine($"(echo \"{modelSentinel}\")");
            _stdin.Flush();

            var modelOutput = ReadUntilSentinel(modelSentinel, hardWaitMs, out var modelTimedOut, cancellationToken);
            if (modelTimedOut)
            {
                shouldRecycle = true;
                return Stalled(hash, hardWaitMs);
            }

            var model = ParseModel(modelOutput);

            if (satEvalExprs is { Count: > 0 })
            {
                cancellationToken.ThrowIfCancellationRequested();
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

                var evalOutput = ReadUntilSentinel(evalSentinel, hardWaitMs, out var evalTimedOut, cancellationToken);
                if (evalTimedOut)
                {
                    shouldRecycle = true;
                    return Stalled(hash, hardWaitMs);
                }

                MergeEvaluatedValues(evalOutput, satEvalExprs, model);
            }

            return new SmtDetailedResult(SmtStatus.Sat, hash, model, Array.Empty<string>(), null, totalRlimit);
        }

        private static string FormatUnknownMessage(string? reasonUnknown, long rlimitCount, int memoryMb)
        {
            if (string.Equals(reasonUnknown, MemoryOutReason, StringComparison.OrdinalIgnoreCase))
            {
                return MemoryOutMessage(memoryMb);
            }

            var hasReason = !string.IsNullOrWhiteSpace(reasonUnknown);
            if (hasReason && rlimitCount > 0)
            {
                return $"Z3 stopped after {rlimitCount.ToString(System.Globalization.CultureInfo.InvariantCulture)} resource steps (reason: {reasonUnknown}).";
            }
            if (hasReason)
            {
                return $"Z3 returned unknown (reason: {reasonUnknown}).";
            }
            if (rlimitCount > 0)
            {
                return $"Z3 returned unknown after {rlimitCount.ToString(System.Globalization.CultureInfo.InvariantCulture)} resource steps.";
            }
            return "Z3 returned unknown.";
        }

        internal static string? ParseReasonUnknown(string infoOutput)
        {
            if (string.IsNullOrWhiteSpace(infoOutput)) return null;
            const string tag = ":reason-unknown";
            var idx = infoOutput.IndexOf(tag, StringComparison.Ordinal);
            if (idx < 0) return null;

            var pos = idx + tag.Length;
            while (pos < infoOutput.Length && char.IsWhiteSpace(infoOutput[pos])) pos++;
            if (pos >= infoOutput.Length) return null;

            if (infoOutput[pos] == '"')
            {
                var endQuote = infoOutput.IndexOf('"', pos + 1);
                if (endQuote > pos)
                {
                    return infoOutput.Substring(pos + 1, endQuote - pos - 1).Trim();
                }
            }
            else if (infoOutput[pos] == '(')
            {
                var form = ReadBalancedForm(infoOutput, pos, out _);
                if (!string.IsNullOrWhiteSpace(form)) return form!.Trim();
            }
            else
            {
                var end = pos;
                while (end < infoOutput.Length && infoOutput[end] != ')' && !char.IsWhiteSpace(infoOutput[end])) end++;
                if (end > pos) return infoOutput.Substring(pos, end - pos).Trim();
            }

            return null;
        }

        internal static long ParseRlimitCount(string infoOutput)
        {
            if (string.IsNullOrWhiteSpace(infoOutput)) return 0;
            const string tag = ":rlimit-count";
            var idx = infoOutput.IndexOf(tag, StringComparison.Ordinal);
            if (idx < 0) return 0;

            var pos = idx + tag.Length;
            while (pos < infoOutput.Length && char.IsWhiteSpace(infoOutput[pos])) pos++;
            var end = pos;
            while (end < infoOutput.Length && char.IsDigit(infoOutput[end])) end++;
            return end > pos && long.TryParse(infoOutput.Substring(pos, end - pos), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var val)
                ? val
                : 0;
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

        private void KillProcessQuietly()
        {
            _killedByUs = true;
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
        }

        private string ReadUntilSentinel(string sentinel, int timeoutMs, out bool timedOut, CancellationToken cancellationToken = default)
        {
            var sb = new StringBuilder();
            var sawSentinel = false;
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
                        sawSentinel = true;
                        break;
                    }

                    sb.AppendLine(line);
                }
            });

            using var cancelReg = cancellationToken.Register(KillProcessQuietly);
            bool completed;
            try
            {
                completed = readTask.Wait(timeoutMs, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                KillProcessQuietly();
                throw;
            }

            if (!completed)
            {
                timedOut = true;
                KillProcessQuietly();
                return sb.ToString();
            }

            timedOut = false;
            var output = sb.ToString();
            // Output that ends without the sentinel means Z3 exited; its stderr may say why.
            if (IsMemoryOut(output) || (!sawSentinel && IsMemoryOut(DrainStderr())))
            {
                MemoryOut = true;
            }

            return output;
        }

        /// <summary>Whether Z3 printed its out-of-memory error as a whole line (a model value cannot be a whole line like this).</summary>
        private static bool IsMemoryOut(string output)
        {
            return Array.Exists(output.Split('\n'), line => string.Equals(line.Trim(), MemoryOutLine, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Why a check is undecided: Z3's own reason, unless the answer was one Z3 flagged (#326).</summary>
        private static string? ReasonUndecided(bool modelRejected, string? reported) =>
            modelRejected ? ModelRejectedReason : reported;

        private static SmtStatus ParseStatus(string output, out string? error, out bool modelRejected)
        {
            // Utility: split Z3's output into trimmed lines. Core: decide which line is the answer, and whether an
            // answer that Z3 reported an error with (a model that failed its own check, #326) may be acted on.
            var lines = ImmutableArrayOfTrimmedLines(output);
            var read = ProofKernel.ReadCheckSatAnswer(lines);
            var status = ModelValidationKernel.Confirm(read, ModelValidationKernel.ReportsError(lines));
            modelRejected = status != read;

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
