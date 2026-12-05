using System;
using System.Collections.Generic;
using System.Linq;

namespace Verifiable.Query;

internal sealed record OptionInfo(string Flag, string? Value, string Description);

/// <summary>A command <c>describe</c> lists. <paramref name="Schema"/> is null for <c>mcp</c>, which speaks JSON-RPC, not one JSON result.</summary>
internal sealed record CommandInfo(string Name, string Summary, string? Schema, IReadOnlyList<string> Options);

/// <summary>
/// What <c>describe</c> lists (requirement R15): every command, its options and its output schema.
/// </summary>
internal static class CommandCatalog
{
    public static readonly IReadOnlyList<OptionInfo> Options =
    [
        new("--project", "<path>", "A .csproj file or a directory of C# sources."),
        new("--file", "<path>", "A standalone .cs file; may be repeated."),
        new("--stdin", null, "Read C# source from standard input."),
        new("--format", "json|elm", "Output format; agents use json."),
        new("--limit", "<n>", "Most items per JSON page (default 50, max 1000)."),
        new("--cursor", "<c>", "Continue from page.nextCursor of the previous result."),
        new("--offset", "<n>", "Start the JSON page at this item (an alternative to --cursor)."),
        new("--target", "<symbols>", "Type or Type.Member names, comma-separated (alias --symbol)."),
        new("--clause", "<ids>", "Spec clause IDs, comma-separated."),
        new("--out", "<file>", "Where to write a report file."),
        new("--manifest", "<path>", "The clause manifest (default: verifiable.clauses.json beside the project)."),
        new("--assert", "<expr>", "A boolean C# claim (alias --expr)."),
        new("--assume", "<expr>", "An extra assumption for the claim."),
        new("--because", "<text>", "Why the question is asked."),
        new("--type", "<name>", "The domain type for check-invariant."),
        new("--all", null, "Ask about every [Verifiable] method."),
        new("--timeout", "<ms>", "Per-obligation solver wall-clock timeout."),
        new("--rlimit", "<n>", "Deterministic per-obligation Z3 resource limit."),
        new("--stats", null, "Add timing and proof-cache counts (not byte-stable)."),
        new("--profile", null, "Add per-obligation Z3 rlimit counts and cache sources."),
        new("--max-tokens", "<n>", "Trim each pack to about this many tokens."),
        new("--rule", "<id>", "Only this rule."),
        new("--rows", "<file>", "data: rows as CSV with a header, or a JSON array."),
        new("--sql", "<query>", "data: a SQLite query that returns the rows."),
        new("--connection", "<cs>", "data: the SQLite connection string."),
        new("--old", "<file>", "impact: the export from before the change."),
        new("--new", "<file>", "impact: the export from after the change."),
        new("--symbols", "<pattern>", "lock: only members whose documentation ID or display name matches (`*` is a wildcard; repeatable)."),
        new("--symbol", "<pattern>", "one-answer: only procedures whose name matches a substring or a `*` glob."),
        new("--check", null, "lock: compare the source with the lock and report differences instead of writing."),
        new("--apply", null, "Write the fixes to disk."),
        new("--sarif", "<file>", "Present a SARIF 2.1 log from dotnet build."),
        new("--no-warnings", null, "Hide warnings."),
        new("--z3", "<path>", "An explicit Z3 executable."),
        new("--color", "auto|always|never", "ANSI colour for people; never under VERIFIABLE_AGENT=1."),
        new("--verbose", null, "Include internal SSA trace steps."),
        new("--to", "<dir>", "tools install: where to install."),
        new("--force", null, "tools install: reinstall even if present."),
    ];

    public static readonly IReadOnlyList<CommandInfo> Commands =
    [
        new("ask", "Prove or refute a boolean claim about a method's result.", "query", ["--project", "--file", "--stdin", "--target", "--all", "--assert", "--assume", "--because", "--timeout", "--z3", "--format", "--verbose"]),
        new("check-invariant", "Check an invariant across every method that produces a type.", "query", ["--project", "--file", "--stdin", "--type", "--assert", "--assume", "--because", "--timeout", "--z3", "--format"]),
        new("check", "Compile, run every analyzer and prove with Z3, in-process.", "check", ["--project", "--file", "--stdin", "--sarif", "--target", "--clause", "--timeout", "--rlimit", "--stats", "--profile", "--z3", "--no-warnings", "--format", "--limit", "--cursor", "--color"]),
        new("build", "Run dotnet build and present its diagnostics.", "check", ["--project", "--no-warnings", "--format", "--limit", "--cursor", "--color"]),
        new("list", "List queryable methods, invariants and constrained types.", "list", ["--project", "--file", "--stdin", "--format", "--limit", "--cursor"]),
        new("clauses", "Map spec clause IDs to the contracts, types and [Clause] records that carry them (R1), and report gaps. Contracts marked `Spec.Technical` are listed separately as technical.", "clauses", ["--project", "--manifest", "--out"]),
        new("holes", "List every Spec.Hole: the work list of unwritten bodies (R4). Refuted while any remain.", "holes", ["--project", "--file", "--manifest", "--out"]),
        new("lock", "Write verifiable.lock.json, or with --check report contracts that changed since it was written (R3).", "lock", ["--project", "--file", "--out", "--symbols", "--check"]),
        new("attest", "Verify with every check forced on, whatever the build's own settings, and write a deterministic attestation; refuted on any suppression, hole, lock change, uncovered clause or unproved obligation.", "attest", ["--project", "--out", "--z3", "--rlimit"]),
        new("one-answer", "Report whether each procedure's contract fixes one answer (R5).", "one-answer", ["--project", "--file", "--out", "--symbol", "--timeout", "--z3"]),
        new("export", "Every contract, type rule and invariant as JSON expression trees (R2).", "export", ["--project", "--file", "--out", "--limit", "--offset", "--cursor"]),
        new("impact", "Compare two contract exports and list the proofs each change breaks.", "impact", ["--old", "--new", "--project", "--file", "--z3", "--format"]),
        new("pack", "Everything an agent needs to work on one method.", "pack", ["--project", "--file", "--stdin", "--target", "--clause", "--max-tokens", "--format", "--limit", "--cursor"]),
        new("data", "Check existing rows against the current rules.", "data", ["--project", "--file", "--type", "--rows", "--sql", "--connection", "--format"]),
        new("fix", "Run the code fixes and return them as text edits.", "fix", ["--project", "--file", "--stdin", "--rule", "--target", "--apply", "--format", "--limit", "--cursor"]),
        new("explain", "Explain a rule: why it exists, how to fix it, and an example.", "explain", ["--format"]),
        new("describe", "List every command, its options and its output schema.", "describe", ["--format"]),
        new("tools", "Show or install the pinned native tools.", "tools", ["--to", "--force", "--z3", "--format"]),
        new("mcp", "Serve the other commands (all but build) as Model Context Protocol tools over stdio (JSON-RPC 2.0); each call returns the same JSON as --format json.", null, []),
    ];

    public static string DescribeJson(bool indented) => AgentOutput.Write(indented, w =>
    {
        var byFlag = Options.ToDictionary(o => o.Flag, StringComparer.Ordinal);
        w.WriteStartObject();
        w.WriteString("schema", AgentOutput.SchemaId("describe"));
        w.WriteString("command", "describe");
        w.WriteString("status", AgentOutput.StatusWord(AgentOutcome.Proved));
        w.WriteNumber("exitCode", 0);
        w.WriteStartObject("exitCodes");
        foreach (var o in Enum.GetValues<AgentOutcome>()) w.WriteString(((int)o).ToString(System.Globalization.CultureInfo.InvariantCulture), AgentOutput.StatusWord(o));
        w.WriteEndObject();
        w.WriteStartArray("commands");
        foreach (var c in Commands)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteString("summary", c.Summary);
            AgentOutput.StringOrNull(w, "outputSchema", c.Schema is null ? null : AgentOutput.SchemaId(c.Schema));
            AgentOutput.StringOrNull(w, "schemaFile", c.Schema is null ? null : $"schemas/{c.Schema}.v1.schema.json");
            w.WriteStartArray("options");
            foreach (var flag in c.Options)
            {
                var o = byFlag[flag];
                w.WriteStartObject();
                w.WriteString("flag", o.Flag);
                AgentOutput.StringOrNull(w, "value", o.Value);
                w.WriteString("description", o.Description);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string ExplainJson(IReadOnlyList<RuleInfo> rules, bool indented) => AgentOutput.Write(indented, w =>
    {
        w.WriteStartObject();
        w.WriteString("schema", AgentOutput.SchemaId("explain"));
        w.WriteString("command", "explain");
        w.WriteString("status", AgentOutput.StatusWord(AgentOutcome.Proved));
        w.WriteNumber("exitCode", 0);
        w.WriteStartArray("rules");
        foreach (var r in rules)
        {
            w.WriteStartObject();
            w.WriteString("id", r.Id);
            w.WriteString("title", r.Title);
            w.WriteString("category", r.Category);
            w.WriteString("severity", r.Severity.ToLowerInvariant());
            w.WriteString("why", r.Why);
            w.WriteString("fix", r.Fix);
            if (r.Bad is null && r.Good is null) w.WriteNull("example");
            else
            {
                w.WriteStartObject("example");
                AgentOutput.StringOrNull(w, "before", r.Bad);
                AgentOutput.StringOrNull(w, "after", r.Good);
                w.WriteEndObject();
            }
            w.WriteStartArray("codeFixes");
            foreach (var f in r.CodeFixes) w.WriteStringValue(f);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });
}
