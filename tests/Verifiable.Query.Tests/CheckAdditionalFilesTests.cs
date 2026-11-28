using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// The in-process <c>check</c> runs the same rules as <c>dotnet build</c>: holes (VER408), the contract
/// lock (VER405), and clause coverage against the manifest (VER402), reading the files a build would
/// pass as AdditionalFiles from beside the sources.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class CheckAdditionalFilesTests
{
    private const string Source = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Rates
        {
            public static int Price(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are short.", clause: "C1");
                Spec.Ensures<int>(r => r == nights * 100, "100 a night.", clause: "C2");
                return nights * 100;
            }
        }
        """;

    private static string Dir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-addfiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string[] Rules(string file)
    {
        using var o = new StringWriter();
        Program.Run(new[] { "check", "--file", file, "--format", "json" }, null, o, new StringWriter());
        return JsonDocument.Parse(o.ToString()).RootElement.GetProperty("diagnostics").EnumerateArray()
            .Select(d => d.GetProperty("rule").GetString()!).ToArray();
    }

    [Fact]
    public void AHole_FailsCheck()
    {
        var dir = Dir();
        var file = Path.Combine(dir, "Rates.cs");
        File.WriteAllText(file, Source.Replace("return nights * 100;", "return Spec.Hole<int>(\"C2\");"));
        Assert.Contains("VER408", Rules(file));
    }

    [Fact]
    public void TheManifestBesideTheSources_IsChecked()
    {
        var dir = Dir();
        var file = Path.Combine(dir, "Rates.cs");
        File.WriteAllText(file, Source);
        Assert.DoesNotContain("VER402", Rules(file));

        File.WriteAllText(Path.Combine(dir, "verifiable.clauses.json"),
            "{\"clauses\":[{\"id\":\"C1\",\"text\":\"Stays are short.\"},{\"id\":\"C2\",\"text\":\"100 a night.\"},{\"id\":\"C3\",\"text\":\"Not built yet.\"}]}");
        var rules = Rules(file);
        Assert.Contains("VER402", rules); // C3 has no code
    }

    [Fact]
    public void TheLockBesideTheSources_IsChecked()
    {
        var dir = Dir();
        var file = Path.Combine(dir, "Rates.cs");
        File.WriteAllText(file, Source);
        using (var o = new StringWriter())
        {
            Assert.Equal(0, Program.Run(new[] { "lock", dir }, null, o, new StringWriter()));
        }

        Assert.True(File.Exists(Path.Combine(dir, "verifiable.lock.json")));
        Assert.DoesNotContain("VER405", Rules(file));

        // Weaken the locked contract.
        File.WriteAllText(file, Source.Replace("nights <= 30", "nights <= 60").Replace("return nights * 100;", "return nights * 100;"));
        Assert.Contains("VER405", Rules(file));
    }
}
