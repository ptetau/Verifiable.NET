using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #394. A library's record of what its build checked names the Verifiable version that wrote it, and only that same
/// version believes it.
/// </summary>
public class CheckedBuildVersionTests
{
    /// <summary>The package version of the analyzers under test: their informational version without <c>+commit</c>.</summary>
    private static readonly string Version =
        typeof(VerifiedBuildGenerator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static readonly string Format = Verifiable.Shared.CheckedCodeRules.CheckedBuildFormat;

    private static string OtherPatch()
    {
        var release = Version.Split('-')[0].Split('.');
        release[2] = (int.Parse(release[2], CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        return string.Join('.', release);
    }

    private const string Caller = """
        using Verifiable.Contracts;
        [Verifiable] public static class App
        {
            public static int G(int x) => F.Api.Next(x);
        }
        """;

    /// <summary>A library whose record is written here by hand, one <c>CheckedBuild</c> entry for each value.</summary>
    private static Task<ImmutableArray<Diagnostic>> Consumer(params string[] values)
    {
        var entries = string.Join('\n', values.Select(v => $"[assembly: VerifiableContractMetadata(\"VersionLib\", \"CheckedBuild\", \"{v}\")]"));
        var library = AnalyzerTestHarness.CompileLibraryReference($$"""
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("T:F.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:F.Api.Next(System.Int32)", "Checked", "true")]
            {{entries}}
            namespace F;
            public static class Api { public static int Next(int x) => x; }
            """, "VersionLib", buildProperties: null, []);
        return Analyze(library);
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(MetadataReference library) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(Caller, [library], buildProperties: null, extraGenerators: null, new Verifiable.Analyzers.Smt.VerifiableSmtAnalyzer());

    private static string Refusal(ImmutableArray<Diagnostic> diags) =>
        Assert.Single(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal)).GetMessage(CultureInfo.InvariantCulture);

    /// <summary>The library the generator built is believed, by binary and by source reference.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameVersion_IsBelieved(bool fromSource)
    {
        const string Library = """
            using Verifiable.Contracts;
            namespace F;
            [Verifiable] public static class Api { public static int Next(int x) => x; }
            """;
        var reference = fromSource
            ? AnalyzerTestHarness.CompileLibrarySourceReference(Library, "VersionLib")
            : AnalyzerTestHarness.CompileLibraryReference(Library, "VersionLib");
        Assert.DoesNotContain(await Analyze(reference), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task SameVersionWrittenByHand_IsBelieved() =>
        Assert.DoesNotContain(await Consumer(Format + ";" + Version), d => string.Equals(d.Id, "VER101", StringComparison.Ordinal));

    private static void AssertNamesBoth(string message, string theirs)
    {
        Assert.Contains("Verifiable version " + theirs, message, StringComparison.Ordinal);
        Assert.Contains("this is version " + Version, message, StringComparison.Ordinal);
        Assert.Contains("rebuild", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DifferentPatch_IsRefused_NamingBoth() =>
        AssertNamesBoth(Refusal(await Consumer(Format + ";" + OtherPatch())), OtherPatch());

    [Fact]
    public async Task PreReleaseAgainstRelease_IsRefused_NamingBoth()
    {
        var other = Version.Contains('-', StringComparison.Ordinal) ? Version.Split('-')[0] : Version + "-rc.1";
        AssertNamesBoth(Refusal(await Consumer(Format + ";" + other)), other);
    }

    /// <summary>A library built before the record named a version, of the current format or an older one.</summary>
    [Theory]
    [InlineData("15")]
    [InlineData("14")]
    public async Task MissingVersion_IsRefused_NamingBoth(string format) =>
        AssertNamesBoth(Refusal(await Consumer(format)), "not recorded");

    /// <summary>The same version with another format: local builds that share a version string.</summary>
    [Fact]
    public async Task SameVersionOtherFormat_IsRefused() =>
        Assert.Contains("checked-build format 14", Refusal(await Consumer("14;" + Version)), StringComparison.Ordinal);

    /// <summary>A second entry, of this version, beside the library's own of another one adds no belief.</summary>
    [Theory]
    [InlineData("0.0.1")]
    [InlineData(null)]
    public async Task ForgedSecondEntry_IsRefused(string? theirs)
    {
        var real = theirs is null ? Format : Format + ";" + theirs;
        Refusal(await Consumer(real, Format + ";" + Version));
        Refusal(await Consumer(Format + ";" + Version, real));
    }
}
