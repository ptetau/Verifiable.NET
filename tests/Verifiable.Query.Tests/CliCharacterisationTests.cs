using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Characterisation tests for <c>Program.Run</c> (issue #297): every command's success and error paths, unknown and
/// missing options, bad option values and exit codes, pinned byte for byte in <c>CliCharacterisation.golden.txt</c>.
/// The golden file records the exit code, stdout and stderr of each invocation, with the temp directory shown as
/// <c>&lt;DIR&gt;</c>. A refactor of <c>Program.Run</c> must leave it unchanged. To regenerate it on purpose, set
/// <c>VQ_UPDATE_GOLDEN=1</c> and review the diff.
/// </summary>
[Collection("CurrentDirectory")]
public sealed partial class CliCharacterisationTests
{
    private const string Calc = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Calc
        {
            public static int Twice(int x)
            {
                Spec.Requires(x > 0 && x < 1000, "Small and positive.");
                return x * 2;
            }

            public static int Half(int x)
            {
                Spec.Requires(x > 0, "Positive.");
                return x / 2;
            }
        }

        public sealed record Counter(int Count)
        {
            [Verifiable]
            public static Counter Make(int count)
            {
                Spec.Requires(count >= 0, "Not negative.");
                return new Counter(count);
            }

            [Invariant("The count is not negative.", Clause = "C9")]
            public bool NonNegative => Count >= 0;
        }
        """;

    private const string Domain = """
        using Verifiable.Contracts;

        [TypeAlias<int>("Stays are 1 to 30 nights.", Clause = "C1")]
        public readonly partial record struct Nights
        {
            public static bool IsValid(int value) => value >= 1 && value <= 30;
        }

        public sealed record Booking(int Start, int End, Nights Nights)
        {
            [Invariant("A booking ends after it starts.", Clause = "C2")]
            public bool EndsAfterStart => End > Start;
        }
        """;

    private const string Broken = "public static class Broken { public static int F() => \"text\"; }";

    private const string EmptySarif = """{ "version": "2.1.0", "runs": [ { "results": [] } ] }""";

    private static readonly string[] Cases =
    [
        // help, version, unknown commands
        "--help",
        "-h",
        "check --help",
        "--version",
        "",
        "frobnicate",
        "frobnicate --format json",
        "chek",
        "describe",
        "describe --format json",
        "explain VER102",
        "explain VER102 --format json",
        "explain NOPE999",
        "explain NOPE999 --format json",

        // unknown and malformed options
        "check --bogus",
        "check --bogus --format json",
        "check stray",
        "list --file {calc} --bogus",
        "list --file {calc} --format xml",
        "list --file {calc} --format",
        "list --file {calc} --format JSON",
        "list --file {calc} --offset abc",
        "list --file {calc} --offset -1",
        "list --file {calc} --offset",
        "list --file {calc} --offset abc --format json",
        "list --file {calc} --max-tokens 0",
        "list --file {calc} --max-tokens x --format json",
        "list --file {calc} --rlimit -1",
        "list --file {calc} --rlimit x",
        "list --file {calc} --limit 0",
        "list --file {calc} --limit 100000",
        "list --file {calc} --limit abc --format json",
        "list --file {calc} --cursor garbage",
        "list --file {calc} --cursor garbage --format json",
        "list --file {calc} --timeout abc",
        "list --file {calc} --no-warnings -v --color never",
        "list --file {calc} --color always",
        "list --file {calc} --color sometimes",
        "list --file {calc} -f",
        "list --file {calc} --file {calc2}",
        "list --file {calc} --check",
        "list --file {calc} --symbols x",
        "list --file {calc} --symbol x",
        "list --file {calc} -t x",
        "list --file {calc} --target x --type y --all --assert a --assume b --because c --z3 z --manifest m --out o --clause c --rule r --old o --new n --rows r --sql s --connection c --apply --stats --profile",

        // loading
        "list --file {missing}",
        "list --file {missing} --format json",
        "list --project {missing}",
        "list --stdin",
        "check --stdin --format json",
        "impact --stdin --old {missing}",
        "check --file {missing}",
        "ask --file {missing} --assert true",

        // list
        "list --file {calc}",
        "list --file {calc} --format json",
        "list --file {calc} --format json --limit 2",
        "list --file {calc} --format json --offset 1 --limit 2",
        "list --file {calc} -p {dir}",
        "list --project {dir}",
        "list --file {broken}",
        "list --file {broken} --format json",

        // check
        "check --file {calc}",
        "check --file {calc} --format json",
        "check --file {calc} --target Calc.Twice",
        "check --file {calc} --target Calc.Twice;Calc.Half --format json",
        "check --file {calc} --target Calc.Nope",
        "check --file {calc} --target Calc.Nope --format json",
        "check --file {calc} --target Nope",
        "check --file {calc} --clause C9",
        "check --file {calc} --clause C404",
        "check --file {calc} --clause C404 --format json",
        "check --file {calc} --no-warnings --format json",
        "check --file {calc} --timeout 3000 --rlimit 1000000 --format json",
        "check --file {calc} --profile --format json",
        "check --file {broken}",
        "check --file {broken} --format json",
        "check --file {calc} --sarif {nosarif}",
        "check --file {calc} --sarif {nosarif} --format json",
        "check --sarif {sarif}",
        "check --sarif {sarif} --format json",
        "check --sarif {sarif} --file {calc} --format json",
        "check --sarif {sarif} --project {dir}",
        "check --sarif {sarif} --stdin",
        "check --sarif",

        // ask
        "ask --file {calc}",
        "ask --file {calc} --format json",
        "ask --file {calc} --target Calc.Twice --assert result>=0",
        "ask --file {calc} --target Calc.Twice --expr result>=0 --format json",
        "ask --file {calc} --target Calc.Half --assert result>0 --assume x>0 --because Positive",
        "ask --file {calc} --target Calc.Half --assert result>0 --format json",
        "ask --file {calc} --target Calc.Nope --assert result>0",
        "ask --file {broken} --assert true",

        // check-invariant
        "check-invariant --file {calc}",
        "check-invariant --file {calc} --type Counter --format json",
        "check-invariant --file {calc} --expr c=>c.Count>=0 --format json",
        "check-invariant --file {calc} --type Counter --expr c=>c.Count>=0",
        "check-invariant --file {calc} --type Counter --expr c=>c.Count>=0 --format json",
        "check-invariant --file {calc} --type Counter --expr c=>c.Count>0 --assume count>=0 --because why --format json",
        "check-invariant --file {calc} --type Nope --expr c=>true",

        // pack
        "pack --file {calc}",
        "pack --file {calc} --format json",
        "pack --file {calc} --target Calc.Twice",
        "pack --file {calc} --target Calc.Twice,Calc.Half --format json",
        "pack --file {calc} --target Calc.Half --max-tokens 50 --format json",
        "pack --file {calc} --target Calc.Twice,Calc.Half --limit 1 --offset 1 --format json",
        "pack --file {calc} --target Calc.Nope",
        "pack --file {calc} --clause C9",
        "pack --file {calc} --clause C404",
        "pack --file {calc} --manifest {nosarif} --target Calc.Twice",

        // fix
        "fix --file {calc}",
        "fix --file {calc} --format json",
        "fix --file {calc} --target Calc.Twice --rule VER001",
        "fix --file {calc} --apply",
        "fix --file {calc} --apply --format json --limit 1",
        "fix --file {broken}",

        // data
        "data --file {domain}",
        "data --file {domain} --type Booking",
        "data --file {domain} --type Booking --format json",
        "data --file {domain} --type Booking --rows {nosarif}",
        "data --file {domain} --type Booking --rows {rowscsv}",
        "data --file {domain} --type Booking --rows {rowscsv} --format json",
        "data --file {domain} --type Booking --rows {rowsjson}",
        "data --file {domain} --type Booking --rows {rowscsvgood}",
        "data --file {domain} --type Booking --rows {rowscsvgood} --format json",
        "data --file {domain} --type Booking --sql select",
        "data --file {domain} --type Booking --connection Data:Source=:memory:",
        "data --file {domain} --type Nope --rows {rowscsv}",
        "data --file {domain} --type Booking --rows {rowscsv} --sql select --connection x",
        "data --file {broken} --type Booking --rows {rowscsv}",

        // build
        "build",
        "build --format json",
        "build --project",
        "build --no-warnings -- -c Release",
        "build -- -c Release",
        "build extra --format json",

        // positional targets
        "clauses {dir}",
        "clauses {dir} --format json",
        "clauses --project {dir} {dir}",
        "clauses {dir} {dir}",
        "clauses --file {calc} --format json",
        "clauses {missing} --format json",
        "holes {dir}",
        "holes --file {calc} --format json",
        "export --file {calc} --format json",
        "export {dir} --format json --limit 1 --offset 1",
        "export {missing} --format json",
        "lock --file {calc} --check --format json",
        "lock {dir} --check --symbols Calc.Twice",
        "lock {missing} --format json",
        "one-answer --file {calc} --symbol Calc.Twice --format json",
        "one-answer --file {calc} --symbol Calc.Nope",
        "one-answer {missing}",
        "attest {missing}",
        "impact",
        "impact --old {missing} --new {missing}",
        "impact --old {missing} --new {missing} --format json",
        "impact --stdin --format json",

        // tools
        "tools",
        "tools bogus",
        "tools status --format json",
    ];

    [Fact]
    public void EveryCommandAndOption_BehavesAsPinned()
    {
        var dir = MakeWorkFolder();
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{dir}"] = Path.Combine(dir, "c"),
            ["{calc}"] = Write(Path.Combine(dir, "c"), "Calc.cs", Calc),
            ["{calc2}"] = Path.Combine(dir, "c", "Calc.cs"),
            ["{domain}"] = Write(Path.Combine(dir, "d"), "Domain.cs", Domain),
            ["{broken}"] = Write(Path.Combine(dir, "b"), "Broken.cs", Broken),
            ["{sarif}"] = Write(dir, "empty.sarif", EmptySarif),
            ["{nosarif}"] = Path.Combine(dir, "absent.file"),
            ["{missing}"] = Path.Combine(dir, "does-not-exist"),
            ["{rowscsv}"] = Write(dir, "rows.csv", "Start,End,Nights\n1,5,3\n5,2,40\n"),
            ["{rowscsvgood}"] = Write(dir, "good.csv", "Start,End,Nights\n1,5,3\n2,9,30\n"),
            ["{rowsjson}"] = Write(dir, "rows.json", "[{\"Start\":1,\"End\":0,\"Nights\":99}]"),
        };
        var order = map.Keys.OrderByDescending(k => k.Length).ToList();

        var old = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
        var oldNoColor = Environment.GetEnvironmentVariable("NO_COLOR");
        var oldCwd = Directory.GetCurrentDirectory();
        Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", null);
        Environment.SetEnvironmentVariable("NO_COLOR", null);
        var actual = new StringBuilder();
        try
        {
            Directory.SetCurrentDirectory(dir);
            foreach (var template in Cases)
            {
                var line = order.Aggregate(template, (s, k) => s.Replace(k, map[k], StringComparison.Ordinal));
                var args = line.Length == 0 ? [] : line.Split(' ');
                using var o = new StringWriter();
                using var e = new StringWriter();
                var code = Program.Run(args, () => Calc, o, e);
                actual.Append("=== ").Append(template).Append('\n');
                actual.Append("exit: ").Append(code).Append('\n');
                actual.Append("--- stdout\n").Append(Normalise(o.ToString(), dir));
                actual.Append("--- stderr\n").Append(Normalise(e.ToString(), dir));
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(oldCwd);
            Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", old);
            Environment.SetEnvironmentVariable("NO_COLOR", oldNoColor);
        }

        var golden = GoldenPath();
        if (Environment.GetEnvironmentVariable("VQ_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(golden, actual.ToString());
            return;
        }

        var expected = File.ReadAllText(golden).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (expected != actual.ToString())
        {
            var exp = expected.Split('\n');
            var act = actual.ToString().Split('\n');
            var at = Enumerable.Range(0, Math.Min(exp.Length, act.Length)).FirstOrDefault(i => exp[i] != act[i], Math.Min(exp.Length, act.Length));
            var section = act.Take(at + 1).LastOrDefault(l => l.StartsWith("=== ", StringComparison.Ordinal)) ?? "?";
            Assert.Fail($"First difference at line {(at + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} in `{section}`.\nExpected: {(at < exp.Length ? exp[at] : "<end>")}\nActual:   {(at < act.Length ? act[at] : "<end>")}");
        }
    }

    // The CLI word-wraps its reports at a fixed width before the test can put <DIR> in place of the folder, so the folder's
    // path must have the same length on every machine, or the wrapping (and so the golden file) differs. Its path is also
    // the real one (on macOS the temp folder is under /var, a link to /private/var), so that it equals the working directory
    // the CLI sees and relative paths come out the same.
    private const int WorkFolderLength = 120;

    private static string MakeWorkFolder()
    {
        var oldCwd = Directory.GetCurrentDirectory();
        string root;
        try
        {
            Directory.SetCurrentDirectory(Path.GetTempPath());
            root = Directory.GetCurrentDirectory();
        }
        finally
        {
            Directory.SetCurrentDirectory(oldCwd);
        }

        var name = "vq-char-" + Guid.NewGuid().ToString("N");
        var pad = WorkFolderLength - Path.Combine(root, name).Length;
        Assert.True(pad >= 0, $"The temp folder '{root}' is too long for the CLI golden test.");
        var dir = Path.Combine(root, name + new string('x', pad));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Write(string dir, string name, string text)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    // Two values in the JSON output vary with the machine and are replaced by placeholders:
    //  - "file": the path relative to the working directory, which comes out as `c/Calc.cs` or `Calc.cs` depending on
    //    how the OS resolves the temp folder (on macOS /var is a link to /private/var); only the file name is kept.
    //  - "smtHash": a hash of the SMT query together with the identity (SHA-256) of the Z3 executable, so it changes
    //    with the Z3 build.
    //  - "platform" and "sha256" in `tools status`: the runtime identifier and the pinned Z3 download for it.
    [GeneratedRegex("(?<key>\"file\": ?\")(?:[^\"/]*/)*(?<name>[^\"/]+\")", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex FileValue { get; }

    [GeneratedRegex("(?<key>\"smtHash\": \")[0-9a-f]+\"", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex SmtHashValue { get; }

    [GeneratedRegex("(?<key>\"(platform|sha256)\": \")[^\"]+\"", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex PlatformValue { get; }

    private static string Normalise(string text, string dir)
    {
        // A Windows checkout can turn the CLI's raw-string help text, or the golden file, into CRLF: compare with LF.
        // JSON output escapes each backslash of a Windows path as two,
        // and a Windows line break inside a JSON string as \r\n.
        var plain = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\\r\\n", "\\n", StringComparison.Ordinal)
            .Replace(dir.Replace("\\", "\\\\", StringComparison.Ordinal), "<DIR>", StringComparison.Ordinal)
            .Replace(dir, "<DIR>", StringComparison.Ordinal)
            .Replace("\\\\", "/", StringComparison.Ordinal)
            .Replace('\\', '/');
        var hashed = SmtHashValue.Replace(FileValue.Replace(plain, "${key}${name}"), "${key}<HASH>\"");
        return PlatformValue.Replace(hashed, "${key}<PLATFORM>\"");
    }

    private static string GoldenPath()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Verifiable.NET.sln"))) d = d.Parent;
        return Path.Combine(d!.FullName, "tests", "Verifiable.Query.Tests", "CliCharacterisation.golden.txt");
    }
}
