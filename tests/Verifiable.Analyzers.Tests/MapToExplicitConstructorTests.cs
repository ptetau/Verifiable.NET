using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: <c>[MapTo]</c> builds a type through an explicit constructor that stores each parameter in the property of the
/// same name (the first letter in either case), and through no constructor that stores it elsewhere or changes it.
/// </summary>
public class MapToExplicitConstructorTests
{
    private const string Store = "Low = low; High = high;";

    private static Task<ImmutableArray<Diagnostic>> Analyze(string target) =>
        AnalyzerTestHarness.AnalyzeAsync(
            $$"""
            using Verifiable.Contracts;
            namespace Sample;
            {{target}}
            [MapTo(typeof(Target))]
            public sealed record Source(int Low, int High);
            """,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001")
            .Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture)));

    private static string Target(string kind, string extra, string parameters, string body) =>
        $"[Verifiable] public {kind} Target {{ {extra} public Target({parameters}) {{ {body} }} public int Low {{ get; }} public int High {{ get; }} }}";

    [Theory]
    [InlineData("readonly record struct", "", "int low, int high", Store)]
    [InlineData("readonly struct", "", "int low, int high", "this.Low = low; this.High = high;")]
    [InlineData("readonly struct", "", "int Low, int High", "this.Low = Low; this.High = High;")]
    [InlineData("sealed record", "public Target() { }", "int low, int high", Store)]
    public async Task AConstructorThatStoresEachParameter_IsUsed(string kind, string extra, string parameters, string body)
    {
        var diags = await Analyze(Target(kind, extra, parameters, body));
        Assert.False(diags.Any(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error), Show(diags));
    }

    [Theory]
    // Stored in the other property, changed on the way, changed before it is stored, or overwritten.
    [InlineData("readonly record struct", "", "int low, int high", "Low = high; High = low;")]
    [InlineData("readonly struct", "", "int low, int high", "this.Low = low + 1; this.High = high;")]
    [InlineData("readonly struct", "", "int low, int high", "low = 0; Low = low; High = high;")]
    [InlineData("readonly struct", "", "int low, int high", "Low = low; High = high; Low = high;")]
    // Without `this.`, `Low = Low` assigns the parameter to itself.
    [InlineData("readonly struct", "", "int Low, int High", "Low = Low; High = High;")]
    [InlineData("sealed record", "public Target() { }", "int low, int high", "Low = low; High = low;")]
    public async Task AConstructorThatDoesNot_IsNotUsed(string kind, string extra, string parameters, string body)
    {
        var diags = await Analyze(Target(kind, extra, parameters, body));
        Assert.True(diags.Any(d => d.Id == "VER203"), Show(diags));
    }

    /// <summary>Where the parameterless constructor and the initializer can map every part, they still do.</summary>
    [Fact]
    public async Task SettableParts_AreStillSetByTheInitializer_AndProved()
    {
        var diags = await Analyze(
            """
            [Verifiable] public sealed record Target
            {
                public Target() { }
                public Target(int low, int high) { Low = low; High = high; }
                public int Low { get; init; }
                public int High { get; init; }
            }
            [Verifiable] public static class Caller
            {
                public static int Get(Source s)
                {
                    Spec.Ensures<int>(r => r == s.Low, "the value is mapped");
                    return s.ToTarget().Low;
                }
            }
            """);

        Assert.False(diags.Any(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error), Show(diags));
    }

    [Theory]
    // A part that may be null: the initializer route refuses it, and so does the constructor's, by the property.
    [InlineData("public Target() { } public Target(string? name) { Name = name; } public string Name { get; init; } = \"\";")]
    [InlineData("public Target() { } public Target(string? name) { Name = name; } public string Name { get; }")]
    // A constructor that chains to another, which may change what is stored.
    [InlineData("public Target() { } private Target(bool x) { } public Target(string? name) : this((name = \"\") == \"\") { Name = name; } public string? Name { get; }")]
    // A call that only looks like the construction check: it is generated for a type with a rule, which is no target.
    [InlineData("public Target() { } public Target(string? name) { Name = name; VerifiableEntry.Built(this); } public string? Name { get; }")]
    public async Task APartThatMayNotHoldTheSource_IsRefused(string members)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            $$"""
            #nullable enable
            using Verifiable.Contracts;
            namespace Sample;
            public static class VerifiableEntry { public static void Built(object o) { } }
            [Verifiable] public sealed record Target { {{members}} }
            [MapTo(typeof(Target))]
            public sealed record Source(string? Name);
            """,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

        Assert.True(diags.Any(d => d.Id == "VER203"), Show(diags));
    }
}
