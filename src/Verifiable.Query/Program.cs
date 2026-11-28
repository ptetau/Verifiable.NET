using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;

namespace Verifiable.Query;

/// <summary>
/// Pure .NET Core CLI entrypoint for <c>verifiable-query</c>.
/// </summary>
public static class Program
{
    private const string HelpText = """
        Verifiable.Query — Ask formal yes/no questions and render Elm-style C# / Z3 diagnostics

        Usage:
          verifiable-query ask --project <path> --target <Type.Method|Type> --assert <expr> [options]
          verifiable-query check-invariant --project <path> --type <TypeName> --expr <lambda> [options]
          verifiable-query check --project <path> | --file <path> | --stdin | --sarif <build.sarif> [options]
          verifiable-query build <project-or-sln> [options] [-- <extra dotnet build args>]
          verifiable-query list --project <path> [options]
          verifiable-query clauses <project-or-dir> [--manifest <path>] [--out <file>]
          verifiable-query one-answer <project-or-dir> [--out <file>] [--symbol <pattern>] [--timeout <ms>]
          verifiable-query lock <project-or-dir> [--out <file>] [--symbols <pattern>] [--check]
          verifiable-query export <project-or-dir> [--out <file>] [--limit <n>] [--offset <n> | --cursor <c>]
          verifiable-query holes <project-or-dir> [--manifest <path>] [--out <file>]

        Commands:
          ask               Prove or refute a boolean C# claim on a method or all methods in a type/project.
          check-invariant   Verify an invariant across every [Verifiable] method producing a given domain type.
          check             Compile & run all Verifiable analyzers + Z3 (or present a SARIF 2.1 log) with full Elm formatting.
          build             Run `dotnet build` with SARIF capture and present CS*/VER* diagnostics in Elm format.
          list              List queryable [Verifiable] methods, [Invariant] members, and [TypeAlias<T>] types.
          clauses           Print a JSON report mapping each spec clause ID to the contracts and types that carry it.
          one-answer        Report whether each procedure's contract fixes one answer: fixed, open (with an input and two results), openAllowed, inconclusive, or noContract.
                            Exit 0 when nothing is open and unmarked, 1 when something is, 3 on a load error.
          lock              Write or refresh verifiable.lock.json (a hash of each member's contract); `--check` reports differences as JSON.
          export            Print every contract, type rule and invariant as JSON expression trees (schema verifiable-query/export@1).
          holes             Print a JSON array of every Spec.Hole (signature, contracts, clause text): the work list of unwritten bodies. Exit 1 if there are any.

        Options:
          --project <path>  Path to a .csproj file or directory containing C# sources.
          --file <path>     Path to a standalone .cs file (may be repeated).
          --stdin           Read C# source code directly from standard input.
          --sarif <path>    Path to a SARIF 2.1 log from `dotnet build -p:ErrorLog=build.sarif,version=2.1` (`check`).
          --target <name>   Target method (`LedgerEngine.PostTransfer`) or type (`LedgerEngine`).
          --all             Query every [Verifiable] method in scope (`ask` only).
          --type <name>     Domain type name for `check-invariant` (e.g. `LedgerState`, `TodoBoard`).
          --assert <expr>   Boolean C# expression or lambda (e.g. `result => result.State.TotalDebits == result.State.TotalCredits`).
          --expr <expr>     Alias for `--assert` (typically `s => s.TotalDebits == s.TotalCredits`).
          --assume <expr>   Extra assumption C# expression (e.g. `result.IsSuccess`).
          --because <text>  Human-readable note explaining why you are asking this question.
          --format <mode>   Output format: `elm` (default) or `json`.
          --color <mode>    ANSI terminal colors: `auto` (default), `always`, or `never` (honors `NO_COLOR`).
          --no-warnings     Hide warnings in `check` / `build` output.
          --timeout <ms>    Per-path Z3 timeout in milliseconds (default: 5000).
          --z3 <path>       Explicit path to z3 / z3.exe executable.
          --manifest <path> Clause manifest for `clauses` and `holes` (default: verifiable.clauses.json in the project directory, if present).
          --out <file>      Write the `clauses`, `holes` or `export` JSON to a file instead of standard output. For `lock`: the lock file
                            (default: verifiable.lock.json in the project directory), written, or read with `--check`.
          --symbols <pat>   `lock`: only members whose documentation ID or display name matches (`*` is a wildcard; repeatable).
          --check           `lock`: compare the source with the lock and print a JSON report; exit 1 on any difference.
          --limit <n>       With `export`, page size when printing (default 50, at most 1000); `--out` always writes everything.
          --offset <n>      With `export`, index of the first entry to print (`--cursor <c>` takes `page.nextCursor`).
          --symbol <pat>    Only the symbols (`Type.Method`) matching a substring or a `*` glob (`one-answer`).
          --verbose         Include internal SSA trace steps in proof core output.
          -h, --help        Show this help message.

        Environment Variables:
          VERIFIABLE_AGENT=1  Append machine-readable `<verifiable-*-result>{...}</verifiable-*-result>` JSON (disables ANSI colors).
          VERIFIABLE_Z3_PATH  Override Z3 executable discovery.
          NO_COLOR            Disable ANSI colors when `--color auto` is active.

        Exit Codes:
          0  Claim holds / check passed cleanly.
          1  Claim refuted / diagnostics reported.
          2  Solver returned unknown/inconclusive.
          3  Usage, source compilation, or query expression error.
          4  Z3 executable could not be found.
        """;

    private static readonly string[] KnownCommands = ["ask", "check-invariant", "check", "build", "list", "clauses", "holes", "lock", "one-answer", "export"];

    /// <summary>
    /// CLI entry point.
    /// </summary>
    public static int Main(string[] args)
    {
        return Run(args, Console.IsInputRedirected ? Console.In.ReadToEnd : null, Console.Out, Console.Error);
    }

    internal static int Run(
        string[] args,
        Func<string>? readStdin,
        TextWriter stdout,
        TextWriter stderr)
    {
        var agentMode = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT") == "1";
        var isRedirected = !ReferenceEquals(stdout, Console.Out) || Console.IsOutputRedirected;

        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            stdout.WriteLine(HelpText);
            return 0;
        }

        if (args.Contains("--version"))
        {
            stdout.WriteLine("0.1.0");
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        if (!KnownCommands.Contains(command))
        {
            var rankedCmd = Verifiable.Analyzers.ElmSuggest.Rank(command, KnownCommands, maxResults: 2);
            var didYouMean = Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(rankedCmd);
            var cmdFix = didYouMean is not null
                ? $"{didYouMean} Supported subcommands are `ask`, `check-invariant`, `check`, `build`, `list`, `clauses`, `holes`, `lock`, `one-answer`, and `export`."
                : "Use `ask`, `check-invariant`, `check`, `build`, `list`, `clauses`, `holes`, `lock`, `one-answer`, or `export` (run `verifiable-query --help`).";
            var errReport = new QueryReport(
                command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), "UNKNOWN COMMAND",
                $"Unknown subcommand `{args[0]}`.", Location.None,
                cmdFix);
            stderr.WriteLine(QueryFormatter.FormatReport(errReport, "elm", agentMode, false));
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        string? project = null;
        var files = new List<string>();
        var useStdin = false;
        string? sarifPath = null;
        string? target = null;
        var all = false;
        string? typeName = null;
        string? assertExpr = null;
        string? assumeExpr = null;
        string? because = null;
        var format = "elm";
        var colorMode = ElmColorMode.Auto;
        var includeWarnings = true;
        var timeoutMs = NormalizeTimeoutMs(5000);
        string? z3Path = null;
        var verbose = false;
        var extraBuildArgs = new List<string>();
        var positionalBuildTarget = (string?)null;
        string? manifestPath = null;
        string? outPath = null;
        var exportLimit = ContractExport.DefaultLimit;
        var exportOffset = 0;
        string? symbolPattern = null;
        var lockCheck = false;
        var lockSymbols = new List<string>();

        for (var i = 1; i < args.Length; i++)
        {
            var flag = args[i];
            if (flag == "--" && command == "build")
            {
                for (var j = i + 1; j < args.Length; j++) extraBuildArgs.Add(args[j]);
                break;
            }

            string? NextVal() => i + 1 < args.Length ? args[++i] : null;

            switch (flag)
            {
                case "--project":
                case "-p":
                    project = NextVal();
                    break;
                case "--file":
                case "-f":
                    var f = NextVal();
                    if (f is not null) files.Add(f);
                    break;
                case "--stdin":
                    useStdin = true;
                    break;
                case "--sarif":
                    sarifPath = NextVal();
                    break;
                case "--target":
                case "-t":
                    target = NextVal();
                    break;
                case "--all":
                    all = true;
                    break;
                case "--type":
                    typeName = NextVal();
                    break;
                case "--assert":
                case "--expr":
                    assertExpr = NextVal();
                    break;
                case "--assume":
                    assumeExpr = NextVal();
                    break;
                case "--because":
                    because = NextVal();
                    break;
                case "--format":
                    format = NextVal() ?? "elm";
                    break;
                case "--color":
                    colorMode = ElmAnsiRenderer.ParseColorMode(NextVal());
                    break;
                case "--no-warnings":
                    includeWarnings = false;
                    break;
                case "--timeout":
                    if (int.TryParse(NextVal(), out var parsedTimeout))
                    {
                        timeoutMs = NormalizeTimeoutMs(parsedTimeout);
                    }
                    break;
                case "--z3":
                    z3Path = NextVal();
                    break;
                case "--manifest":
                    manifestPath = NextVal();
                    break;
                case "--out":
                    outPath = NextVal();
                    break;
                case "--check" when command == "lock":
                    lockCheck = true;
                    break;
                case "--symbols" when command == "lock":
                    var sym = NextVal();
                    if (sym is not null) lockSymbols.Add(sym);
                    break;
                case "--symbol":
                    symbolPattern = NextVal();
                    break;
                case "--limit":
                    if (int.TryParse(NextVal(), out var parsedLimit)) exportLimit = Math.Max(parsedLimit, 0);
                    break;
                case "--offset":
                    if (int.TryParse(NextVal(), out var parsedOffset)) exportOffset = Math.Max(parsedOffset, 0);
                    break;
                case "--cursor":
                    var cursor = NextVal();
                    if (cursor is { Length: > 1 } && cursor[0] == 'o' && int.TryParse(cursor.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var cursorOffset)) exportOffset = cursorOffset;
                    break;
                case "--verbose":
                case "-v":
                    verbose = true;
                    break;
                default:
                    if (command is "build" or "clauses" or "holes" or "lock" or "one-answer" or "export" && !flag.StartsWith("-", StringComparison.Ordinal) && positionalBuildTarget is null)
                    {
                        positionalBuildTarget = flag;
                        break;
                    }
                    var uErr = new QueryReport(
                        command, assertExpr ?? string.Empty, assumeExpr, because, typeName ?? target,
                        QueryOutcomeStatus.Error, Array.Empty<MethodQueryResult>(),
                        "UNKNOWN OPTION", $"Unrecognized option `{flag}`.", Location.None,
                        "Run `verifiable-query --help` to see supported options.");
                    WriteOutput(command, uErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                    return ResolveExitCode(QueryOutcomeStatus.Error);
            }
        }

        var useColor = ElmAnsiRenderer.ShouldUseColor(colorMode, format, agentMode, isRedirected);

        if (command == "clauses")
        {
            return RunClauses(project ?? positionalBuildTarget, files, manifestPath, outPath, stdout, stderr);
        }

        if (command == "holes")
        {
            return RunClauses(project ?? positionalBuildTarget, files, manifestPath, outPath, stdout, stderr, holes: true);
        }

        if (command == "lock")
        {
            return RunLock(project ?? positionalBuildTarget, files, outPath, lockCheck, lockSymbols, stdout, stderr);
        }

        if (command == "one-answer")
        {
            return RunOneAnswer(project ?? positionalBuildTarget, files, outPath, symbolPattern, z3Path, timeoutMs, stdout, stderr);
        }

        if (command == "export")
        {
            return RunExport(project ?? positionalBuildTarget, files, outPath, Math.Min(exportLimit, ContractExport.MaxLimit), exportOffset, stdout, stderr);
        }

        if (command == "build")
        {
            var buildTarget = project ?? positionalBuildTarget;
            if (string.IsNullOrWhiteSpace(buildTarget))
            {
                var bErr = new QueryReport(
                    command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "MISSING BUILD TARGET",
                    "`build` requires a `.csproj` or `.sln` path.", Location.None,
                    "Example: verifiable-query build MyProject.csproj");
                WriteOutput(command, bErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            var (buildExit, buildReport, buildError) = ElmCheckEngine.RunDotnetBuild(buildTarget!, extraBuildArgs, includeWarnings);
            if (buildError is not null && buildReport.Diagnostics.Count == 0)
            {
                var bErr = new QueryReport(
                    command, string.Empty, null, null, buildTarget, QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "BUILD FAILED",
                    buildError, Location.None,
                    "Review the build output above and fix the project configuration or compilation error.");
                WriteOutput(command, bErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return buildExit;
            }

            var formattedBuild = ElmCheckEngine.FormatCheckReport(buildReport, format, agentMode);
            if (useColor) formattedBuild = ElmAnsiRenderer.Colorize(formattedBuild);
            (buildExit == 0 || format.Equals("json", StringComparison.OrdinalIgnoreCase) ? stdout : stderr).WriteLine(formattedBuild);
            return buildExit;
        }

        if (command == "check" && !string.IsNullOrWhiteSpace(sarifPath))
        {
            if (!File.Exists(sarifPath))
            {
                var sErr = new QueryReport(
                    command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "SARIF FILE NOT FOUND",
                    $"SARIF file not found: `{sarifPath}`.", Location.None,
                    "Generate one with `dotnet build MyProject.csproj -p:ErrorLog=build.sarif,version=2.1`.");
                WriteOutput(command, sErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            Microsoft.CodeAnalysis.CSharp.CSharpCompilation? optionalComp = null;
            if (!string.IsNullOrWhiteSpace(project) || files.Count > 0 || useStdin)
            {
                var stdinOpt = useStdin ? (readStdin?.Invoke() ?? Console.In.ReadToEnd()) : null;
                optionalComp = WorkspaceLoader.Load(project, files, stdinOpt).Compilation;
            }

            var sarifReport = ElmSarifPresenter.PresentSarif(File.ReadAllText(sarifPath!), optionalComp, includeWarnings);
            var formattedSarif = ElmCheckEngine.FormatCheckReport(sarifReport, format, agentMode);
            if (useColor) formattedSarif = ElmAnsiRenderer.Colorize(formattedSarif);
            var sarifExit = sarifReport.ErrorCount > 0 ? 1 : 0;
            (sarifExit == 0 || format.Equals("json", StringComparison.OrdinalIgnoreCase) ? stdout : stderr).WriteLine(formattedSarif);
            return sarifExit;
        }

        string? stdinText = null;
        if (useStdin)
        {
            stdinText = readStdin?.Invoke() ?? Console.In.ReadToEnd();
        }

        var loadResult = WorkspaceLoader.Load(project, files, stdinText);
        if (loadResult.ErrorMessage is not null || loadResult.Compilation is null)
        {
            var lErr = new QueryReport(
                command, assertExpr ?? string.Empty, assumeExpr, because, typeName ?? target,
                QueryOutcomeStatus.Error, Array.Empty<MethodQueryResult>(),
                "FAILED TO LOAD SOURCES", loadResult.ErrorMessage ?? "Could not load C# sources.",
                Location.None, "Check `--project`, `--file`, or `--stdin` arguments.");
            WriteOutput(command, lErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        if (command == "check")
        {
            var checkReport = ElmCheckEngine.CheckCompilation(loadResult.Compilation, loadResult.CompilationErrors, z3Path, includeWarnings);
            var formattedCheck = ElmCheckEngine.FormatCheckReport(checkReport, format, agentMode);
            if (useColor) formattedCheck = ElmAnsiRenderer.Colorize(formattedCheck);
            var checkExit = checkReport.ErrorCount > 0 ? 1 : 0;
            (checkExit == 0 || format.Equals("json", StringComparison.OrdinalIgnoreCase) ? stdout : stderr).WriteLine(formattedCheck);
            return checkExit;
        }

        if (loadResult.CompilationErrors.Count > 0)
        {
            var rewritten = ElmCSharpDiagnosticRewriter.Rewrite(loadResult.Compilation, loadResult.CompilationErrors);
            var cErr = new QueryReport(
                command, assertExpr ?? string.Empty, assumeExpr, because, typeName ?? target,
                QueryOutcomeStatus.Error, Array.Empty<MethodQueryResult>(),
                rewritten.Title, rewritten.Message, rewritten.Location, rewritten.FixHint);
            WriteOutput(command, cErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        var compilation = loadResult.Compilation;

        if (command == "list")
        {
            var inv = QueryEngine.ListSymbols(compilation);
            var invOut = QueryFormatter.FormatInventory(inv, format, agentMode);
            if (useColor) invOut = ElmAnsiRenderer.Colorize(invOut);
            stdout.WriteLine(invOut);
            return 0;
        }

        if (command == "check-invariant")
        {
            if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(assertExpr))
            {
                var mErr = new QueryReport(
                    command, assertExpr ?? string.Empty, assumeExpr, because, typeName,
                    QueryOutcomeStatus.Error, Array.Empty<MethodQueryResult>(),
                    "MISSING REQUIRED ARGUMENTS",
                    "`check-invariant` requires `--type <TypeName>` and `--expr <lambda>`.",
                    Location.None,
                    "Example: verifiable-query check-invariant --project App.csproj --type LedgerState --expr \"s => s.TotalDebits == s.TotalCredits\"");
                WriteOutput(command, mErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            var report = QueryEngine.CheckInvariant(compilation, typeName!, assertExpr!, assumeExpr, because, z3Path, timeoutMs);
            WriteOutput(command, report, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(report.Status);
        }

        // command == "ask"
        if (string.IsNullOrWhiteSpace(assertExpr))
        {
            var aErr = new QueryReport(
                command, string.Empty, assumeExpr, because, target,
                QueryOutcomeStatus.Error, Array.Empty<MethodQueryResult>(),
                "MISSING QUERY CLAIM",
                "`ask` requires `--assert <expr>` (or `--expr <expr>`).",
                Location.None,
                "Example: verifiable-query ask --project App.csproj --target LedgerEngine.PostTransfer --assert \"result.State.TotalDebits == result.State.TotalCredits\"");
            WriteOutput(command, aErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        var askReport = QueryEngine.Ask(compilation, target, all, assertExpr!, assumeExpr, because, z3Path, timeoutMs);
        WriteOutput(command, askReport, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
        return ResolveExitCode(askReport.Status);
    }

    private static int RunLock(
        string? project,
        IReadOnlyList<string> files,
        string? outPath,
        bool check,
        IReadOnlyList<string> symbols,
        TextWriter stdout,
        TextWriter stderr)
    {
        var load = WorkspaceLoader.Load(project, files, null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            stderr.WriteLine(load.ErrorMessage ?? "Could not load C# sources. Pass a project or directory: `verifiable-query lock <project-or-dir>`.");
            return 3;
        }

        var baseDir = project is not null
            ? (File.Exists(project) ? Path.GetDirectoryName(Path.GetFullPath(project))! : Path.GetFullPath(project))
            : Directory.GetCurrentDirectory();
        var lockPath = outPath ?? LockCommand.DefaultLockPath(baseDir);
        var result = check
            ? LockCommand.Check(load.Compilation, lockPath, baseDir, symbols)
            : LockCommand.Write(load.Compilation, lockPath, symbols);
        if (result.Error is not null)
        {
            stderr.WriteLine(result.Error);
        }
        if (result.Output is not null)
        {
            stdout.WriteLine(result.Output);
        }
        return result.ExitCode;
    }

    private static int RunOneAnswer(
        string? project,
        IReadOnlyList<string> files,
        string? outPath,
        string? symbolPattern,
        string? z3Path,
        QueryTimeoutMs timeoutMs,
        TextWriter stdout,
        TextWriter stderr)
    {
        var load = WorkspaceLoader.Load(project, files, null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            stderr.WriteLine(load.ErrorMessage ?? "Could not load C# sources. Pass a project or directory: `verifiable-query one-answer <project-or-dir>`.");
            return 3;
        }

        if (load.CompilationErrors.Count > 0)
        {
            foreach (var d in load.CompilationErrors.Take(8)) stderr.WriteLine(d.ToString());
            stderr.WriteLine("The sources do not compile, so the one-answer check cannot run.");
            return 3;
        }

        var report = OneAnswerReport.Build(load.Compilation, symbolPattern, z3Path, timeoutMs.Value);
        if (outPath is not null)
        {
            File.WriteAllText(outPath, report.Json + Environment.NewLine);
        }
        else
        {
            stdout.WriteLine(report.Json);
        }

        return report.HasOpen ? 1 : 0;
    }

    private static int RunExport(
        string? project,
        IReadOnlyList<string> files,
        string? outPath,
        int limit,
        int offset,
        TextWriter stdout,
        TextWriter stderr)
    {
        var load = WorkspaceLoader.Load(project, files, null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            stderr.WriteLine(load.ErrorMessage ?? "Could not load C# sources. Pass a project or directory: `verifiable-query export <project-or-dir>`.");
            return 3;
        }

        // Paths are relative to the project folder (or the current folder for --file), so the output does not depend on the machine.
        var baseDir = project is not null
            ? (File.Exists(project) ? Path.GetDirectoryName(Path.GetFullPath(project))! : Path.GetFullPath(project))
            : Directory.GetCurrentDirectory();
        var exported = ContractExport.Collect(load.Compilation, baseDir);
        if (outPath is not null)
        {
            File.WriteAllText(outPath, ContractExport.Document(exported, int.MaxValue, 0, null, baseDir) + "\n", new System.Text.UTF8Encoding(false));
        }

        stdout.Write(ContractExport.Document(exported, limit, offset, outPath, baseDir) + "\n");
        return 0;
    }

    private static int RunClauses(
        string? project,
        IReadOnlyList<string> files,
        string? manifestPath,
        string? outPath,
        TextWriter stdout,
        TextWriter stderr,
        bool holes = false)
    {
        var load = WorkspaceLoader.Load(project, files, null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            stderr.WriteLine(load.ErrorMessage ?? $"Could not load C# sources. Pass a project or directory: `verifiable-query {(holes ? "holes" : "clauses")} <project-or-dir>`.");
            return 3;
        }

        var baseDir = project is not null
            ? (File.Exists(project) ? Path.GetDirectoryName(Path.GetFullPath(project))! : Path.GetFullPath(project))
            : Directory.GetCurrentDirectory();
        if (manifestPath is null && Directory.Exists(baseDir))
        {
            manifestPath = Directory.EnumerateFiles(baseDir)
                .FirstOrDefault(f => Verifiable.Analyzers.ClauseManifest.IsManifestPath(f));
        }

        if (holes)
        {
            var report = HoleReport.Build(load.Compilation, baseDir, manifestPath);
            if (report.ErrorMessage is not null)
            {
                stderr.WriteLine(report.ErrorMessage);
                return 3;
            }

            if (outPath is not null)
            {
                File.WriteAllText(outPath, report.Json + Environment.NewLine);
            }
            else
            {
                stdout.WriteLine(report.Json);
            }

            return report.HoleCount > 0 ? 1 : 0;
        }

        var result = ClauseReport.Build(load.Compilation, baseDir, manifestPath);
        if (result.ErrorMessage is not null)
        {
            stderr.WriteLine(result.ErrorMessage);
            return 3;
        }

        if (outPath is not null)
        {
            File.WriteAllText(outPath, result.Json + Environment.NewLine);
        }
        else
        {
            stdout.WriteLine(result.Json);
        }

        return result.HasErrors ? 1 : 0;
    }

    [Verifiable]
    internal static QueryTimeoutMs NormalizeTimeoutMs(int requestedMs)
    {
        if (requestedMs < 1) return QueryTimeoutMs.From(5000);
        if (requestedMs > 600_000) return QueryTimeoutMs.From(600_000);
        return QueryTimeoutMs.From(requestedMs);
    }

    [Verifiable]
    internal static int ResolveExitCode(QueryOutcomeStatus status)
    {
        Spec.Ensures<int>(
            result => result >= 0 && result <= 4,
            "verifiable-query exit codes must be in 0..4.");

        if (status == QueryOutcomeStatus.Proved) return 0;
        if (status == QueryOutcomeStatus.Refuted) return 1;
        if (status == QueryOutcomeStatus.Inconclusive) return 2;
        if (status == QueryOutcomeStatus.Error) return 3;
        if (status == QueryOutcomeStatus.Z3NotFound) return 4;
        return 3;
    }

    private static void WriteOutput(
        string command,
        QueryReport report,
        string format,
        ElmColorMode colorMode,
        bool agentMode,
        bool verbose,
        bool isRedirected,
        TextWriter stdout,
        TextWriter stderr)
    {
        var formatted = QueryFormatter.FormatReport(report, format, agentMode, verbose);
        if (ElmAnsiRenderer.ShouldUseColor(colorMode, format, agentMode, isRedirected))
        {
            formatted = ElmAnsiRenderer.Colorize(formatted);
        }

        if (format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            stdout.WriteLine(formatted);
        }
        else if (report.Status is QueryOutcomeStatus.Error or QueryOutcomeStatus.Z3NotFound)
        {
            stderr.WriteLine(formatted);
        }
        else
        {
            stdout.WriteLine(formatted);
        }
    }
}
