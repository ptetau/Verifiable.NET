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
public static partial class Program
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
