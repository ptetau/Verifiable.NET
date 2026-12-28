using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary><c>VER008</c> where code that is not proved makes a null into a place that says it is not null (#364).</summary>
public class NullSourceTests
{
    private const string Domain = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using Verifiable.Contracts;

        namespace App;

        public sealed record R(string Name);

        public sealed class Box
        {
            public string Name { get; set; } = "";
            public string? Note { get; set; }
            [AllowNull] public string Lax { get => field; set => field = value ?? ""; }
            public string[] Items { get; set; } = [];
        }

        public sealed record Item(int Id);

        public sealed record Holder(Item Item);

        [Verifiable]
        public static class Proved
        {
            public static int Read(Item item) => item.Id;
        }

        """;

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source) =>
        AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());

    private static async Task<List<string>> Reported(string members, string prefix = "")
    {
        var source = Domain + prefix + "public static class Shell\n{\n" + members + "\n}\n";
        var diagnostics = await Analyze(source).ConfigureAwait(false);
        return diagnostics.Where(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal))
            .Select(d => source.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length))
            .ToList();
    }

    [Theory]
    [InlineData("static object M() => new R(null!);", "null!")]
    [InlineData("static object M() => new R(null);", "null")]
    [InlineData("static object M() => new R((default)!);", "(default)!")]
    [InlineData("static void M(List<string> list, string? s) => list.Add(s!);", "s!")]
    // After `!` C# says nothing, so a `!` that is not needed is reported too: take it off.
    [InlineData("static void M(Box b, string? s) { if (s is not null) b.Name = s!; }", "s!")]
    [InlineData("static void M(Box b) => b.Name = null!;", "null!")]
    [InlineData("static object M() => new Box { Name = null! };", "null!")]
    [InlineData("static object M(R r) => r with { Name = null! };", "null!")]
    [InlineData("static object M(Dictionary<string, string> d) => new Box { Name = d.GetValueOrDefault(\"k\")! };", "d.GetValueOrDefault(\"k\")!")]
    [InlineData("static void M(Box b, bool f) => b.Name = f ? \"a\" : null!;", "f ? \"a\" : null!")]
    [InlineData("static void M(Box b) { string s = null!; b.Name = s; }", "s")]
    [InlineData("static void M(Box b) => b.Name ??= null!;", "null!")]
    [InlineData("static void M(Box b) => (b.Name, b.Note) = (null!, null);", "null!")]
    [InlineData("static void M(Box b) => b.Items[0] = null!;", "null!")]
    [InlineData("static object M() => new string[] { \"a\", null! };", "null!")]
    [InlineData("static List<string> M() => [null!];", "null!")]
    [InlineData("static void M(List<string> list) => list.Add(null!);", "null!")]
    [InlineData("static object M() => new List<string> { null! };", "null!")]
    [InlineData("static object M() => new Dictionary<int, string> { [1] = null! };", "null!")]
    [InlineData("static (string, int) M() => (null!, 1);", "null!")]
    [InlineData("static string M() => null!;", "null!")]
    [InlineData("static async System.Threading.Tasks.Task<string> M() { await System.Threading.Tasks.Task.Yield(); return null!; }", "null!")]
    [InlineData("static IEnumerable<string> M() { yield return null!; }", "null!")]
    [InlineData("static void Sink(string s) { } static void M() => Sink(null!);", "null!")]
    [InlineData("static object M() { var a = new string[1]; return a; }", "new string[1]")]
    [InlineData("static object M(int n) => new string[n][];", "new string[n][]")]
    [InlineData("static int M() => Proved.Read((new Item[1])[0]);", "new Item[1]")]
    public async Task ANullMadeIntoAPlace_IsReportedThere(string members, string at) =>
        Assert.Contains(at, await Reported(members), StringComparer.Ordinal);

    [Theory]
    [InlineData("static string M() => null!;")]
    [InlineData("static object M() => new R(null!);")]
    public async Task ItIsReportedOnce(string members) => Assert.Single(await Reported(members));

    [Theory]
    [InlineData("static void M(Box b) => b.Note = null;")]
    [InlineData("static void M(Box b) => b.Lax = null!;")]
    [InlineData("static void M(Box b, string s) => b.Name = s;")]
    [InlineData("static object M(Dictionary<string, string> d) => new Box { Name = d[\"k\"] };")]
    [InlineData("static object M(string? s) => new R(s ?? \"\");")]
    [InlineData("static object M() => new string[] { \"a\", \"b\" };")]
    [InlineData("static object M() => new string[0];")]
    [InlineData("static object M(int n) => new string?[n];")]
    [InlineData("static object M(int n) => new int[n];")]
    [InlineData("static object M() => new List<string?> { null };")]
    [InlineData("static string? M() => null;")]
    [InlineData("[return: MaybeNull] static string M() => null!;")]
    [InlineData("static object M() => System.Reflection.Assembly.Load((string)null!);")]
    [InlineData("static void Sink(string? s) { } static void M() => Sink(null);")]
    [InlineData("static void M(out string s) => s = \"\";")]
    [InlineData("static void M(List<string> list, string s) => list.Add(s);")]
    public async Task WhatMakesNoNull_IsNotReported(string members) => Assert.Empty(await Reported(members));

    [Theory]
    [InlineData("static void M(App.Box b) => b.Name = null;", "null")]
    [InlineData("static void M(App.Box b, string s) => b.Name = s;", "s")]
    [InlineData("static object M(string s) => new App.R(s);", "s")]
    [InlineData("static object M() => new string[] { null };", "null")]
    [InlineData("static void M(System.Collections.Generic.List<string> l) => l.Add(null);", "null")]
    public async Task WhereAnnotationsAreOff_AWriteIntoAPartIsReported(string member, string at)
    {
        var diagnostics = await Analyze(Domain + "#nullable disable\npublic static class Off\n{\n" + member + "\n}\n");
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal) &&
            string.Equals(d.Location.SourceTree!.ToString().Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length), at, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhereAnnotationsAreOff_ItsOwnMembersSayNothing()
    {
        var diagnostics = await Analyze(Domain + "#nullable disable\npublic class Off\n{\n public string Name; void M() => Name = null;\n}\n");
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProvedCodeIsLeftToTheProver() =>
        Assert.Empty(await Reported("static int M() => 1;", "[Verifiable] public static class P { static string[] N(int n) => new string[n]; }\n"));

    [Fact]
    public async Task ANullBehindBang_PassedForATypeParameter_IsReported()
    {
        const string proved = "[Verifiable] public static class Generic { public static int Length<T>(T value) where T : class => value.ToString()!.Length; }\n";
        var diagnostics = await Analyze(Domain + proved + "public static class Shell { static int M(string? s) => Generic.Length<string>(s!); }");
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Microsoft.AspNetCore.Components", 0)]
    [InlineData("NotBlazor", 1)]
    public async Task WhatBlazorsBindWritesBack_IsNotReported_AndOnlyBlazors(string assembly, int reports)
    {
        var binder = AnalyzerTestHarness.CompileLibraryReference(
            "#nullable enable\nnamespace Microsoft.AspNetCore.Components { public static class EventCallbackFactoryBinderExtensions { public static void CreateBinder(object receiver, System.Action<string?> setter) { } } }",
            assembly);
        var source = Domain + "#nullable disable\npublic class Page {\n#nullable enable\nstring _title = \"\";\n#nullable disable\nvoid M() => Microsoft.AspNetCore.Components.EventCallbackFactoryBinderExtensions.CreateBinder(this, v => _title = v); }";
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [binder], InboundBoundaryCrossingTests.EnforceOpts, extraGenerators: null, new InboundBoundaryAnalyzer());
        Assert.Equal(reports, diagnostics.Count(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AMemberStartedWithNull_IsReported_AndTheWaysForwardCompile()
    {
        const string members = """
            public sealed class Dto { public string Name { get; set; } = null!; }
            public static object M(int n) => new string[n];
            """;
        var source = Domain + "public static class Shell\n{\n" + members + "\n}\n";
        var reports = (await Analyze(source)).Where(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal)).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(2, reports.Count);
        Assert.Contains(reports, m => m.Contains("?? throw new System.InvalidOperationException(\"missing value\")", StringComparison.Ordinal) && m.Contains("required", StringComparison.Ordinal));
        Assert.Contains(reports, m => m.Contains("new string?[n]", StringComparison.Ordinal) && m.Contains("System.Linq.Enumerable.Range(0, n).Select(i => ", StringComparison.Ordinal));

        // Each suggestion, as written.
        const string fixes = """
            public sealed class Required { public required string Name { get; set; } }
            public sealed class Nullable { public string? Name { get; set; } }
            public static object Thrown(Box b, string? s) => b.Name = s ?? throw new System.InvalidOperationException("missing value");
            public static object Empty(int n) => new string?[n];
            public static void Unsuppressed(Box b, string? s) { if (s is not null) b.Name = s; }
            public static object Initialized() => new string[] { "a" };
            public static object Filled(int n) => System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, n), i => ""));
            """;
        var fixedDiagnostics = await Analyze(Domain + "public static class Shell\n{\n" + fixes + "\n}\n");
        Assert.DoesNotContain(fixedDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
