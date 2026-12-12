using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The MSBuild properties <see cref="VerifiableSmtAnalyzer"/> reads once per compilation, as the analyzer sees them.
/// </summary>
/// <param name="Z3Path"><c>VerifiableZ3Path</c>: the solver to use before searching for one.</param>
/// <param name="CacheDir"><c>VerifiableCacheDir</c>: where solver answers are cached.</param>
/// <param name="CacheOnly">A design-time build with <c>VerifiableIdeLiveProving</c> set to <c>cache-only</c>: serve cached answers, never start the solver.</param>
/// <param name="Scope">The methods to prove: the query's scope, else <c>VerifiableScope</c>; null proves every method.</param>
/// <param name="ObligationTimeoutMs"><c>VerifiableZ3TimeoutMs</c> when it is a whole number from 1 to 600000; else null.</param>
/// <param name="ObligationRlimit"><c>VerifiableZ3Rlimit</c> when it is a non-negative whole number; else null.</param>
/// <param name="ObligationMemoryMb"><c>VerifiableZ3MemoryMB</c> when it is in range; else null.</param>
/// <param name="RequireOneAnswer"><c>VerifiableRequireOneAnswer</c>.</param>
/// <param name="IsAgentMode"><c>VERIFIABLE_AGENT</c> in the environment or <c>VerifiableAgent</c> in the build.</param>
/// <param name="ClosedEnums"><c>VerifiableClosedEnums</c>.</param>
/// <param name="NonDefaultImmutableArrays"><c>VerifiableNonDefaultImmutableArrays</c>; a source file's own setting can override it.</param>
/// <param name="AllowMissingSolver"><c>VerifiableAllowMissingZ3</c>.</param>
internal sealed record SmtBuildOptions(
    string? Z3Path,
    string? CacheDir,
    bool CacheOnly,
    IReadOnlyList<string>? Scope,
    int? ObligationTimeoutMs,
    int? ObligationRlimit,
    int? ObligationMemoryMb,
    bool RequireOneAnswer,
    bool IsAgentMode,
    bool ClosedEnums,
    bool NonDefaultImmutableArrays,
    bool AllowMissingSolver)
{
    /// <summary>A switch is on when it is <c>1</c> or <see langword="true"/> in any letter case; any other text, or none, is off.</summary>
    internal static bool IsTrue(string? value) =>
        value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the properties from the compilation's global options. <paramref name="queryScope"/> wins over <c>VerifiableScope</c>;
    /// <paramref name="envAgent"/> is the <c>VERIFIABLE_AGENT</c> environment variable, which the caller reads.
    /// </summary>
    internal static SmtBuildOptions Read(AnalyzerConfigOptions globalOptions, IReadOnlyList<string>? queryScope, string? envAgent)
    {
        globalOptions.TryGetValue("build_property.VerifiableZ3Path", out var msbuildZ3Path);
        globalOptions.TryGetValue("build_property.VerifiableAgent", out var msbuildAgent);
        globalOptions.TryGetValue("build_property.VerifiableClosedEnums", out var msbuildClosedEnums);
        globalOptions.TryGetValue("build_property.VerifiableNonDefaultImmutableArrays", out var msbuildNonDefaultImmArr);
        globalOptions.TryGetValue("build_property.VerifiableAllowMissingZ3", out var msbuildAllowMissingZ3);
        globalOptions.TryGetValue("build_property.VerifiableScope", out var msbuildScope);
        globalOptions.TryGetValue("build_property.VerifiableZ3TimeoutMs", out var msbuildTimeout);
        globalOptions.TryGetValue("build_property.VerifiableZ3Rlimit", out var msbuildRlimit);
        globalOptions.TryGetValue("build_property.VerifiableZ3MemoryMB", out var msbuildMemoryMb);
        globalOptions.TryGetValue("build_property.VerifiableCacheDir", out var msbuildCacheDir);
        globalOptions.TryGetValue("build_property.DesignTimeBuild", out var msbuildDesignTimeBuild);
        globalOptions.TryGetValue("build_property.VerifiableIdeLiveProving", out var msbuildIdeLiveProving);
        globalOptions.TryGetValue("build_property.VerifiableRequireOneAnswer", out var msbuildRequireOneAnswer);

        var cacheOnly = IsTrue(msbuildDesignTimeBuild) &&
            string.Equals(msbuildIdeLiveProving, "cache-only", StringComparison.OrdinalIgnoreCase);
        var timeoutMs = int.TryParse(msbuildTimeout, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedTimeout) &&
                        parsedTimeout >= 1 && parsedTimeout <= 600_000
            ? parsedTimeout
            : (int?)null;
        var rlimit = int.TryParse(msbuildRlimit, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedRlimit) &&
                     parsedRlimit >= 0
            ? parsedRlimit
            : (int?)null;

        return new SmtBuildOptions(
            Z3Path: msbuildZ3Path,
            CacheDir: msbuildCacheDir,
            CacheOnly: cacheOnly,
            Scope: queryScope ?? VerifiableSmtAnalyzer.ParseScope(msbuildScope),
            ObligationTimeoutMs: timeoutMs,
            ObligationRlimit: rlimit,
            ObligationMemoryMb: VerifiableSmtAnalyzer.ParseMemoryMb(msbuildMemoryMb),
            RequireOneAnswer: IsTrue(msbuildRequireOneAnswer),
            IsAgentMode: IsTrue(envAgent) || IsTrue(msbuildAgent),
            ClosedEnums: IsTrue(msbuildClosedEnums),
            NonDefaultImmutableArrays: IsTrue(msbuildNonDefaultImmArr),
            AllowMissingSolver: IsTrue(msbuildAllowMissingZ3));
    }
}
