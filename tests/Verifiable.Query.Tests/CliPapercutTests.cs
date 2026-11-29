using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Issue #112: a refuted safety obligation in <c>ask</c>, <c>--version</c>, the help text, the unknown-command
/// message, <c>mcp</c> in <c>describe</c>, and the overflow fix text.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class CliPapercutTests
{
    private const string Calc = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Calc
        {
            public static int Twice(int x)
            {
                return x * 2;
            }

            public static int Half(int x)
            {
                Spec.Requires(x > 0, "Positive.");
                return x / 2;
            }

            public static int CallsHalf(int x)
            {
                return Half(x);
            }

            public static decimal Add(decimal a, decimal b)
            {
                return a + b;
            }
        }
        """;

    private static string Temp(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-papercut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "Calc.cs");
        File.WriteAllText(path, source);
        return path;
    }

    private static (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = Program.Run(args, null, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    // ---- (a) a found overflow or failing call is refuted, not undecided ----

    [Fact]
    public void Ask_AFoundOverflow_IsRefuted_WithTheInputs()
    {
        var file = Temp(Calc);

        var (code, stdout, _) = Run("ask", "--file", file, "--target", "Calc.Twice", "--assert", "result >= 0", "--format", "json");
        Assert.Equal(1, code);
        var root = JsonDocument.Parse(stdout).RootElement;
        Assert.Equal("refuted", root.GetProperty("status").GetString());
        var result = root.GetProperty("results")[0];
        Assert.Equal("refuted", result.GetProperty("status").GetString());
        var error = result.GetProperty("error").GetString()!;
        Assert.Contains("arithmetic overflow", error);
        Assert.DoesNotContain("call precondition", error);
        Assert.DoesNotContain("Guard the call", result.GetProperty("fix").GetString());
        Assert.True(result.GetProperty("counterexamples")[0].GetProperty("values").TryGetProperty("x", out _));

        var (elmCode, elm, _) = Run("ask", "--file", file, "--target", "Calc.Twice", "--assert", "result >= 0", "--color", "never");
        Assert.Equal(1, elmCode);
        Assert.Contains("QUERY REFUTED", elm);
        Assert.Contains("fails before it returns", elm);
        Assert.DoesNotMatch(@"[^.(]\.\.(\s|$)", elm); // no sentence ends in ".."
    }

    [Fact]
    public void Ask_ACallWhosePreconditionCanFail_IsRefuted_AndSaysSo()
    {
        var file = Temp(Calc);

        var (code, stdout, _) = Run("ask", "--file", file, "--target", "Calc.CallsHalf", "--assert", "result >= 0", "--format", "json");
        Assert.Equal(1, code);
        var result = JsonDocument.Parse(stdout).RootElement.GetProperty("results")[0];
        Assert.Equal("refuted", result.GetProperty("status").GetString());
        Assert.Contains("precondition does not hold", result.GetProperty("error").GetString());
        Assert.Contains("Guard the call", result.GetProperty("fix").GetString());
    }

    [Fact]
    public void Ask_AClaimThatCallsAHelperOutsideItsPrecondition_IsRefuted_AndBlamesTheClaim()
    {
        var file = Temp(Calc);

        var (code, stdout, _) = Run("ask", "--file", file, "--target", "Calc.Twice", "--assume", "x >= 0 && x < 1000",
            "--assert", "Calc.Half(x) >= 0", "--format", "json");
        Assert.Equal(1, code);
        var result = JsonDocument.Parse(stdout).RootElement.GetProperty("results")[0];
        Assert.Equal("refuted", result.GetProperty("status").GetString());
        Assert.Contains("the claim or `--assume` itself fails", result.GetProperty("error").GetString());
        // Under the assumption only x == 0 breaks Half's precondition.
        Assert.Equal("0", result.GetProperty("counterexamples")[0].GetProperty("values").GetProperty("x").GetString());
    }

    // ---- (b) --version is the build's version ----

    [Fact]
    public void Version_IsTheAssemblyVersion_NotAHardCodedOne()
    {
        var (code, stdout, _) = Run("--version");
        Assert.Equal(0, code);
        var printed = stdout.Trim();

        var props = File.ReadAllText(Path.Combine(Repo(), "Directory.Build.props"));
        var prefix = Regex.Match(props, "<VersionPrefix>([^<]+)</VersionPrefix>").Groups[1].Value;
        Assert.Equal(prefix, printed);
        Assert.Equal(Program.ToolVersion(), printed);
        Assert.DoesNotContain("+", printed);
    }

    // ---- (c) the help text lists each command once ----

    [Fact]
    public void Help_ListsEveryCommandOnce()
    {
        var (_, help, _) = Run("--help");
        var lines = help.ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == "Commands:");
        var end = Array.FindIndex(lines, start, l => l.Trim() == "Options:");
        var names = lines[(start + 1)..end]
            .Where(l => l.StartsWith("  ", StringComparison.Ordinal) && !l.StartsWith("   ", StringComparison.Ordinal))
            .Select(l => l.Trim().Split(' ')[0])
            .ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal(CommandCatalog.Commands.Select(c => c.Name).OrderBy(n => n), names.OrderBy(n => n));
    }

    // ---- (d) the unknown-command message names every command ----

    [Fact]
    public void UnknownCommand_NamesEveryCommand()
    {
        Assert.Equal(CommandCatalog.Commands.Select(c => c.Name), Program.KnownCommands);

        foreach (var typo in new[] { "bogus", "chek" })
        {
            var (code, stdout, _) = Run(typo, "--format", "json");
            Assert.Equal(3, code);
            var fix = JsonDocument.Parse(stdout).RootElement.GetProperty("error").GetProperty("fix").GetString()!;
            foreach (var name in Program.KnownCommands) Assert.Contains($"`{name}`", fix);
        }
    }

    // ---- (e) describe lists mcp ----

    [Fact]
    public void Describe_ListsMcp_InTextAndJson()
    {
        var (_, text, _) = Run("describe");
        Assert.Contains(text.Split('\n'), l => l.StartsWith("mcp ", StringComparison.Ordinal));

        var (_, json, _) = Run("describe", "--format", "json");
        var mcp = JsonDocument.Parse(json).RootElement.GetProperty("commands").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == "mcp");
        Assert.Equal(JsonValueKind.Null, mcp.GetProperty("outputSchema").ValueKind);
        Assert.DoesNotContain(McpServer.Tools(), t => t.Name == "mcp");
    }

    // ---- (f) the overflow fix names the type's range ----

    [Fact]
    public void OverflowFix_IsTypeAppropriate()
    {
        var file = Temp(Calc);
        var (_, stdout, _) = Run("check", "--file", file, "--format", "json");
        var fixes = JsonDocument.Parse(stdout).RootElement.GetProperty("diagnostics").EnumerateArray()
            .Where(d => d.GetProperty("rule").GetString() == "VER102")
            .ToDictionary(d => d.GetProperty("symbol").GetString()!, d => d.GetProperty("fix").GetString()!);

        Assert.Contains("decimal.MinValue..decimal.MaxValue", fixes["Calc.Add"]);
        Assert.DoesNotContain("32/64", fixes["Calc.Add"]);
        Assert.DoesNotContain("TypeAlias<int>", fixes["Calc.Add"]);
        Assert.DoesNotContain("decimal", fixes["Calc.Twice"]);
        Assert.DoesNotContain("32/64", fixes["Calc.Twice"]);
    }
}
