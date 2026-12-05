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
          verifiable-query pack --project <path> (--target <symbols> | --clause <ids>) [--max-tokens <n>]
          verifiable-query fix --project <path> [--rule <id>] [--target <symbols>] [--apply]
          verifiable-query explain [<rule id>...]
          verifiable-query describe
          verifiable-query data --project <path> --type <TypeName> (--rows <file.csv|.json> | --sql <query> --connection <cs>)
          verifiable-query mcp
          verifiable-query tools status [z3] | tools install [z3] [--to <dir>] [--force]
          verifiable-query impact --old <export.json> (--new <export.json> | --project <path>)
          verifiable-query one-answer <project-or-dir> [--out <file>] [--symbol <pattern>] [--timeout <ms>]
          verifiable-query lock <project-or-dir> [--out <file>] [--symbols <pattern>] [--check]
          verifiable-query export <project-or-dir> [--out <file>] [--limit <n>] [--offset <n> | --cursor <c>]
          verifiable-query holes <project-or-dir> [--manifest <path>] [--out <file>]
          verifiable-query attest <project-or-sln> [--out <file>] [--z3 <path>] [--rlimit <n>]

        Commands:
          ask               Prove or refute a boolean C# claim on a method or all methods in a type/project.
          check-invariant   Verify an invariant across every [Verifiable] method producing a given domain type.
          check             Compile & run all Verifiable analyzers + Z3 (or present a SARIF 2.1 log) with full Elm formatting.
          build             Run `dotnet build` with SARIF capture and present CS*/VER* diagnostics in Elm format.
          list              List queryable [Verifiable] methods, [Invariant] members, and [TypeAlias<T>] types.
          clauses           Map spec clause IDs to the contracts and rules that carry them, and report gaps.
          pack              Everything an agent needs to fill one method: contracts, clause text, types, helpers, callers.
          fix               Run the code fixes from the command line and return JSON text edits (--apply writes them).
          explain           Explain a rule: why it exists, how to fix it, and an example.
          describe          List every command, its options and its output schema.
          data              Run the current IsValid rules and invariants over existing rows; count failures by rule and clause.
          mcp               Serve every command as an MCP tool over stdio (same JSON in and out).
          tools             Show or install the pinned native tools (Z3) with checked SHA-256 checksums.
          impact            Compare two contract exports: widened / narrowed / changed, and the proofs each change breaks.
          one-answer        Report whether each procedure's contract fixes one answer: fixed, open (with an input and two results), openAllowed, inconclusive, or noContract.
                            Exit 0 when nothing is open and unmarked, 1 when something is, 3 on a load error.
          lock              Write or refresh verifiable.lock.json (a hash of each member's contract); `--check` reports differences (schema verifiable-query/lock@1).
          export            Print every contract, type rule and invariant as JSON expression trees (schema verifiable-query/export@1).
          holes             Print every Spec.Hole (schema verifiable-query/holes@1) (signature, contracts, clause text): the work list of unwritten bodies. Exit 1 if there are any.
          attest            Verify with every check forced on (whatever the build's RunAnalyzers, NoWarn or suppressors say) and write a
                            deterministic attestation (schema verifiable-query/attest@1). Exit non-zero on any suppression, hole, lock
                            change, uncovered clause, refuted or undecided proof.

        Options:
          --project <path>  Path to a .csproj file or directory containing C# sources.
          --file <path>     Path to a standalone .cs file (may be repeated).
          --stdin           Read C# source code directly from standard input.
          --sarif <path>    Path to a SARIF 2.1 log from `dotnet build -p:ErrorLog=build.sarif,version=2.1` (`check`).
          --target <name>   Target method (`LedgerEngine.PostTransfer`) or type (`LedgerEngine`).
                            With `check`, proves only these (comma-separated) symbols; alias `--symbol`.
          --all             Query every [Verifiable] method in scope (`ask` only).
          --type <name>     Domain type name for `check-invariant` (e.g. `LedgerState`, `TodoBoard`).
          --assert <expr>   Boolean C# expression or lambda (e.g. `result => result.State.TotalDebits == result.State.TotalCredits`).
          --expr <expr>     Alias for `--assert` (typically `s => s.TotalDebits == s.TotalCredits`).
          --assume <expr>   Extra assumption C# expression (e.g. `result.IsSuccess`).
          --because <text>  Human-readable note explaining why you are asking this question.
          --format <mode>   Output format: `elm` (default) or `json`.
          --color <mode>    ANSI terminal colors: `auto` (default), `always`, or `never` (honors `NO_COLOR`).
          --no-warnings     Hide warnings in `check` / `build` output.
          --timeout <ms>    Per-path Z3 timeout in milliseconds (default: 5000; `check` default: 2500).
          --rows <file>     With `data`, rows as CSV (with a header) or a JSON array.
          --sql <query>     With `data`, read rows from SQLite (with --connection).
          --rule <id>       With `fix`, only fixes for this rule.
          --apply           With `fix`, write the fixes to disk.
          --max-tokens <n>  With `pack`, drop the least relevant parts until each pack fits; dropped parts are listed.
          --clause <ids>    With `check`, prove only the symbols that carry these clauses (comma-separated).
          --stats           With `check`, add timing and proof-cache counts (not byte-stable).
          --z3 <path>       Explicit path to z3 / z3.exe executable.
          --manifest <path> Clause manifest for `clauses` and `holes` (default: verifiable.clauses.json in the project directory, if present).
          --out <file>      Write the `clauses`, `holes`, `export` or `attest` JSON to a file instead of standard output. For `lock`: the lock file
                            (default: verifiable.lock.json in the project directory), written, or read with `--check`.
          --symbols <pat>   `lock`: only members whose documentation ID or display name matches (`*` is a wildcard; repeatable).
          --check           `lock`: compare the source with the lock and print a JSON report; exit 1 on any difference.
          --verbose         Include internal SSA trace steps in proof core output.
          --limit <n>       Most items per JSON page (default: 50, max: 1000).
          --cursor <c>      Continue from `page.nextCursor` of the previous JSON result.
          -h, --help        Show this help message.

        Environment Variables:
          VERIFIABLE_AGENT=1  Append machine-readable `<verifiable-*-result>{...}</verifiable-*-result>` JSON (disables ANSI colors).
          VERIFIABLE_Z3_PATH  Override Z3 executable discovery.
          VERIFIABLE_TOOLS_MIRROR  Download base for `tools install` (an https mirror or file:// folder).
          NO_COLOR            Disable ANSI colors when `--color auto` is active.

        Exit Codes (the same on every command; JSON `status` gives the same word):
          0  proved        Claim holds / check passed cleanly.
          1  refuted       Claim refuted / proof or rule errors reported.
          2  undecided     Solver returned unknown, and nothing was refuted.
          3  input_error   Usage, source compilation, or query expression error.
          4  tool_missing  Z3 executable could not be found.
        """;

    /// <summary>Every subcommand, in the order <c>describe</c> lists them.</summary>
    internal static readonly string[] KnownCommands = CommandCatalog.Commands.Select(c => c.Name).ToArray();

    /// <summary>The version this tool was built as (the package version), without the source revision.</summary>
    internal static string ToolVersion()
    {
        var assembly = typeof(Program).Assembly;
        var informational = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion;
        var version = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            : informational!;
        var plus = version.IndexOf('+');
        return plus >= 0 ? version.Substring(0, plus) : version;
    }

    /// <summary><c>`ask`, `check`, ..., and `mcp`</c>: every subcommand, for messages.</summary>
    internal static string CommandList(string conjunction) =>
        string.Join(", ", KnownCommands.Take(KnownCommands.Length - 1).Select(c => $"`{c}`")) +
        $", {conjunction} `{KnownCommands[KnownCommands.Length - 1]}`";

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
        // Same bytes on every platform (R12): lines end in \n, also on Windows.
        stdout.NewLine = "\n";
        stderr.NewLine = "\n";
        var agentMode = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT") == "1";
        var isRedirected = !ReferenceEquals(stdout, Console.Out) || Console.IsOutputRedirected;

        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            stdout.WriteLine(HelpText);
            return 0;
        }

        if (args.Contains("--version"))
        {
            stdout.WriteLine(ToolVersion());
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        if (!KnownCommands.Contains(command))
        {
            var rankedCmd = Verifiable.Analyzers.ElmSuggest.Rank(command, KnownCommands, maxResults: 2);
            var didYouMean = Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(rankedCmd);
            var cmdFix = didYouMean is not null
                ? $"{didYouMean} Supported subcommands are {CommandList("and")}."
                : $"Use {CommandList("or")} (run `verifiable-query --help`).";
            var errReport = new QueryReport(
                command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), "UNKNOWN COMMAND",
                $"Unknown subcommand `{args[0]}`.", Location.None,
                cmdFix);
            var wantsJson = Array.FindIndex(args, a => a == "--format") is var fi && fi >= 0 && fi + 1 < args.Length &&
                            args[fi + 1].Equals("json", StringComparison.OrdinalIgnoreCase);
            if (wantsJson) stdout.WriteLine(QueryFormatter.FormatReport(errReport, "json", agentMode, false));
            else stderr.WriteLine(QueryFormatter.FormatReport(errReport, "elm", agentMode, false));
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        if (command == "tools")
        {
            return RunTools(args, agentMode, stdout, stderr);
        }

        if (command == "mcp")
        {
            // Model Context Protocol over stdio: one JSON-RPC message per line in, one per line out.
            return McpServer.Run(Console.In, stdout);
        }

        if (command is "explain" or "describe")
        {
            var fmtAt = Array.LastIndexOf(args, "--format");
            var fmt = fmtAt >= 0 && fmtAt + 1 < args.Length ? args[fmtAt + 1] : "elm";
            var wantJson = fmt.Equals("json", StringComparison.OrdinalIgnoreCase);
            if (command == "describe")
            {
                stdout.WriteLine(wantJson ? CommandCatalog.DescribeJson(true)
                    : string.Join("\n", CommandCatalog.Commands.Select(c => $"{c.Name,-16} {c.Summary}  ({(c.Schema is null ? "MCP over stdio, no JSON result" : "schema " + AgentOutput.SchemaId(c.Schema))})")));
                return 0;
            }

            var ids = args.Skip(1).Where(a => !a.StartsWith("-", StringComparison.Ordinal) && !a.Equals(fmt, StringComparison.Ordinal)).ToList();
            var rules = RuleCatalog.All();
            var picked = ids.Count == 0 ? rules.ToList() : rules.Where(r => ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            var missing = ids.Where(id => !rules.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
            if (missing.Count > 0)
            {
                var ranked = Verifiable.Analyzers.ElmSuggest.Rank(missing[0].ToUpperInvariant(), rules.Select(r => r.Id).ToArray(), maxResults: 3);
                var eErr = new QueryReport(command, string.Empty, null, null, missing[0], QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "UNKNOWN RULE", $"There is no rule `{missing[0]}`.", Location.None,
                    Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(ranked) ?? "Run `verifiable-query explain` to list every rule.");
                WriteOutput(command, eErr, fmt, ElmColorMode.Never, agentMode, false, true, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }
            stdout.WriteLine(wantJson ? CommandCatalog.ExplainJson(picked, true)
                : string.Join("\n\n", picked.Select(r => $"{r.Id}  {r.Title}\n\nWhy: {r.Why}\n\nFix: {r.Fix}{(r.Bad is null ? string.Empty : $"\n\nBefore:\n{r.Bad}\n\nAfter:\n{r.Good}")}")));
            return 0;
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
        // Read --format first, so an error in an earlier option is still reported in the format asked for.
        var formatAt = Array.LastIndexOf(args, "--format");
        var format = formatAt >= 0 && formatAt + 1 < args.Length ? args[formatAt + 1] : "elm";
        var colorMode = ElmColorMode.Auto;
        var includeWarnings = true;
        var timeoutMs = NormalizeTimeoutMs(5000);
        string? z3Path = null;
        var verbose = false;
        var extraBuildArgs = new List<string>();
        var positionalBuildTarget = (string?)null;
        string? clauseFilter = null;
        int? maxTokens = null;
        string? ruleFilter = null;
        string? oldExport = null;
        string? newExport = null;
        string? manifestPath = null;
        string? rowsPath = null;
        string? sqlQuery = null;
        string? connection = null;
        var applyFixes = false;
        string? outPath = null;
        var timeoutGiven = false;
        int? rlimit = null;
        var stats = false;
        var profile = false;
        var limit = AgentOutput.DefaultLimit;
        var offset = 0;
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
                case "--symbol" when command != "one-answer":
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
                        timeoutGiven = true;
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
                case "--symbol" when command == "one-answer":
                    symbolPattern = NextVal();
                    break;
                case "--offset":
                    var offsetText = NextVal();
                    if (!int.TryParse(offsetText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out offset))
                    {
                        var offErr = new QueryReport(
                            command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                            Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                            $"`--offset` must be a whole number from 0, not `{offsetText}`.", Location.None,
                            "Example: --offset 50");
                        WriteOutput(command, offErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                        return ResolveExitCode(QueryOutcomeStatus.Error);
                    }
                    break;
                case "--verbose":
                case "-v":
                    verbose = true;
                    break;
                case "--clause":
                    clauseFilter = NextVal();
                    break;
                case "--rule":
                    ruleFilter = NextVal();
                    break;
                case "--old":
                    oldExport = NextVal();
                    break;
                case "--new":
                    newExport = NextVal();
                    break;
                case "--rows":
                    rowsPath = NextVal();
                    break;
                case "--sql":
                    sqlQuery = NextVal();
                    break;
                case "--connection":
                    connection = NextVal();
                    break;
                case "--apply":
                    applyFixes = true;
                    break;
                case "--max-tokens":
                    var mtText = NextVal();
                    if (!int.TryParse(mtText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mt) || mt < 1)
                    {
                        var mtErr = new QueryReport(command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                            Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                            $"`--max-tokens` must be a positive whole number, not `{mtText}`.", Location.None, "Example: --max-tokens 4000");
                        WriteOutput(command, mtErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                        return ResolveExitCode(QueryOutcomeStatus.Error);
                    }
                    maxTokens = mt;
                    break;
                case "--stats":
                    stats = true;
                    break;
                case "--profile":
                    profile = true;
                    break;
                case "--rlimit":
                    var rlText = NextVal();
                    if (!int.TryParse(rlText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedRl) || parsedRl < 0)
                    {
                        var rlErr = new QueryReport(command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                            Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                            $"`--rlimit` must be a whole number from 0, not `{rlText}`.", Location.None, "Example: --rlimit 15000000");
                        WriteOutput(command, rlErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                        return ResolveExitCode(QueryOutcomeStatus.Error);
                    }
                    rlimit = parsedRl;
                    break;
                case "--limit":
                    var limitText = NextVal();
                    if (!int.TryParse(limitText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out limit) ||
                        limit < 1 || limit > AgentOutput.MaxLimit)
                    {
                        var limErr = new QueryReport(
                            command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                            Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                            $"`--limit` must be a whole number from 1 to {AgentOutput.MaxLimit}, not `{limitText}`.", Location.None,
                            $"Example: --limit {AgentOutput.DefaultLimit}");
                        WriteOutput(command, limErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                        return ResolveExitCode(QueryOutcomeStatus.Error);
                    }
                    break;
                case "--cursor":
                    var cursorText = NextVal();
                    if (!AgentOutput.TryDecodeCursor(cursorText, out offset))
                    {
                        var curErr = new QueryReport(
                            command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                            Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                            $"`--cursor` value `{cursorText}` was not made by this tool.", Location.None,
                            "Pass the `page.nextCursor` value from the previous JSON result, unchanged.");
                        WriteOutput(command, curErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                        return ResolveExitCode(QueryOutcomeStatus.Error);
                    }
                    break;
                default:
                    if (command is "build" or "clauses" or "holes" or "lock" or "one-answer" or "export" or "attest" && !flag.StartsWith("-", StringComparison.Ordinal) && positionalBuildTarget is null)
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

        if (!format.Equals("json", StringComparison.OrdinalIgnoreCase) && !format.Equals("elm", StringComparison.OrdinalIgnoreCase))
        {
            var fErr = new QueryReport(
                command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), "INVALID OPTION VALUE",
                $"`--format` must be `json` or `elm`, not `{format}`.", Location.None,
                "Agents should pass `--format json`.");
            format = "elm";
            WriteOutput(command, fErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        var useColor = ElmAnsiRenderer.ShouldUseColor(colorMode, format, agentMode, isRedirected);

        if (command == "clauses")
        {
            return WithJsonErrors(command, format, stdout, stderr, err => RunClauses(project ?? positionalBuildTarget, files, manifestPath, outPath, stdout, err));
        }

        if (command == "holes")
        {
            return WithJsonErrors(command, format, stdout, stderr, err => RunClauses(project ?? positionalBuildTarget, files, manifestPath, outPath, stdout, err, holes: true));
        }

        if (command == "attest")
        {
            return RunAttest(project ?? positionalBuildTarget, outPath, z3Path, rlimit, stdout, stderr);
        }

        if (command == "lock")
        {
            return WithJsonErrors(command, format, stdout, stderr, err => RunLock(project ?? positionalBuildTarget, files, outPath, lockCheck, lockSymbols, stdout, err));
        }

        if (command == "one-answer")
        {
            return WithJsonErrors(command, format, stdout, stderr, err => RunOneAnswer(project ?? positionalBuildTarget, files, outPath, symbolPattern, z3Path, timeoutMs, stdout, err));
        }

        if (command == "impact")
        {
            return RunImpact(oldExport, newExport, project, files, useStdin ? (readStdin?.Invoke() ?? Console.In.ReadToEnd()) : null, z3Path,
                format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
        }

        if (command == "export")
        {
            return WithJsonErrors(command, format, stdout, stderr, err => RunExport(project ?? positionalBuildTarget, files, outPath, limit, offset, stdout, err));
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
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            var formattedBuild = ElmCheckEngine.FormatCheckReport(buildReport, format, agentMode, limit, offset);
            if (useColor) formattedBuild = ElmAnsiRenderer.Colorize(formattedBuild);
            var buildOutcome = (int)ElmCheckEngine.Classify(buildReport);
            if (buildExit != 0 && buildOutcome == 0) buildOutcome = (int)AgentOutcome.InputError;
            (buildOutcome == 0 || format.Equals("json", StringComparison.OrdinalIgnoreCase) ? stdout : stderr).WriteLine(formattedBuild);
            return buildOutcome;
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
            var formattedSarif = ElmCheckEngine.FormatCheckReport(sarifReport, format, agentMode, limit, offset);
            if (useColor) formattedSarif = ElmAnsiRenderer.Colorize(formattedSarif);
            var sarifExit = (int)ElmCheckEngine.Classify(sarifReport);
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

        if (command == "data")
        {
            string? dataError = null;
            List<DataRow>? rows = null;
            if (string.IsNullOrWhiteSpace(typeName)) dataError = "`data` needs `--type <TypeName>`: the constrained type or record the rows hold.";
            else if (rowsPath is null && sqlQuery is null) dataError = "`data` needs `--rows <file.csv|file.json>` or `--sql <query> --connection <sqlite connection string>`.";
            else
            {
                try
                {
                    rows = rowsPath is not null
                        ? (!File.Exists(rowsPath) ? throw new FileNotFoundException($"Rows file not found: `{rowsPath}`.")
                            : rowsPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? DataCheck.ReadJson(File.ReadAllText(rowsPath)) : DataCheck.ReadCsv(File.ReadAllText(rowsPath)))
                        : DataCheck.ReadSql(connection ?? throw new ArgumentException("`--sql` needs `--connection`."), sqlQuery!);
                }
                catch (Exception ex) when (ex is IOException or FormatException or System.Text.Json.JsonException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                {
                    dataError = ex.Message;
                }
            }

            System.Reflection.Assembly? assembly = null;
            if (dataError is null)
            {
                (assembly, dataError) = DataCheck.Load(loadResult.Compilation);
            }

            DataReport? dataReport = null;
            if (dataError is null)
            {
                try { dataReport = DataCheck.Check(assembly!, typeName!, rows!); }
                catch (ArgumentException ex) { dataError = ex.Message; }
            }

            if (dataError is not null)
            {
                var dErr = new QueryReport(command, string.Empty, null, null, typeName, QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "CANNOT CHECK DATA", dataError, Location.None,
                    "Example: verifiable-query data --project App.csproj --type Booking --rows bookings.csv --format json");
                WriteOutput(command, dErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            stdout.WriteLine(format.Equals("json", StringComparison.OrdinalIgnoreCase)
                ? DataCheck.ToJson(dataReport!, indented: true)
                : $"{dataReport!.FailedRows} of {dataReport.Rows} {dataReport.Type} rows fail." +
                  string.Concat(dataReport.Rules.Select(r => $"\n  {r.Count,6}  {r.Rule}{(r.Clause is null ? string.Empty : $" ({r.Clause})")}{(r.Reason is null ? string.Empty : $": {r.Reason}")}")));
            return dataReport!.FailedRows > 0 ? 1 : 0;
        }

        if (command == "fix")
        {
            IReadOnlyList<string>? fixScope = string.IsNullOrWhiteSpace(target)
                ? null
                : target!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToList();
            var fixes = applyFixes
                ? FixCommand.Apply(loadResult.Compilation, ruleFilter, fixScope)
                : FixCommand.Propose(loadResult.Compilation, ruleFilter, fixScope);
            stdout.WriteLine(format.Equals("json", StringComparison.OrdinalIgnoreCase)
                ? FixCommand.ToJson(fixes, applyFixes, indented: true, limit, offset)
                : $"{(applyFixes ? "Applied" : "Found")} {fixes.Count} {(fixes.Count == 1 ? "fix" : "fixes")}." +
                  string.Concat(fixes.Select(f => $"\n  {f.Rule} {f.File}:{f.Line}  {f.Title}")));
            return 0;
        }



        if (command == "pack")
        {
            List<IMethodSymbol> targets;
            if (!string.IsNullOrWhiteSpace(clauseFilter))
            {
                var wanted = clauseFilter!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
                targets = ContextPacks.ForClauses(loadResult.Compilation, wanted);
            }
            else if (!string.IsNullOrWhiteSpace(target))
            {
                targets = ContextPacks.Resolve(loadResult.Compilation,
                    target!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToList());
            }
            else targets = new List<IMethodSymbol>();

            if (targets.Count == 0)
            {
                var pErr = new QueryReport(command, string.Empty, null, null, target ?? clauseFilter, QueryOutcomeStatus.Error,
                    Array.Empty<MethodQueryResult>(), "NOTHING TO PACK",
                    "`pack` needs `--target <Type.Member>` or `--clause <id>`, naming at least one method.",
                    Location.None, "Run `verifiable-query list` to see what exists.");
                WriteOutput(command, pErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                return ResolveExitCode(QueryOutcomeStatus.Error);
            }

            var texts = ClauseScope.ManifestTexts(project, files, manifestPath);
            var packs = targets
                .Select(t => ContextPacks.Build(loadResult.Compilation, t, texts))
                .Select(p => maxTokens is int budget ? ContextPacks.Trim(p, budget, ContextPacks.RenderOne) : p)
                .OrderBy(p => p.Symbol, StringComparer.Ordinal).ThenBy(p => p.Line)
                .ToList();
            var packPage = AgentOutput.Slice(packs.Count, offset, limit);
            var packJson = AgentOutput.Write(indented: format.Equals("json", StringComparison.OrdinalIgnoreCase), w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", AgentOutput.SchemaId("pack"));
                w.WriteString("command", "pack");
                w.WriteString("status", AgentOutput.StatusWord(AgentOutcome.Proved));
                w.WriteNumber("exitCode", 0);
                if (maxTokens is int mtv) w.WriteNumber("maxTokens", mtv); else w.WriteNull("maxTokens");
                w.WriteStartArray("packs");
                for (var i = packPage.Offset; i < packPage.Offset + packPage.Count; i++) ContextPacks.Write(w, packs[i]);
                w.WriteEndArray();
                AgentOutput.WritePage(w, packPage, limit);
                w.WriteEndObject();
            });
            stdout.WriteLine(packJson);
            return 0;
        }




        if (command == "check")
        {
            IReadOnlyList<string>? scope = null;
            if (!string.IsNullOrWhiteSpace(clauseFilter))
            {
                var wanted = clauseFilter!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
                var symbols = ClauseScope.SymbolsFor(loadResult.Compilation, wanted);
                if (symbols.Count == 0)
                {
                    var clErr = new QueryReport(
                        command, string.Empty, null, null, clauseFilter, QueryOutcomeStatus.Error,
                        Array.Empty<MethodQueryResult>(), "UNKNOWN CLAUSE",
                        $"No contract, type alias or invariant carries clause `{clauseFilter}`.", Location.None,
                        "Run `verifiable-query clauses <project>` to see which clauses the code carries.");
                    WriteOutput(command, clErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                    return ResolveExitCode(QueryOutcomeStatus.Error);
                }
                target = string.IsNullOrWhiteSpace(target) ? string.Join(",", symbols) : target + "," + string.Join(",", symbols);
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                scope = target!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToList();
                var known = ElmCheckEngine.KnownSymbolNames(loadResult.Compilation);
                var unknown = scope.FirstOrDefault(t => !known.Contains(t));
                if (unknown is not null)
                {
                    var ranked = Verifiable.Analyzers.ElmSuggest.Rank(unknown, known.Where(k => k.Count(c => c == '.') <= 1).OrderBy(k => k, StringComparer.Ordinal).ToArray(), maxResults: 3);
                    var tErr = new QueryReport(
                        command, string.Empty, null, null, unknown, QueryOutcomeStatus.Error,
                        Array.Empty<MethodQueryResult>(), "UNKNOWN SYMBOL",
                        $"`--target {unknown}` names no type or member in these sources.", Location.None,
                        Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(ranked) ?? "Run `verifiable-query list` to see the names you can check.");
                    WriteOutput(command, tErr, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
                    return ResolveExitCode(QueryOutcomeStatus.Error);
                }
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var before = Verifiable.Analyzers.Smt.Z3SolverRunner.GetStats();
            var checkReport = ElmCheckEngine.CheckCompilation(
                loadResult.Compilation, loadResult.CompilationErrors, z3Path, includeWarnings,
                scope, timeoutGiven ? timeoutMs.Value : null, generatorDiagnostics: loadResult.GeneratorDiagnostics,
                additionalFiles: ClauseScope.AdditionalFiles(project, files, manifestPath),
                rlimit: rlimit, profile: profile);
            if (stats)
            {
                var after = Verifiable.Analyzers.Smt.Z3SolverRunner.GetStats();
                checkReport = checkReport with
                {
                    Stats = new CheckStats(
                        stopwatch.ElapsedMilliseconds,
                        after.Queries - before.Queries,
                        after.MemoryCacheHits - before.MemoryCacheHits,
                        after.DiskCacheHits - before.DiskCacheHits,
                        after.SolverRuns - before.SolverRuns),
                };
            }
            var formattedCheck = ElmCheckEngine.FormatCheckReport(checkReport, format, agentMode, limit, offset);
            if (useColor) formattedCheck = ElmAnsiRenderer.Colorize(formattedCheck);
            var checkExit = (int)ElmCheckEngine.Classify(checkReport);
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
            var invOut = QueryFormatter.FormatInventory(inv, format, agentMode, limit, offset);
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

    /// <summary>
    /// <c>tools status|install [name]</c>: the one front door to native tools (requirement R16).
    /// Exit codes follow the shared rules: 0 when every tool asked about is installed at its pinned
    /// version, 4 when one is missing, 3 for bad arguments or a failed install.
    /// </summary>
    private static int RunTools(string[] args, bool agentMode, TextWriter stdout, TextWriter stderr)
    {
        var format = "elm";
        string? sub = null, name = null, to = null, z3 = null;
        var force = false;
        string? usageError = null;

        for (var i = 1; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--format": format = Next() ?? "elm"; break;
                case "--to": to = Next(); break;
                case "--z3": z3 = Next(); break;
                case "--force": force = true; break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal)) usageError ??= $"Unrecognized option `{args[i]}`.";
                    else if (sub is null) sub = args[i];
                    else if (name is null) name = args[i];
                    else usageError ??= $"Unexpected argument `{args[i]}`.";
                    break;
            }
        }

        var json = format.Equals("json", StringComparison.OrdinalIgnoreCase);
        if (!json && !format.Equals("elm", StringComparison.OrdinalIgnoreCase)) usageError ??= $"`--format` must be `json` or `elm`, not `{format}`.";
        if (sub is not ("status" or "install")) usageError ??= sub is null ? "`tools` needs `status` or `install`." : $"Unknown `tools` subcommand `{sub}`.";

        var selected = new List<NativeTool>();
        if (name is null) selected.AddRange(NativeTools.All);
        else if (NativeTools.Find(name) is { } t) selected.Add(t);
        else usageError ??= $"Unknown tool `{name}`. Known tools: {string.Join(", ", NativeTools.All.Select(x => x.Name))}.";

        string Render(string cmd, AgentOutcome outcome, IReadOnlyList<ToolStatus> statuses, string? error, string? fix, bool? already)
        {
            var payload = NativeTools.ToJson(cmd, outcome, statuses, error, fix, already, indented: json);
            if (json) return payload;
            var sb = new System.Text.StringBuilder();
            if (error is not null) sb.AppendLine($"-- TOOLS {AgentOutput.StatusWord(outcome).ToUpperInvariant()} --").AppendLine().AppendLine(error);
            foreach (var st in statuses)
            {
                sb.AppendLine(st.Installed
                    ? $"{st.Tool.Name} {st.InstalledVersion ?? "(version unknown)"} ({NativeTools.LocationWord(st.Location)}){(st.VersionMatches ? string.Empty : $" — pinned version is {st.Tool.Version}")}"
                    : $"{st.Tool.Name} not installed — run `{NativeTools.InstallCommand(st.Tool)}`");
            }
            if (fix is not null) sb.AppendLine().Append("Fix: ").AppendLine(fix);
            if (agentMode) sb.Append("<verifiable-tools-result>").Append(NativeTools.ToJson(cmd, outcome, statuses, error, fix, already, indented: false)).Append("</verifiable-tools-result>");
            return sb.ToString().TrimEnd();
        }

        if (usageError is not null)
        {
            (json ? stdout : stderr).WriteLine(Render("tools", AgentOutcome.InputError, Array.Empty<ToolStatus>(), usageError,
                "Usage: verifiable-query tools status [name] | tools install [name] [--to <dir>] [--force]", null));
            return (int)AgentOutcome.InputError;
        }

        if (sub == "status")
        {
            var statuses = selected.Select(t => NativeTools.Locate(t, z3)).ToList();
            var missing = statuses.Where(st => !st.Installed).ToList();
            var outcome = missing.Count > 0 ? AgentOutcome.ToolMissing : AgentOutcome.Proved;
            var fix = missing.Count > 0 ? $"Run `{string.Join("` and `", missing.Select(m => NativeTools.InstallCommand(m.Tool)))}`." : null;
            var err = missing.Count > 0 ? $"Not installed: {string.Join(", ", missing.Select(m => m.Tool.Name))}." : null;
            (outcome == AgentOutcome.Proved || json ? stdout : stderr).WriteLine(Render("tools status", outcome, statuses, err, fix, null));
            return (int)outcome;
        }

        var results = new List<ToolStatus>();
        var allAlready = true;
        foreach (var tool in selected)
        {
            var r = NativeTools.Install(tool, to is null ? null : Path.Combine(to, selected.Count > 1 ? tool.Name : string.Empty), force: force);
            if (!r.Ok)
            {
                var failed = results.Append(r.Status ?? new ToolStatus(tool, ToolLocation.NotFound, null, null)).ToList();
                (json ? stdout : stderr).WriteLine(Render("tools install", AgentOutcome.InputError, failed, r.Error, r.Fix, false));
                return (int)AgentOutcome.InputError;
            }
            allAlready &= r.AlreadyInstalled;
            results.Add(r.Status!);
        }

        stdout.WriteLine(Render("tools install", AgentOutcome.Proved, results, null, null, allAlready));
        return (int)AgentOutcome.Proved;
    }

    /// <summary>
    /// <c>impact</c> (requirement R7): compare the export from before a change with the one after, or with
    /// the new sources, and sort each contract change by kind. With the sources, also list every proof that
    /// now fails with the changes it depends on. Exit 1 when a proof broke, 3 for bad input.
    /// </summary>
    private static int RunImpact(
        string? oldExport, string? newExport, string? project, IReadOnlyList<string> files, string? stdinSource, string? z3Path,
        string format, ElmColorMode colorMode, bool agentMode, bool verbose, bool isRedirected, TextWriter stdout, TextWriter stderr)
    {
        int Bad(string title, string message, string hint)
        {
            var err = new QueryReport("impact", string.Empty, null, null, null, QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), title, message, Location.None, hint);
            WriteOutput("impact", err, format, colorMode, agentMode, verbose, isRedirected, stdout, stderr);
            return ResolveExitCode(QueryOutcomeStatus.Error);
        }

        const string Example = "Example: verifiable-query impact --old before.export.json --project App.csproj --format json";
        if (oldExport is null) return Bad("BAD IMPACT INPUT", "`impact` needs `--old <export.json>`.", Example);
        if (newExport is null && project is null && files.Count == 0 && stdinSource is null)
            return Bad("BAD IMPACT INPUT", "`impact` needs `--new <export.json>` or the new sources (`--project`).", Example);
        foreach (var path in new[] { oldExport, newExport })
        {
            if (path is not null && !File.Exists(path)) return Bad("BAD IMPACT INPUT", $"Export file not found: `{path}`.", Example);
        }

        List<ExportEntry> before;
        List<ExportEntry>? after = null;
        try
        {
            before = ChangeImpact.Read(File.ReadAllText(oldExport));
            if (newExport is not null) after = ChangeImpact.Read(File.ReadAllText(newExport));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Bad("BAD IMPACT INPUT", $"Not a `verifiable-query export` document: {ex.Message}", Example);
        }

        if (after is not null)
        {
            stdout.WriteLine(ChangeImpact.ToJson(ChangeImpact.Compare(before, after, z3Path), null, indented: true));
            return 0;
        }

        var load = WorkspaceLoader.Load(project, files, stdinSource);
        if (load.Compilation is null || load.ErrorMessage is not null || load.CompilationErrors.Count > 0)
        {
            return Bad("FAILED TO LOAD SOURCES", load.ErrorMessage ?? "The new sources do not compile.", "Run `verifiable-query check` on the new sources first.");
        }

        var baseDir = project is not null
            ? (File.Exists(project) ? Path.GetDirectoryName(Path.GetFullPath(project))! : Path.GetFullPath(project))
            : Directory.GetCurrentDirectory();
        after = ChangeImpact.Read(ContractExport.Document(ContractExport.Collect(load.Compilation, baseDir), int.MaxValue, 0, null, baseDir));
        var changes = ChangeImpact.Compare(before, after, z3Path);
        var broken = ChangeImpact.Broken(load.Compilation, changes, z3Path, baseDir);
        stdout.WriteLine(ChangeImpact.ToJson(changes, broken, indented: true));
        return broken.Count > 0 ? 1 : 0;
    }

    /// <summary>
    /// Runs a command that reports input errors as plain text on standard error. With <c>--format json</c> such an
    /// error is printed as the same <c>query</c> error document the other commands use, so an agent always gets JSON.
    /// </summary>
    private static int WithJsonErrors(string command, string format, TextWriter stdout, TextWriter stderr, Func<TextWriter, int> run)
    {
        if (!format.Equals("json", StringComparison.OrdinalIgnoreCase)) return run(stderr);
        using var captured = new StringWriter { NewLine = "\n" };
        var exit = run(captured);
        var message = captured.ToString().Trim();
        if (message.Length == 0) return exit;
        if (exit == 3)
        {
            var report = new QueryReport(command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), "INPUT ERROR", message, Location.None,
                $"Check the arguments (run `verifiable-query {command} --help`).");
            stdout.WriteLine(QueryFormatter.FormatReport(report, "json", false, false));
        }
        else
        {
            stderr.Write(message + "\n");
        }
        return exit;
    }

    /// <summary><c>attest</c>: the attestation goes to <c>--out</c> or standard output; each problem is also listed on standard error.</summary>
    private static int RunAttest(string? target, string? outPath, string? z3Path, int? rlimit, TextWriter stdout, TextWriter stderr)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            target = Directory.GetCurrentDirectory();
        }

        var result = AttestCommand.Run(target!, z3Path, rlimit);
        if (outPath is not null)
        {
            File.WriteAllText(outPath, result.Json + "\n");
        }
        else
        {
            stdout.WriteLine(result.Json);
        }

        foreach (var problem in result.Problems)
        {
            stderr.WriteLine(problem);
        }

        return result.ExitCode;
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
        var oaOutcome = report.HasOpen ? AgentOutcome.Refuted : AgentOutcome.Proved;
        var oaJson = AgentOutput.Envelope("one-answer", "one-answer", oaOutcome, true, w =>
        {
            AgentOutput.RawOrNull(w, "procedures", report.Json);
        });
        if (outPath is not null)
        {
            File.WriteAllText(outPath, oaJson + "\n");
        }
        else
        {
            stdout.WriteLine(oaJson);
        }

        return (int)oaOutcome;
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

            var holeOutcome = report.HoleCount > 0 ? AgentOutcome.Refuted : AgentOutcome.Proved;
            var holeJson = AgentOutput.Envelope("holes", "holes", holeOutcome, true, w =>
            {
                w.WriteNumber("count", report.HoleCount);
                AgentOutput.RawOrNull(w, "holes", report.Json);
            });
            if (outPath is not null)
            {
                File.WriteAllText(outPath, holeJson + "\n");
            }
            else
            {
                stdout.WriteLine(holeJson);
            }

            return (int)holeOutcome;
        }

        var result = ClauseReport.Build(load.Compilation, baseDir, manifestPath);
        if (result.ErrorMessage is not null)
        {
            stderr.WriteLine(result.ErrorMessage);
            return 3;
        }

        // R12: the same envelope and outcome words as every other command (0 proved, 1 refuted).
        var outcome = result.HasErrors ? AgentOutcome.Refuted : AgentOutcome.Proved;
        string json;
        using (var report = System.Text.Json.JsonDocument.Parse(result.Json))
        {
            json = AgentOutput.Write(indented: true, w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", AgentOutput.SchemaId("clauses"));
                w.WriteString("command", "clauses");
                w.WriteString("status", AgentOutput.StatusWord(outcome));
                w.WriteNumber("exitCode", (int)outcome);
                foreach (var p in report.RootElement.EnumerateObject()) p.WriteTo(w);
                w.WriteEndObject();
            });
        }

        if (outPath is not null)
        {
            File.WriteAllText(outPath, json + "\n");
        }
        else
        {
            stdout.WriteLine(json);
        }

        return (int)outcome;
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
