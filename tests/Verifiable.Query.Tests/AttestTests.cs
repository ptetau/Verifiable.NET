using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// <c>verifiable-query attest</c> (#205): it proves with every check forced on, whatever the project's build says,
/// fails on anything that is not a clean verification, and writes the same attestation for the same inputs.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class AttestTests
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

            [PureAxiom]
            public static int Tax(int price)
            {
                Spec.Ensures<int>(r => r >= 0, "Tax is never negative.");
                return price / 10;
            }
        }

        [Unverifiable] // talks to the clock
        public static class Shell
        {
            public static long Now() => System.DateTime.UtcNow.Ticks;
        }
        """;

    /// <summary>The same class with a postcondition the body does not meet.</summary>
    private static readonly string WrongSource = Source.Replace("return nights * 100;", "return nights * 99;");

    private static string Project(string source, string properties = "", string? fileName = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-attest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName ?? "Rates.cs"), source);
        var csproj = Path.Combine(dir, "Rates.csproj");
        File.WriteAllText(csproj, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                {properties}
              </PropertyGroup>
            </Project>
            """);
        return csproj;
    }

    private static (int Code, JsonElement Json, string Raw, string Stderr) Attest(params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = Program.Run(new[] { "attest" }.Concat(args).ToArray(), null, o, e);
        var raw = o.ToString();
        return (code, JsonDocument.Parse(raw).RootElement.Clone(), raw, e.ToString());
    }

    private static (string Kind, string Id)[] Findings(JsonElement json) =>
        json.GetProperty("findings").EnumerateArray()
            .Select(f => (f.GetProperty("kind").GetString()!, f.GetProperty("id").GetString()!))
            .ToArray();

    [Fact]
    public void WhatIsTrustedToRunWithNoCall_IsListed()
    {
        var (code, json, _, stderr) = Attest(Project("""
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;
            [assembly: TrustedModuleInitializer("Boot.Named", "It does nothing.")]
            internal static class Boot
            {
                [ModuleInitializer] public static void Named() { }
                [ModuleInitializer, PureAxiom] public static void Marked() { }
            }
            [Verifiable] public sealed record Held
            {
                [PureAxiom] ~Held() { }
            }
            """));

        Assert.True(code == 0, stderr);
        var project = Assert.Single(json.GetProperty("projects").EnumerateArray());
        Assert.Equal("Boot.Named", Assert.Single(project.GetProperty("trustedModuleInitializers").EnumerateArray()).GetProperty("symbol").GetString());
        Assert.Equal(["M:Boot.Marked", "M:Held.Finalize"], project.GetProperty("pureAxioms").EnumerateArray().Select(a => a.GetProperty("symbol").GetString()!), StringComparer.Ordinal);
    }

    [Fact]
    public void ACleanProject_IsAttested_WithItsInventory()
    {
        var (code, json, _, stderr) = Attest(Project(Source));

        Assert.True(code == 0, stderr);
        Assert.Equal("proved", json.GetProperty("status").GetString());
        Assert.Empty(json.GetProperty("findings").EnumerateArray());
        var project = Assert.Single(json.GetProperty("projects").EnumerateArray());
        Assert.Equal("Rates.csproj", project.GetProperty("project").GetString());
        var source = Assert.Single(project.GetProperty("sources").EnumerateArray());
        Assert.Equal("Rates.cs", source.GetProperty("path").GetString());
        Assert.Matches("^[0-9a-f]{64}$", source.GetProperty("sha256").GetString());
        Assert.Contains(project.GetProperty("verifiedMethods").EnumerateArray(), m => m.GetProperty("symbol").GetString() == "M:Rates.Price(System.Int32)");
        Assert.DoesNotContain(project.GetProperty("verifiedMethods").EnumerateArray(), m => m.GetProperty("symbol").GetString() == "M:Rates.Tax(System.Int32)");
        Assert.Equal("M:Rates.Tax(System.Int32)", Assert.Single(project.GetProperty("pureAxioms").EnumerateArray()).GetProperty("symbol").GetString());
        Assert.Equal("T:Shell", Assert.Single(project.GetProperty("unverifiable").EnumerateArray()).GetProperty("symbol").GetString());
        Assert.Equal(JsonValueKind.Null, project.GetProperty("lock").ValueKind);
        Assert.Equal(JsonValueKind.Null, project.GetProperty("clauses").ValueKind);
        Assert.Contains(json.GetProperty("tool").GetProperty("assemblies").EnumerateArray(), a => a.GetProperty("name").GetString() == "Verifiable.Analyzers");
        Assert.StartsWith("sha256:", json.GetProperty("subjectDigest").GetString());
    }

    [Fact]
    public void TheAttestation_IsTheSameBytesEveryTime_AndTheDigestFollowsTheSources()
    {
        var csproj = Project(Source);
        var outFile = Path.Combine(Path.GetDirectoryName(csproj)!, "out.json");
        using (var o = new StringWriter())
        {
            Assert.Equal(0, Program.Run(new[] { "attest", csproj, "--out", outFile }, null, o, new StringWriter()));
            Assert.Equal(string.Empty, o.ToString());
        }

        var first = File.ReadAllText(outFile);
        var (_, _, second, _) = Attest(csproj);
        Assert.Equal(first, second + (second.EndsWith('\n') ? string.Empty : "\n"));

        // Same code in a fresh folder: the same attestation.
        var (_, _, elsewhere, _) = Attest(Project(Source));
        Assert.Equal(second, elsewhere);

        // A changed source changes its hash and the digest.
        var changed = Project(Source.Replace("Stays are short.", "Stays are short!"));
        var (code, json, _, _) = Attest(changed);
        Assert.Equal(0, code);
        Assert.NotEqual(JsonDocument.Parse(second).RootElement.GetProperty("subjectDigest").GetString(), json.GetProperty("subjectDigest").GetString());
    }

    [Fact]
    public void AFalseProof_FailsAttest()
    {
        var (code, json, _, stderr) = Attest(Project(WrongSource));

        Assert.Equal(1, code);
        Assert.Equal("refuted", json.GetProperty("status").GetString());
        Assert.Contains(("proofFailure", "VER102"), Findings(json));
        Assert.Contains("VER102", stderr);
    }

    [Fact]
    public void RunAnalyzersFalse_DoesNotHideAFalseProof_AndIsItselfReported()
    {
        var (code, json, _, _) = Attest(Project(WrongSource, "<RunAnalyzers>false</RunAnalyzers>"));
        Assert.Equal(1, code);
        var findings = Findings(json);
        Assert.Contains(("proofFailure", "VER102"), findings);
        Assert.Contains(("suppression", "RunAnalyzers"), findings);

        // On a correct project the setting alone still fails attest: the build it describes checks nothing.
        var (cleanCode, cleanJson, _, _) = Attest(Project(Source, "<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>"));
        Assert.Equal(1, cleanCode);
        Assert.Equal(("suppression", "RunAnalyzersDuringBuild"), Assert.Single(Findings(cleanJson)));
    }

    [Fact]
    public void NoWarnOfTheProofCheckAndOfVer107_DoesNotHideAFalseProof()
    {
        var (code, json, _, _) = Attest(Project(WrongSource, "<NoWarn>$(NoWarn);VER102;VER107</NoWarn>"));

        Assert.Equal(1, code);
        var findings = Findings(json);
        Assert.Contains(("proofFailure", "VER102"), findings);
        Assert.Contains(("suppression", "VER107"), findings);
        var messages = json.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("message").GetString()!).ToList();
        Assert.Contains(messages, m => m.Contains("VER107", StringComparison.Ordinal) && m.Contains("NoWarn", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("VER102", StringComparison.Ordinal) && m.Contains("NoWarn", StringComparison.Ordinal));
    }

    [Fact]
    public void APragmaThatSilencesAFalseProof_FailsAttest()
    {
        var silenced = WrongSource.Replace("    public static int Price(int nights)", "#pragma warning disable VER102\n    public static int Price(int nights)");
        var (code, json, _, _) = Attest(Project(silenced));

        Assert.Equal(1, code);
        var findings = Findings(json);
        Assert.Contains(("suppression", "VER102"), findings); // the suppressed refutation itself
        Assert.Contains(("suppression", "VER107"), findings); // the pragma, reported by the audit
    }

    [Fact]
    public void AnEditorConfigThatSwitchesOffTheProofCheck_FailsAttest()
    {
        var csproj = Project(Source);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(csproj)!, ".editorconfig"), "root = true\n\n[*.cs]\ndotnet_diagnostic.VER102.severity = none\ndotnet_diagnostic.VER107.severity = none\n");

        var (code, json, _, _) = Attest(csproj);

        Assert.Equal(1, code);
        var findings = Findings(json);
        Assert.Contains(findings, f => f.Kind == "suppression" && f.Id == "VER107");
        var messages = json.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("message").GetString()!).ToList();
        Assert.Contains(messages, m => m.Contains("dotnet_diagnostic.VER102.severity", StringComparison.Ordinal));
    }

    [Fact]
    public void WeakeningProperties_FailAttest()
    {
        var (code, json, _, _) = Attest(Project(Source,
            "<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs><VerifiableScope>Rates.Price</VerifiableScope>"));

        Assert.Equal(1, code);
        var findings = Findings(json);
        Assert.Contains(("suppression", "VerifiableAllowWeakenedProofs"), findings);
        Assert.Contains(findings, f => f.Kind == "suppression" && f.Id == "VER107"); // the scope, reported by the audit
    }

    [Fact]
    public void AHole_ALockChange_AndAnUncoveredClause_FailAttest()
    {
        var holed = Project(Source.Replace("return nights * 100;", "return Spec.Hole<int>(\"C2\");"));
        var (holeCode, holeJson, _, _) = Attest(holed);
        Assert.Equal(1, holeCode);
        Assert.Contains(("hole", "VER408"), Findings(holeJson));

        var locked = Project(Source);
        var dir = Path.GetDirectoryName(locked)!;
        Assert.Equal(0, Program.Run(new[] { "lock", dir }, null, new StringWriter(), new StringWriter()));
        var (lockedCode, lockedJson, _, _) = Attest(locked);
        Assert.Equal(0, lockedCode);
        var lockInfo = Assert.Single(lockedJson.GetProperty("projects").EnumerateArray()).GetProperty("lock");
        Assert.Equal("verifiable.lock.json", lockInfo.GetProperty("file").GetString());
        Assert.Contains(lockInfo.GetProperty("entries").EnumerateArray(), e => e.GetProperty("symbol").GetString() == "M:Rates.Price(System.Int32)");

        File.WriteAllText(Path.Combine(dir, "Rates.cs"), Source.Replace("nights <= 30", "nights <= 20"));
        var (changedCode, changedJson, _, _) = Attest(locked);
        Assert.Equal(1, changedCode);
        Assert.Contains(("lockMismatch", "VER405"), Findings(changedJson));

        var manifested = Project(Source);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(manifested)!, "verifiable.clauses.json"),
            "{\"clauses\":[{\"id\":\"C1\",\"text\":\"Stays are short.\"},{\"id\":\"C2\",\"text\":\"100 a night.\"},{\"id\":\"C3\",\"text\":\"Not built yet.\"}]}");
        var (clauseCode, clauseJson, _, _) = Attest(manifested);
        Assert.Equal(1, clauseCode);
        Assert.Contains(Findings(clauseJson), f => f.Kind == "uncoveredClause" && f.Id == "VER402");
        var clauses = Assert.Single(clauseJson.GetProperty("projects").EnumerateArray()).GetProperty("clauses");
        Assert.Equal("C3", Assert.Single(clauses.GetProperty("uncovered").EnumerateArray()).GetString());
    }

    [Fact]
    public void AnUndecidedVacuityCheck_LeavesTheAttestationUndecided()
    {
        const string cubes = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Cubes
            {
                public static long M(long x, long y, long z)
                {
                    Spec.Requires(x > 1000 && x < 1000000 && y > -1000000 && y < 1000000 && z > -1000000 && z < 1000000 && x * x * x + y * y * y + z * z * z == 42, "A sum of cubes Z3 cannot settle quickly.");
                    Spec.Ensures<long>(r => r == x, "Returns x.");
                    return x;
                }
            }
            """;
        var (code, json, _, _) = Attest(Project(cubes, fileName: "Cubes.cs"));

        Assert.NotEqual(0, code);
        Assert.Contains(("undecided", "VER106"), Findings(json));
    }

    [Fact]
    public void ASolution_AttestsItsProjects_AndSkipsTestProjects()
    {
        var root = Path.Combine(Path.GetTempPath(), "vq-attest-sln-" + Guid.NewGuid().ToString("N"));
        var srcDir = Path.Combine(root, "src");
        var testsDir = Path.Combine(root, "tests");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(testsDir);
        File.WriteAllText(Path.Combine(srcDir, "Rates.cs"), Source);
        File.WriteAllText(Path.Combine(srcDir, "Rates.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(testsDir, "Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(testsDir, "UnitTests.cs"), "public class UnitTests { [Xunit.Fact] public void T() { } }");
        var sln = Path.Combine(root, "Rates.sln");
        File.WriteAllText(sln,
            "\nMicrosoft Visual Studio Solution File, Format Version 12.00\n" +
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Rates\", \"src\\Rates.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n" +
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Tests\", \"tests\\Tests.csproj\", \"{22222222-2222-2222-2222-222222222222}\"\nEndProject\n");

        var (code, json, _, stderr) = Attest(sln);

        Assert.True(code == 0, stderr);
        Assert.Equal("Rates.sln", json.GetProperty("target").GetString());
        var project = Assert.Single(json.GetProperty("projects").EnumerateArray());
        Assert.Equal("src/Rates.csproj", project.GetProperty("project").GetString());
        Assert.Equal("src/Rates.cs", Assert.Single(project.GetProperty("sources").EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal("tests/Tests.csproj", Assert.Single(json.GetProperty("skippedProjects").EnumerateArray()).GetProperty("project").GetString());
    }

    [Fact]
    public void ASolutionFilter_AttestsOnlyTheProjectsItLists()
    {
        var root = Path.Combine(Path.GetTempPath(), "vq-attest-slnf-" + Guid.NewGuid().ToString("N"));
        var srcDir = Path.Combine(root, "src");
        var otherDir = Path.Combine(root, "other");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(otherDir);
        const string proj = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>";
        File.WriteAllText(Path.Combine(srcDir, "Rates.cs"), Source);
        File.WriteAllText(Path.Combine(srcDir, "Rates.csproj"), proj);
        // A project the filter leaves out: it would not compile, so listing it would fail the attestation.
        File.WriteAllText(Path.Combine(otherDir, "Broken.cs"), "class Broken { Missing M; }");
        File.WriteAllText(Path.Combine(otherDir, "Broken.csproj"), proj);
        File.WriteAllText(Path.Combine(root, "All.sln"), "\nMicrosoft Visual Studio Solution File, Format Version 12.00\n");
        var slnf = Path.Combine(root, "Rates.slnf");
        File.WriteAllText(slnf, "{ \"solution\": { \"path\": \"All.sln\", \"projects\": [ \"src\\\\Rates.csproj\" ] } }");

        var (code, json, _, stderr) = Attest(slnf);

        Assert.True(code == 0, stderr);
        var project = Assert.Single(json.GetProperty("projects").EnumerateArray());
        Assert.Equal("src/Rates.csproj", project.GetProperty("project").GetString());
    }

    [Fact]
    public void AProjectsUsingItems_AreGlobalUsings()
    {
        // Verifiable.Core relies on <Using Include="Verifiable.Contracts" /> instead of a using directive in each file.
        var csproj = Project(Source.ReplaceLineEndings("\n").Replace("using Verifiable.Contracts;\n", string.Empty),
            "</PropertyGroup><ItemGroup><Using Include=\"Verifiable.Contracts\" /></ItemGroup><PropertyGroup>");

        var (code, json, _, stderr) = Attest(csproj);

        Assert.True(code == 0, stderr);
        Assert.Empty(json.GetProperty("findings").EnumerateArray());
    }

    [Fact]
    public void AMissingTarget_IsAnInputError()
    {
        var (code, json, _, _) = Attest(Path.Combine(Path.GetTempPath(), "vq-attest-missing-" + Guid.NewGuid().ToString("N")));

        Assert.Equal(3, code);
        Assert.Equal("input_error", json.GetProperty("status").GetString());
        Assert.Contains("not found", json.GetProperty("error").GetProperty("message").GetString());
    }
}
