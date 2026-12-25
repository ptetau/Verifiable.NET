using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: <c>[GeneratedRegex]</c> makes the prover model a member without reading its body, so it counts only when .NET
/// declares the attribute and the Regex generator wrote the body.
/// </summary>
public class ForgedFrameworkAttributeTests
{
    private const string Forged = """
        namespace System.Text.RegularExpressions
        {
            [Verifiable.Contracts.Unverifiable]
            public sealed class GeneratedRegexAttribute : System.Attribute { public GeneratedRegexAttribute(string p) { } }
        }
        """;

    private static string Caller(string member, string use = "_ = Q.R(); return 7;") => $$"""
        using System.Text.RegularExpressions;
        using Verifiable.Contracts;

        namespace N
        {
            public static partial class Q
            {
                {{member}}
            }

            [Verifiable]
            public static class Lib
            {
                public static int Get() { Spec.Ensures<int>(r => r == 7, "seven"); {{use}} }
            }
        }
        """;

    private const string Throwing = "public static Regex R() => throw new System.InvalidOperationException();";

    private static async Task<ImmutableArray<Diagnostic>> Run(string source) =>
        await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);

    private static void Refused(IEnumerable<Diagnostic> diagnostics) =>
        Assert.True(diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id is "VER006" or "VER101"), string.Join('\n', diagnostics));

    [Theory]
    [InlineData("[GeneratedRegex(\"a\")] " + Throwing)]
    [InlineData("[GeneratedRegex(\"a\")] public static Regex P => throw new System.InvalidOperationException();")]
    public async Task AForgedAttribute_IsNotTrusted(string member) =>
        Refused(await Run(Forged + Caller(member, member.Contains(" P =>", StringComparison.Ordinal) ? "_ = Q.P; return 7;" : "_ = Q.R(); return 7;")
            .Replace("using System.Text.RegularExpressions;", string.Empty, StringComparison.Ordinal)
            .Replace("using Verifiable.Contracts;", string.Empty, StringComparison.Ordinal)
            .Replace("[Verifiable]", "[Verifiable.Contracts.Verifiable]", StringComparison.Ordinal)
            .Replace("Spec.", "Verifiable.Contracts.Spec.", StringComparison.Ordinal)
            .Replace("Regex ", "System.Text.RegularExpressions.Regex ", StringComparison.Ordinal)
            .Replace("[GeneratedRegex", "[System.Text.RegularExpressions.GeneratedRegex", StringComparison.Ordinal)));

    /// <summary>.NET's attribute on a body written by hand: with the Regex generator taken out of the build, it compiles.</summary>
    [Theory]
    [InlineData("[GeneratedRegex(\"a\")] " + Throwing)]
    [InlineData("[GeneratedRegex(\"a\")] public static partial Regex R(); public static partial Regex R() => throw new System.InvalidOperationException();")]
    public async Task AHandWrittenBody_IsNotTrusted(string member) => Refused(await Run(Caller(member)));

    [Fact]
    public async Task AHandWrittenPartialProperty_IsNotTrusted() =>
        Refused(await Run(Caller(
            "[GeneratedRegex(\"a\")] public static partial Regex P { get; } public static partial Regex P => throw new System.InvalidOperationException();",
            "_ = Q.P; return 7;")));

    /// <summary>Metadata does not say who wrote a body.</summary>
    [Fact]
    public async Task AMemberOfAnotherAssembly_IsNotTrusted()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(
            "using System.Text.RegularExpressions; namespace N { public static class Q { [GeneratedRegex(\"a\")] " + Throwing + " } }",
            "RegexLibrary", buildProperties: null, generators: null, extraReferences: null);
        using var image = new System.IO.MemoryStream();
        Assert.True(library.Emit(image).Success);
        var app = Caller(string.Empty).Replace("public static partial class Q", "public static class Unused", StringComparison.Ordinal);
        Refused(await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            app, [MetadataReference.CreateFromImage(image.ToArray())], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()));
    }

    private const string RegexLibrary = """
        using System.Text.RegularExpressions;
        namespace N
        {
            public static partial class Q
            {
                [GeneratedRegex("^a+$")] public static partial Regex R();
                [GeneratedRegex("^a+$")] public static partial Regex P { get; }
            }
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> Consume(string library, bool regexGenerator, IReadOnlyDictionary<string, string>? properties, bool verifiable = true)
    {
        List<ISourceGenerator> generators = verifiable ? AnalyzerTestHarness.CreateLibraryGenerators() : [];
        if (regexGenerator)
        {
            generators.AddRange(RegexModelTests.LoadSdkRegexGenerators());
        }

        var compiled = AnalyzerTestHarness.LibraryCompilation(
            library, "RegexLibrary", properties, generators, [MetadataReference.CreateFromFile(typeof(System.Text.RegularExpressions.Regex).Assembly.Location)]);
        using var image = new System.IO.MemoryStream();
        var emitted = compiled.Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        const string app = """
            using Verifiable.Contracts;
            namespace App
            {
                [Verifiable]
                public static class Lib
                {
                    public static bool Method() { Spec.Ensures<bool>(r => r, "matches"); return N.Q.R().IsMatch("aa"); }
                    public static bool Property() { Spec.Ensures<bool>(r => r, "matches"); return N.Q.P.IsMatch("aa"); }
                }
            }
            """;
        return await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            app, [MetadataReference.CreateFromImage(image.ToArray())], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
    }

    [Fact]
    public async Task ACheckedLibrarysRegexMembers_AreAccepted()
    {
        var verified = RegexLibrary.Replace("public static partial class Q", "[Verifiable.Contracts.Verifiable] public static partial class Q", StringComparison.Ordinal);
        var diagnostics = await Consume(verified, regexGenerator: true, properties: null);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // A library class that is not [Verifiable]: the method is modelled; a property of one is not, as within one assembly.
        var plain = await Consume(RegexLibrary, regexGenerator: true, properties: null);
        Assert.DoesNotContain(plain, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Call `Q.R(", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("unchecked")]
    [InlineData("older")]
    [InlineData("forged")]
    [InlineData("hand-written")]
    public async Task AnotherLibrarysRegexMembers_AreRefused(string library)
    {
        const string bodies = """
            namespace N
            {
                public static partial class Q
                {
                    public static partial System.Text.RegularExpressions.Regex R() => throw new System.InvalidOperationException();
                    public static partial System.Text.RegularExpressions.Regex P => throw new System.InvalidOperationException();
                }
            }
            """;
        var diagnostics = library switch
        {
            "unchecked" => await Consume(RegexLibrary, regexGenerator: true, new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal) { ["build_property.RunAnalyzers"] = "false" }),
            "older" => await Consume(RegexLibrary, regexGenerator: true, properties: null, verifiable: false),
            "forged" => await Consume(RegexLibrary.Replace("using System.Text.RegularExpressions;", "using Regex = System.Text.RegularExpressions.Regex;", StringComparison.Ordinal)
                .Replace("[GeneratedRegex", "[System.Text.RegularExpressions.GeneratedRegex", StringComparison.Ordinal) + bodies + Forged, regexGenerator: false, properties: null),
            _ => await Consume(RegexLibrary + bodies, regexGenerator: false, properties: null),
        };
        var refused = diagnostics.Where(d => string.Equals(d.Id, "VER006", StringComparison.Ordinal)).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(refused, m => m.StartsWith("Call `Q.R(", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("Call `property 'Q.P'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[GeneratedRegex(\"^a+$\")] public static partial Regex R();", "return R().IsMatch(\"aa\");")]
    [InlineData("[GeneratedRegex(\"^a+$\")] public static partial Regex P { get; }", "return P.IsMatch(\"aa\");")]
    public async Task TheRegexGeneratorsMember_IsStillAccepted(string member, string use)
    {
        var source = $$"""
            using System.Text.RegularExpressions;
            using Verifiable.Contracts;

            namespace N
            {
                [Verifiable]
                public static partial class Q
                {
                    {{member}}

                    public static bool Get() { Spec.Ensures<bool>(r => r, "matches"); {{use}} }
                }
            }
            """;
        var generators = RegexModelTests.LoadSdkRegexGenerators().ToList();
        Assert.NotEmpty(generators);
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAndGeneratorsAsync(
            source, buildProperties: null, generators, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
