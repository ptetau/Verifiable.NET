using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Verifiable.Query;

// The command line in three steps: Run picks the command, TryParseOptions fills a QueryOptions, and a handler per
// command does the work. The tables below say which handler a command gets, so a reader can see at a glance which
// commands load sources and which do not.
public static partial class Program
{
    private static readonly string[] ClausePositionalCommands =
        ["build", "clauses", "holes", "lock", "one-answer", "export", "attest"];

    /// <summary>Commands that read their own arguments, before (and instead of) the shared option parser.</summary>
    private static readonly Dictionary<string, Func<CliContext, string[], int>> ArgumentCommands = new(StringComparer.Ordinal)
    {
        ["tools"] = (ctx, args) => RunTools(args, ctx.AgentMode, ctx.Stdout, ctx.Stderr),
        // Model Context Protocol over stdio: one JSON-RPC message per line in, one per line out.
        ["mcp"] = (ctx, _) => McpServer.Run(Console.In, ctx.Stdout),
        ["explain"] = RunExplain,
        ["describe"] = RunExplain,
    };

    /// <summary>Commands that do not load C# sources through the shared loader.</summary>
    private static readonly Dictionary<string, Func<CliContext, QueryOptions, int>> StandaloneCommands = new(StringComparer.Ordinal)
    {
        ["clauses"] = (ctx, o) => RunClausesCommand(ctx, o, holes: false),
        ["holes"] = (ctx, o) => RunClausesCommand(ctx, o, holes: true),
        ["attest"] = (ctx, o) => RunAttest(o.ProjectOrPositional, o.OutPath, o.Z3Path, o.Rlimit, ctx.Stdout, ctx.Stderr),
        ["lock"] = (ctx, o) => WithJsonErrors(ctx.Command, o.Format, ctx.Stdout, ctx.Stderr,
            err => RunLock(o.ProjectOrPositional, o.Files, o.OutPath, o.LockCheck, o.LockSymbols, ctx.Stdout, err)),
        ["one-answer"] = (ctx, o) => WithJsonErrors(ctx.Command, o.Format, ctx.Stdout, ctx.Stderr,
            err => RunOneAnswer(o.ProjectOrPositional, o.Files, o.OutPath, o.SymbolPattern, o.Z3Path, o.TimeoutMs, ctx.Stdout, err)),
        ["impact"] = RunImpactCommand,
        ["export"] = (ctx, o) => WithJsonErrors(ctx.Command, o.Format, ctx.Stdout, ctx.Stderr,
            err => RunExport(o.ProjectOrPositional, o.Files, o.OutPath, o.Limit, o.Offset, ctx.Stdout, err)),
        ["build"] = RunBuild,
    };

    /// <summary>Commands that load the sources and run before the sources are required to compile.</summary>
    private static readonly Dictionary<string, Func<CliContext, QueryOptions, WorkspaceLoadResult, int>> SourceCommands = new(StringComparer.Ordinal)
    {
        ["data"] = RunData,
        ["fix"] = RunFix,
        ["pack"] = RunPack,
        ["check"] = RunCheck,
    };

    /// <summary>Commands that need sources that compile. <c>ask</c> is the fallback for any other command.</summary>
    private static readonly Dictionary<string, Func<CliContext, QueryOptions, CSharpCompilation, int>> CompiledCommands = new(StringComparer.Ordinal)
    {
        ["list"] = RunList,
        ["check-invariant"] = RunCheckInvariant,
    };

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

        var ctx = new CliContext(args[0].ToLowerInvariant(), agentMode, isRedirected, stdout, stderr, readStdin);
        if (!KnownCommands.Contains(ctx.Command)) return RunUnknownCommand(ctx, args);
        if (ArgumentCommands.TryGetValue(ctx.Command, out var argumentCommand)) return argumentCommand(ctx, args);
        if (!TryParseOptions(ctx, args, out var options, out var exitCode)) return exitCode;
        return Dispatch(ctx, options);
    }

    private static int Dispatch(CliContext ctx, QueryOptions o)
    {
        if (StandaloneCommands.TryGetValue(ctx.Command, out var standalone)) return standalone(ctx, o);
        if (ctx.Command == "check" && !string.IsNullOrWhiteSpace(o.SarifPath)) return RunCheckSarif(ctx, o);
        return RunWithSources(ctx, o);
    }

    private static int RunWithSources(CliContext ctx, QueryOptions o)
    {
        var load = WorkspaceLoader.Load(o.Project, o.Files, o.UseStdin ? ctx.ReadStdinText() : null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            return ErrorExit(ctx, o, "FAILED TO LOAD SOURCES", load.ErrorMessage ?? "Could not load C# sources.",
                "Check `--project`, `--file`, or `--stdin` arguments.",
                subject: o.Subject);
        }

        if (SourceCommands.TryGetValue(ctx.Command, out var sourceCommand)) return sourceCommand(ctx, o, load);

        if (load.CompilationErrors.Count > 0)
        {
            var rewritten = ElmCSharpDiagnosticRewriter.Rewrite(load.Compilation, load.CompilationErrors);
            return ErrorExit(ctx, o, rewritten.Title, rewritten.Message, rewritten.FixHint,
                subject: o.Subject,
                location: rewritten.Location);
        }

        return CompiledCommands.TryGetValue(ctx.Command, out var compiledCommand)
            ? compiledCommand(ctx, o, load.Compilation)
            : RunAsk(ctx, o, load.Compilation);
    }

    // ---- Errors ----------------------------------------------------------------------------------------------------

    /// <summary>Writes a report in the format, colour and verbosity parsed so far, and returns its exit code.</summary>
    private static int ReportExit(CliContext ctx, QueryOptions o, QueryReport report)
    {
        WriteOutput(ctx.Command, report, o.Format, o.ColorMode, ctx.AgentMode, o.Verbose, ctx.IsRedirected, ctx.Stdout, ctx.Stderr);
        return QueryPolicy.ResolveExitCode(report.Status);
    }

    /// <summary>The one place an error report is built: write it and return the error exit code (3).</summary>
    private static int ErrorExit(
        CliContext ctx,
        QueryOptions o,
        string title,
        string message,
        string fix,
        ReportSubject? subject = null,
        Location? location = null)
    {
        subject ??= ReportSubject.OfTarget(null);
        var report = new QueryReport(
            ctx.Command, subject.Claim, subject.Assume, subject.Because, subject.Target, QueryOutcomeStatus.Error,
            Array.Empty<MethodQueryResult>(), title, message, location ?? Location.None, fix);
        return ReportExit(ctx, o, report);
    }

    private static int InvalidOptionValue(CliContext ctx, QueryOptions o, string message, string fix) =>
        ErrorExit(ctx, o, "INVALID OPTION VALUE", message, fix);

    private static int RunUnknownCommand(CliContext ctx, string[] args)
    {
        var rankedCmd = Verifiable.Analyzers.ElmSuggest.Rank(ctx.Command, KnownCommands, maxResults: 2);
        var didYouMean = Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(rankedCmd);
        var cmdFix = didYouMean is not null
            ? $"{didYouMean} Supported subcommands are {CommandList("and")}."
            : $"Use {CommandList("or")} (run `verifiable-query --help`).";
        var errReport = new QueryReport(
            ctx.Command, string.Empty, null, null, null, QueryOutcomeStatus.Error,
            Array.Empty<MethodQueryResult>(), "UNKNOWN COMMAND",
            $"Unknown subcommand `{args[0]}`.", Location.None,
            cmdFix);
        // The first --format decides here (the option parser, which reads the last one, has not run yet).
        var formatAt = Array.FindIndex(args, a => a == "--format");
        var wantsJson = formatAt >= 0 && formatAt + 1 < args.Length && args[formatAt + 1].Equals("json", StringComparison.OrdinalIgnoreCase);
        if (wantsJson)
        {
            ctx.Stdout.WriteLine(QueryFormatter.FormatReport(errReport, "json", ctx.AgentMode, false));
        }
        else
        {
            ctx.Stderr.WriteLine(QueryFormatter.FormatReport(errReport, "elm", ctx.AgentMode, false));
        }

        return QueryPolicy.ResolveExitCode(QueryOutcomeStatus.Error);
    }

    // ---- Option parsing --------------------------------------------------------------------------------------------

    /// <summary>The value after the last <c>--format</c>, or <paramref name="fallback"/> when there is none.</summary>
    private static string ReadFormatArgument(string[] args, string fallback)
    {
        var at = Array.LastIndexOf(args, "--format");
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
    }

    /// <summary>
    /// Reads every option after the command name into a <see cref="QueryOptions"/>. On a bad option it writes the error
    /// and returns <see langword="false"/> with the exit code. <c>--format</c> is read first, so an error in an earlier option is
    /// still reported in the format asked for.
    /// </summary>
    private static bool TryParseOptions(CliContext ctx, string[] args, out QueryOptions options, out int exitCode)
    {
        options = new QueryOptions { Format = ReadFormatArgument(args, "elm") };
        exitCode = 0;
        var cursor = new ArgCursor(args);
        while (cursor.MoveNext())
        {
            if (cursor.Flag == "--" && ctx.Command == "build")
            {
                options.ExtraBuildArgs.AddRange(cursor.Rest());
                break;
            }

            if (ApplyOption(ctx, options, cursor) is int failed)
            {
                exitCode = failed;
                return false;
            }
        }

        if (options.IsJson || options.Format.Equals("elm", StringComparison.OrdinalIgnoreCase)) return true;
        var message = $"`--format` must be `json` or `elm`, not `{options.Format}`.";
        options.Format = "elm";
        exitCode = InvalidOptionValue(ctx, options, message, "Agents should pass `--format json`.");
        return false;
    }

    /// <summary>Applies the option the cursor is on. Returns the exit code when it is bad, or <see langword="null"/> when it is fine.</summary>
    private static int? ApplyOption(CliContext ctx, QueryOptions o, ArgCursor cursor)
    {
        var flag = cursor.Flag;
        switch (flag)
        {
            case "--project":
            case "-p":
                o.Project = cursor.NextValue();
                return null;
            case "--file":
            case "-f":
                if (cursor.NextValue() is { } file) o.Files.Add(file);
                return null;
            case "--target":
            case "--symbol" when ctx.Command != "one-answer":
            case "-t":
                o.Target = cursor.NextValue();
                return null;
            case "--assert":
            case "--expr":
                o.AssertExpr = cursor.NextValue();
                return null;
            case "--symbols" when ctx.Command == "lock":
                if (cursor.NextValue() is { } symbol) o.LockSymbols.Add(symbol);
                return null;
            case "--offset":
            case "--max-tokens":
            case "--rlimit":
            case "--limit":
            case "--cursor":
            case "--timeout":
                return ApplyNumericOption(ctx, o, flag, cursor.NextValue());
            case "--verbose":
            case "-v":
                o.Verbose = true;
                return null;
            default:
                return ApplyPlainOption(ctx, o, cursor);
        }
    }

    /// <summary>The options that take a free-form value or none, and a positional path.</summary>
    private static int? ApplyPlainOption(CliContext ctx, QueryOptions o, ArgCursor cursor)
    {
        var flag = cursor.Flag;
        switch (flag)
        {
            case "--stdin": o.UseStdin = true; return null;
            case "--sarif": o.SarifPath = cursor.NextValue(); return null;
            case "--all": o.All = true; return null;
            case "--type": o.TypeName = cursor.NextValue(); return null;
            case "--assume": o.AssumeExpr = cursor.NextValue(); return null;
            case "--because": o.Because = cursor.NextValue(); return null;
            case "--format": o.Format = cursor.NextValue() ?? "elm"; return null;
            case "--color": o.ColorMode = ElmAnsiRenderer.ParseColorMode(cursor.NextValue()); return null;
            case "--no-warnings": o.IncludeWarnings = false; return null;
            case "--z3": o.Z3Path = cursor.NextValue(); return null;
            case "--manifest": o.ManifestPath = cursor.NextValue(); return null;
            case "--out": o.OutPath = cursor.NextValue(); return null;
            case "--check" when ctx.Command == "lock": o.LockCheck = true; return null;
            case "--symbol" when ctx.Command == "one-answer": o.SymbolPattern = cursor.NextValue(); return null;
            case "--clause": o.ClauseFilter = cursor.NextValue(); return null;
            case "--rule": o.RuleFilter = cursor.NextValue(); return null;
            case "--old": o.OldExport = cursor.NextValue(); return null;
            case "--new": o.NewExport = cursor.NextValue(); return null;
            case "--rows": o.RowsPath = cursor.NextValue(); return null;
            case "--sql": o.SqlQuery = cursor.NextValue(); return null;
            case "--connection": o.Connection = cursor.NextValue(); return null;
            case "--apply": o.ApplyFixes = true; return null;
            case "--stats": o.Stats = true; return null;
            case "--profile": o.Profile = true; return null;
            default: return ApplyPositional(ctx, o, flag);
        }
    }

    private static int? ApplyPositional(CliContext ctx, QueryOptions o, string flag)
    {
        if (ClausePositionalCommands.Contains(ctx.Command) && !flag.StartsWith("-", StringComparison.Ordinal) && o.PositionalTarget is null)
        {
            o.PositionalTarget = flag;
            return null;
        }

        return ErrorExit(ctx, o, "UNKNOWN OPTION", $"Unrecognized option `{flag}`.", "Run `verifiable-query --help` to see supported options.",
            subject: o.Subject);
    }

    /// <summary>The options whose value is a number. <c>--timeout</c> ignores a value that is not a number.</summary>
    private static int? ApplyNumericOption(CliContext ctx, QueryOptions o, string flag, string? text)
    {
        switch (flag)
        {
            case "--timeout":
                if (int.TryParse(text, out var parsedTimeout))
                {
                    o.TimeoutMs = QueryPolicy.NormalizeTimeoutMs(parsedTimeout);
                    o.TimeoutGiven = true;
                }

                return null;
            case "--offset":
                if (!TryWholeNumber(text, 0, int.MaxValue, out var offset))
                    return InvalidOptionValue(ctx, o, $"`--offset` must be a whole number from 0, not `{text}`.", "Example: --offset 50");
                o.Offset = offset;
                return null;
            case "--max-tokens":
                if (!TryWholeNumber(text, 1, int.MaxValue, out var maxTokens))
                    return InvalidOptionValue(ctx, o, $"`--max-tokens` must be a positive whole number, not `{text}`.", "Example: --max-tokens 4000");
                o.MaxTokens = maxTokens;
                return null;
            case "--rlimit":
                if (!TryWholeNumber(text, 0, int.MaxValue, out var rlimit))
                    return InvalidOptionValue(ctx, o, $"`--rlimit` must be a whole number from 0, not `{text}`.", "Example: --rlimit 15000000");
                o.Rlimit = rlimit;
                return null;
            case "--limit":
                if (!TryWholeNumber(text, 1, AgentOutput.MaxLimit, out var limit))
                    return InvalidOptionValue(ctx, o, $"`--limit` must be a whole number from 1 to {AgentOutput.MaxLimit.ToString(CultureInfo.InvariantCulture)}, not `{text}`.", $"Example: --limit {AgentOutput.DefaultLimit.ToString(CultureInfo.InvariantCulture)}");
                o.Limit = limit;
                return null;
            default:
                if (!AgentOutput.TryDecodeCursor(text, out var cursorOffset))
                    return InvalidOptionValue(ctx, o, $"`--cursor` value `{text}` was not made by this tool.", "Pass the `page.nextCursor` value from the previous JSON result, unchanged.");
                o.Offset = cursorOffset;
                return null;
        }
    }

    /// <summary>An unsigned whole number (no sign, no spaces) within the bounds.</summary>
    private static bool TryWholeNumber(string? text, int min, int max, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    // ---- Commands that read their own arguments --------------------------------------------------------------------

    /// <summary><c>explain [rule...]</c> and <c>describe</c>: the rule documentation and the command catalogue.</summary>
    private static int RunExplain(CliContext ctx, string[] args)
    {
        var fmt = ReadFormatArgument(args, "elm");
        var wantJson = fmt.Equals("json", StringComparison.OrdinalIgnoreCase);
        if (ctx.Command == "describe")
        {
            ctx.Stdout.WriteLine(wantJson ? CommandCatalog.DescribeJson(true)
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
            var eErr = new QueryReport(ctx.Command, string.Empty, null, null, missing[0], QueryOutcomeStatus.Error,
                Array.Empty<MethodQueryResult>(), "UNKNOWN RULE", $"There is no rule `{missing[0]}`.", Location.None,
                Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(ranked) ?? "Run `verifiable-query explain` to list every rule.");
            WriteOutput(ctx.Command, eErr, fmt, ElmColorMode.Never, ctx.AgentMode, false, true, ctx.Stdout, ctx.Stderr);
            return QueryPolicy.ResolveExitCode(QueryOutcomeStatus.Error);
        }

        ctx.Stdout.WriteLine(wantJson ? CommandCatalog.ExplainJson(picked, true)
            : string.Join("\n\n", picked.Select(r => $"{r.Id}  {r.Title}\n\nWhy: {r.Why}\n\nFix: {r.Fix}{(r.Bad is null ? string.Empty : $"\n\nBefore:\n{r.Bad}\n\nAfter:\n{r.Good}")}")));
        return 0;
    }

    // ---- Commands that do not load sources through the shared loader ----------------------------------------------

    private static int RunClausesCommand(CliContext ctx, QueryOptions o, bool holes) =>
        WithJsonErrors(ctx.Command, o.Format, ctx.Stdout, ctx.Stderr,
            err => RunClauses(o.ProjectOrPositional, o.Files, o.ManifestPath, o.OutPath, ctx.Stdout, err, holes));

    private static int RunImpactCommand(CliContext ctx, QueryOptions o) =>
        RunImpact(o.OldExport, o.NewExport, o.Project, o.Files, o.UseStdin ? ctx.ReadStdinText() : null, o.Z3Path,
            o.Format, o.ColorMode, ctx.AgentMode, o.Verbose, ctx.IsRedirected, ctx.Stdout, ctx.Stderr);

    private static int RunBuild(CliContext ctx, QueryOptions o)
    {
        var buildTarget = o.ProjectOrPositional;
        if (string.IsNullOrWhiteSpace(buildTarget))
        {
            return ErrorExit(ctx, o, "MISSING BUILD TARGET", "`build` requires a `.csproj` or `.sln` path.",
                "Example: verifiable-query build MyProject.csproj");
        }

        var (buildExit, buildReport, buildError) = ElmCheckEngine.RunDotnetBuild(buildTarget!, o.ExtraBuildArgs, o.IncludeWarnings);
        if (buildError is not null && buildReport.Diagnostics.Count == 0)
        {
            return ErrorExit(ctx, o, "BUILD FAILED", buildError,
                "Review the build output above and fix the project configuration or compilation error.", subject: ReportSubject.OfTarget(buildTarget));
        }

        var buildOutcome = (int)ElmCheckEngine.Classify(buildReport);
        if (buildExit != 0 && buildOutcome == 0) buildOutcome = (int)AgentOutcome.InputError;
        return EmitCheckReport(ctx, o, buildReport, buildOutcome);
    }

    /// <summary>
    /// Writes a check report as the user asked (colour, paging) to standard output when it passed or the format is
    /// JSON, otherwise to standard error, and returns <paramref name="exitCode"/>.
    /// </summary>
    private static int EmitCheckReport(CliContext ctx, QueryOptions o, CheckReport report, int exitCode)
    {
        var formatted = ElmCheckEngine.FormatCheckReport(report, o.Format, ctx.AgentMode, o.Limit, o.Offset);
        if (ElmAnsiRenderer.ShouldUseColor(o.ColorMode, o.Format, ctx.AgentMode, ctx.IsRedirected)) formatted = ElmAnsiRenderer.Colorize(formatted);
        (exitCode == 0 || o.IsJson ? ctx.Stdout : ctx.Stderr).WriteLine(formatted);
        return exitCode;
    }

    private static int RunCheckSarif(CliContext ctx, QueryOptions o)
    {
        var sarifPath = o.SarifPath!;
        if (!File.Exists(sarifPath))
        {
            return ErrorExit(ctx, o, "SARIF FILE NOT FOUND", $"SARIF file not found: `{sarifPath}`.",
                "Generate one with `dotnet build MyProject.csproj -p:ErrorLog=build.sarif,version=2.1`.");
        }

        CSharpCompilation? optionalComp = null;
        if (!string.IsNullOrWhiteSpace(o.Project) || o.Files.Count > 0 || o.UseStdin)
        {
            var stdinOpt = o.UseStdin ? ctx.ReadStdinText() : null;
            optionalComp = WorkspaceLoader.Load(o.Project, o.Files, stdinOpt).Compilation;
        }

        var sarifReport = ElmSarifPresenter.PresentSarif(File.ReadAllText(sarifPath), optionalComp, o.IncludeWarnings);
        return EmitCheckReport(ctx, o, sarifReport, (int)ElmCheckEngine.Classify(sarifReport));
    }

    // ---- Commands that load sources, before they are required to compile -------------------------------------------

    private static string[] SplitSymbols(string text) =>
        text.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToArray();

    /// <summary><c>data</c>: check rows from a file or a SQL query against a type's rules; exit 1 when any row fails.</summary>
    private static int RunData(CliContext ctx, QueryOptions o, WorkspaceLoadResult load)
    {
        var (rows, dataError) = ReadDataRows(o);
        System.Reflection.Assembly? assembly = null;
        if (dataError is null)
        {
            (assembly, dataError) = DataCheck.Load(load.Compilation!);
        }

        DataReport? dataReport = null;
        if (dataError is null)
        {
            try { dataReport = DataCheck.Check(assembly!, o.TypeName!, rows!); }
            catch (ArgumentException ex) { dataError = ex.Message; }
        }

        if (dataError is not null)
        {
            return ErrorExit(ctx, o, "CANNOT CHECK DATA", dataError,
                "Example: verifiable-query data --project App.csproj --type Booking --rows bookings.csv --format json",
                subject: ReportSubject.OfTarget(o.TypeName));
        }

        ctx.Stdout.WriteLine(o.IsJson
            ? DataCheck.ToJson(dataReport!, indented: true)
            : $"{dataReport!.FailedRows} of {dataReport.Rows} {dataReport.Type} rows fail." +
              string.Concat(dataReport.Rules.Select(r => $"\n  {r.Count.ToString(CultureInfo.InvariantCulture),6}  {r.Rule}{(r.Clause is null ? string.Empty : $" ({r.Clause})")}{(r.Reason is null ? string.Empty : $": {r.Reason}")}")));
        return dataReport!.FailedRows > 0 ? 1 : 0;
    }

    /// <summary>The rows <c>data</c> checks, or the reason they could not be read.</summary>
    private static (List<DataRow>? Rows, string? Error) ReadDataRows(QueryOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.TypeName))
            return (null, "`data` needs `--type <TypeName>`: the constrained type or record the rows hold.");
        if (o.RowsPath is null && o.SqlQuery is null)
            return (null, "`data` needs `--rows <file.csv|file.json>` or `--sql <query> --connection <sqlite connection string>`.");
        try
        {
            return (o.RowsPath is not null ? ReadRowsFile(o.RowsPath) : DataCheck.ReadSql(o.Connection ?? throw new ArgumentException("`--sql` needs `--connection`."), o.SqlQuery!), null);
        }
        catch (Exception ex) when (ex is IOException or FormatException or System.Text.Json.JsonException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }

    private static List<DataRow> ReadRowsFile(string rowsPath)
    {
        if (!File.Exists(rowsPath)) throw new FileNotFoundException($"Rows file not found: `{rowsPath}`.");
        var text = File.ReadAllText(rowsPath);
        return rowsPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? DataCheck.ReadJson(text) : DataCheck.ReadCsv(text);
    }

    private static int RunFix(CliContext ctx, QueryOptions o, WorkspaceLoadResult load)
    {
        IReadOnlyList<string>? fixScope = string.IsNullOrWhiteSpace(o.Target) ? null : SplitSymbols(o.Target!);
        var ofProject = !string.IsNullOrWhiteSpace(o.Project);
        var fixes = o.ApplyFixes
            ? FixCommand.Apply(load.Compilation!, o.RuleFilter, fixScope, ofProject)
            : FixCommand.Propose(load.Compilation!, o.RuleFilter, fixScope, ofProject);
        ctx.Stdout.WriteLine(o.IsJson
            ? FixCommand.ToJson(fixes, o.ApplyFixes, indented: true, o.Limit, o.Offset)
            : $"{(o.ApplyFixes ? "Applied" : "Found")} {fixes.Count} {(fixes.Count == 1 ? "fix" : "fixes")}." +
              string.Concat(fixes.Select(f => $"\n  {f.Rule} {f.File}:{f.Line}  {f.Title}" + (f.Note is null ? "" : $"\n    {f.Note}"))));
        return 0;
    }

    private static int RunPack(CliContext ctx, QueryOptions o, WorkspaceLoadResult load)
    {
        var compilation = load.Compilation!;
        List<IMethodSymbol> targets;
        if (!string.IsNullOrWhiteSpace(o.ClauseFilter)) targets = ContextPacks.ForClauses(compilation, SplitSymbols(o.ClauseFilter!).ToList());
        else if (!string.IsNullOrWhiteSpace(o.Target)) targets = ContextPacks.Resolve(compilation, SplitSymbols(o.Target!).ToList());
        else targets = [];

        if (targets.Count == 0)
        {
            return ErrorExit(ctx, o, "NOTHING TO PACK",
                "`pack` needs `--target <Type.Member>` or `--clause <id>`, naming at least one method.",
                "Run `verifiable-query list` to see what exists.", subject: ReportSubject.OfTarget(o.Target ?? o.ClauseFilter));
        }

        var texts = ClauseScope.ManifestTexts(o.Project, o.Files, o.ManifestPath);
        var maxTokens = o.MaxTokens;
        var packs = targets
            .Select(t => ContextPacks.Build(compilation, t, texts))
            .Select(p => maxTokens is int budget ? ContextPacks.Trim(p, budget, ContextPacks.RenderOne) : p)
            .OrderBy(p => p.Symbol, StringComparer.Ordinal).ThenBy(p => p.Line)
            .ToList();
        var packPage = AgentOutput.Slice(packs.Count, o.Offset, o.Limit);
        var packJson = AgentOutput.Write(indented: o.IsJson, w =>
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
            AgentOutput.WritePage(w, packPage, o.Limit);
            w.WriteEndObject();
        });
        ctx.Stdout.WriteLine(packJson);
        return 0;
    }

    /// <summary><c>check</c>: prove every contract in the sources, or those in the scope given by <c>--target</c> and <c>--clause</c>.</summary>
    private static int RunCheck(CliContext ctx, QueryOptions o, WorkspaceLoadResult load)
    {
        var compilation = load.Compilation!;
        if (ResolveCheckScope(ctx, o, compilation, out var scope) is int scopeError) return scopeError;

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var before = Verifiable.Analyzers.Smt.Z3SolverRunner.GetStats();
        var checkReport = ElmCheckEngine.CheckCompilation(
            compilation, load.CompilationErrors, o.Z3Path, o.IncludeWarnings,
            scope, o.TimeoutGiven ? o.TimeoutMs.Value : null, generatorDiagnostics: load.GeneratorDiagnostics,
            additionalFiles: ClauseScope.AdditionalFiles(o.Project, o.Files, o.ManifestPath),
            rlimit: o.Rlimit, profile: o.Profile, buildProperties: AttestCommand.InboundBoundaryOf(o.Project));
        if (o.Stats)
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

        return EmitCheckReport(ctx, o, checkReport, (int)ElmCheckEngine.Classify(checkReport));
    }

    /// <summary>
    /// Turns <c>--clause</c> and <c>--target</c> into the list of symbols to check. Returns the exit code when a clause or a
    /// symbol is unknown (the error is already written), or <see langword="null"/> with <paramref name="scope"/> set.
    /// </summary>
    private static int? ResolveCheckScope(CliContext ctx, QueryOptions o, CSharpCompilation compilation, out IReadOnlyList<string>? scope)
    {
        scope = null;
        var target = o.Target;
        if (!string.IsNullOrWhiteSpace(o.ClauseFilter))
        {
            var symbols = ClauseScope.SymbolsFor(compilation, SplitSymbols(o.ClauseFilter!).ToList());
            if (symbols.Count == 0)
            {
                return ErrorExit(ctx, o, "UNKNOWN CLAUSE", $"No contract, type alias or invariant carries clause `{o.ClauseFilter}`.",
                    "Run `verifiable-query clauses <project>` to see which clauses the code carries.", subject: ReportSubject.OfTarget(o.ClauseFilter));
            }

            target = string.IsNullOrWhiteSpace(target) ? string.Join(",", symbols) : target + "," + string.Join(",", symbols);
        }

        if (string.IsNullOrWhiteSpace(target)) return null;
        scope = SplitSymbols(target!);
        var known = ElmCheckEngine.KnownSymbolNames(compilation);
        var unknown = scope.FirstOrDefault(t => !known.Contains(t));
        if (unknown is null) return null;
        var ranked = Verifiable.Analyzers.ElmSuggest.Rank(unknown, known.Where(k => k.Count(c => c == '.') <= 1).OrderBy(k => k, StringComparer.Ordinal).ToArray(), maxResults: 3);
        return ErrorExit(ctx, o, "UNKNOWN SYMBOL", $"`--target {unknown}` names no type or member in these sources.",
            Verifiable.Analyzers.ElmSuggest.FormatDidYouMean(ranked) ?? "Run `verifiable-query list` to see the names you can check.",
            subject: ReportSubject.OfTarget(unknown));
    }

    // ---- Commands that need sources that compile -------------------------------------------------------------------

    private static int RunList(CliContext ctx, QueryOptions o, CSharpCompilation compilation)
    {
        var inv = QueryEngine.ListSymbols(compilation);
        var invOut = QueryFormatter.FormatInventory(inv, o.Format, ctx.AgentMode, o.Limit, o.Offset);
        if (ElmAnsiRenderer.ShouldUseColor(o.ColorMode, o.Format, ctx.AgentMode, ctx.IsRedirected)) invOut = ElmAnsiRenderer.Colorize(invOut);
        ctx.Stdout.WriteLine(invOut);
        return 0;
    }

    private static int RunCheckInvariant(CliContext ctx, QueryOptions o, CSharpCompilation compilation)
    {
        if (string.IsNullOrWhiteSpace(o.TypeName) || string.IsNullOrWhiteSpace(o.AssertExpr))
        {
            return ErrorExit(ctx, o, "MISSING REQUIRED ARGUMENTS", "`check-invariant` requires `--type <TypeName>` and `--expr <lambda>`.",
                "Example: verifiable-query check-invariant --project App.csproj --type LedgerState --expr \"s => s.TotalDebits == s.TotalCredits\"",
                subject: new ReportSubject(o.AssertExpr ?? string.Empty, o.AssumeExpr, o.Because, o.TypeName));
        }

        var report = QueryEngine.CheckInvariant(compilation, o.TypeName!, o.AssertExpr!, o.AssumeExpr, o.Because, o.Z3Path, o.TimeoutMs);
        return ReportExit(ctx, o, report);
    }

    private static int RunAsk(CliContext ctx, QueryOptions o, CSharpCompilation compilation)
    {
        if (string.IsNullOrWhiteSpace(o.AssertExpr))
        {
            return ErrorExit(ctx, o, "MISSING QUERY CLAIM", "`ask` requires `--assert <expr>` (or `--expr <expr>`).",
                "Example: verifiable-query ask --project App.csproj --target LedgerEngine.PostTransfer --assert \"result.State.TotalDebits == result.State.TotalCredits\"",
                subject: new ReportSubject(string.Empty, o.AssumeExpr, o.Because, o.Target));
        }

        var askReport = QueryEngine.Ask(compilation, o.Target, o.All, o.AssertExpr!, o.AssumeExpr, o.Because, o.Z3Path, o.TimeoutMs);
        return ReportExit(ctx, o, askReport);
    }
}
