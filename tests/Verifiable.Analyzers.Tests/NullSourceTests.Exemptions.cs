using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>What may exempt a place from <c>VER008</c> (.NET's own symbols, never a name), what Razor writes, and local values that must not hang it.</summary>
public partial class NullSourceTests
{
    private const string RazorTree = "Microsoft.CodeAnalysis.Razor.Compiler/Microsoft.NET.Sdk.Razor.SourceGenerators.RazorSourceGenerator/Page_razor.g.cs";

    private static MetadataReference Blazor =>
        MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Components.ComponentBase).Assembly.Location);

    private static async Task<List<string>> ReportedTexts(params (string Path, string Source)[] sources) =>
        (await Reports(sources).ConfigureAwait(false))
            .Select(d => d.Location.SourceTree!.ToString().Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length))
            .ToList();

    /// <summary>The <c>VER008</c> reports; an error of C# in <paramref name="sources"/> fails the test.</summary>
    private static async Task<List<Diagnostic>> Reports(params (string Path, string Source)[] sources)
    {
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s.Source, new CSharpParseOptions(LanguageVersion.Preview), s.Path)).ToArray();
        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            trees,
            [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), Blazor],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var options = new AnalyzerOptions([], new AnalyzerTestHarness.DictionaryConfigOptionsProvider(InboundBoundaryCrossingTests.EnforceOpts));
        var diagnostics = await compilation.WithAnalyzers([new InboundBoundaryAnalyzer()], options).GetAllDiagnosticsAsync().ConfigureAwait(false);
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("AD", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        return diagnostics.Where(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal)).ToList();
    }

    [Theory]
    [InlineData("static void M(Box b) { string s = s; b.Name = s; }")]
    [InlineData("static void M(Box b) { string s = s!; b.Name = s; }")]
    [InlineData("static void M(Box b) { string s = t, t = s; b.Name = s; }")]
    public async Task ALocalMadeFromItself_DoesNotOverflow_AndIsNotTakenAsStated(string members) =>
        Assert.Contains("s", await Reported(members), StringComparer.Ordinal);

    private static string Chain(int length)
    {
        var body = new StringBuilder("static void M(Box b, List<string> list) { var a0 = \"x\";\n");
        for (var i = 1; i < length; i++)
        {
            body.Append("var a").Append(i).Append(" = a").Append(i - 1).Append("; list.Add(a").Append(i).Append(");\n");
        }

        return body.Append("b.Name = a").Append(length - 1).Append("; }").ToString();
    }

    [Fact]
    public async Task ALongChainOfLocals_IsReadInBoundedTime_AndTakenAsMayBeNullPastTheBound()
    {
        // Seconds when each member is read once; many minutes when each use reads the whole member again.
        var reported = await Task.Run(() => Reported(Chain(3000))).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Contains("a2999", reported, StringComparer.Ordinal);
        Assert.DoesNotContain("a20", reported, StringComparer.Ordinal);
    }

    private const string FakeAttributes = """
        namespace Fake { public sealed class MaybeNullAttribute : System.Attribute { } }
        namespace Fake.Diagnostics.CodeAnalysis { public sealed class AllowNullAttribute : System.Attribute { } public sealed class MaybeNullAttribute : System.Attribute { } }

        """;

    [Theory]
    [InlineData("[return: Fake.MaybeNull] static string M() => null!;")]
    [InlineData("[return: Fake.Diagnostics.CodeAnalysis.MaybeNull] static string M() => null!;")]
    [InlineData("[Fake.Diagnostics.CodeAnalysis.AllowNull] static string F = null!;")]
    [InlineData("static void Sink([Fake.Diagnostics.CodeAnalysis.AllowNull] string s) { } static void M() => Sink(null!);")]
    [InlineData("public sealed class C { [Fake.Diagnostics.CodeAnalysis.AllowNull] public string N { get => field; set => field = value ?? \"\"; } } static void M(C c) => c.N = null!;")]
    public async Task AHomeMadeAttributeOfTheSameName_ExemptsNothing(string members)
    {
        var diagnostics = await Analyze(Domain.Replace("namespace App;", "namespace App\n{\n", StringComparison.Ordinal) +
            "public static class Shell\n{\n" + members + "\n}\n}\n" + FakeAttributes);
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }

    [Theory]
    // MaybeNull speaks of what comes out, AllowNull of what goes in and cannot come out again.
    [InlineData("static void Sink([MaybeNull] string s) { } static void M() => Sink(null!);", "null!")]
    [InlineData("public sealed class Store([MaybeNull] string s) { public int N => s.Length; } static object M() => new Store(null!);", "null!")]
    [InlineData("public sealed class C { [AllowNull] public string N { get; set; } = \"\"; } static void M(C c) => c.N = null!;", "null!")]
    [InlineData("public sealed class C { [AllowNull] public string N = \"\"; } static void M(C c) => c.N = null!;", "null!")]
    [InlineData("public sealed class C { [AllowNull] public string N { get; set; } = null!; }", "null!")]
    [InlineData("public sealed record C([AllowNull] string N); static object M() => new C(null!);", "null!")]
    [InlineData("public sealed class C { string? _n; [AllowNull] public string N { get => _n; set => _n = value; } }", "_n")]
    [InlineData("public sealed class C { [AllowNull] public string N { get => null!; set { } } }", "null!")]
    public async Task ANullThatComesOutAgainAsNotNull_IsReported(string members, string at) =>
        Assert.Contains(at, await Reported(members), StringComparer.Ordinal);

    [Theory]
    [InlineData("public sealed class C { [MaybeNull] public string N { get; set; } = null!; } static void M(C c) => c.N = null!;")]
    [InlineData("public sealed class C { string? _n; [AllowNull] public string N { get => _n ?? \"\"; set => _n = value; } } static void M(C c) => c.N = null!;")]
    [InlineData("static void Sink([AllowNull] string s) { } static void M() => Sink(null!);")]
    [InlineData("static void M(System.IO.TextWriter w) => w.NewLine = null!;")]
    public async Task ANullThatNothingReadsAsNotNull_IsNotReported(string members)
    {
        var diagnostics = await Analyze(Domain + "public static class Shell\n{\n" + members + "\n}\n");
        // Errors of C# too: a member the references lack is reported by nothing.
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    private const string Component = """
        #nullable enable
        using Microsoft.AspNetCore.Components;

        """;

    [Theory]
    [InlineData("public sealed class P : ComponentBase { [Inject] public string S { get; set; } = null!; }")]
    [InlineData("public abstract class B : ComponentBase { } public sealed class P : B { [Inject] private string S { get; set; } = default!; }")]
    [InlineData("public sealed class P { [Inject] public string S { get; set; } = null!; }")]
    [InlineData("public sealed class P : ComponentBase { [Inject] public static string S { get; set; } = null!; }")]
    public async Task AnInjectedMemberStartedWithNull_IsReported(string source) =>
        Assert.Single(await ReportedTexts(("Page.cs", Component + source)));

    [Fact]
    public async Task AHomeMadeInjectAttribute_IsReportedToo()
    {
        const string fake = "namespace Microsoft.AspNetCore.Components { public sealed class InjectAttribute : System.Attribute { } }\n";
        var reported = await ReportedTexts(("Page.cs", Component + "public sealed class P : ComponentBase { [Inject] public string S { get; set; } = null!; }\n"), ("Fake.cs", fake));
        Assert.Single(reported);
    }

    // What the Razor compiler writes for `@bind`: outside every `#line` mapping.
    private const string Bound = "__value => box.Name = __value";

    private static string Page(string before, string binder) =>
        "#nullable enable\nusing Microsoft.AspNetCore.Components;\n" +
        "public sealed class Box { public string Name { get; set; } = \"\"; }\npublic sealed record Item(int Id);\n" +
        "public sealed class Cart { public Item Item { get; set; } = new(1); }\n" +
        "public sealed class Page { Box box = new(); Cart cart = new(); void M(object o) {\n" +
        before + "\n#nullable disable\n" + binder + "\n#nullable restore\n} }";

    [Theory]
    [InlineData(RazorTree, "#line default\n#line hidden")]
    [InlineData("/app/obj/Debug/net10.0/" + RazorTree, "#line default\n#line hidden")]
    [InlineData(RazorTree, "#line 3 \"/app/Page.razor\"")]
    [InlineData("/app/Page.cs", "")]
    [InlineData("/app/Page_razor.g.cs", "#line hidden")]
    public async Task TheSetterOfABinder_IsReported_WhereverItIsWritten(string path, string before)
    {
        var page = Page(before, "EventCallback.Factory.CreateBinder(o, " + Bound + ", box.Name);");
        Assert.Single(await ReportedTexts((path, page)));
    }

    [Theory]
    [InlineData("EventCallback.Factory.CreateBinder(o, (string? v) => box.Name = v!, \"x\");")]
    [InlineData("EventCallback.Factory.CreateBinder(o, (Item? v) => cart.Item = v!, new Item(1));")]
    public async Task AHandWrittenBinder_IsReported(string binder) =>
        Assert.Contains("v!", await ReportedTexts(("/app/Page.cs", Page("", binder))), StringComparer.Ordinal);

    [Theory]
    [InlineData("public sealed partial class P : ComponentBase { [Inject] private string S { get; set; } = default!; }",
        "[Inject] public required string S { get; set; }")]
    [InlineData("public sealed class Box { public string Name = \"\"; } public sealed class P { object M(Box box) => EventCallback.Factory.CreateBinder(this, (string? v) => box.Name = v!, box.Name); }",
        "@bind:get=\"box.Name\" @bind:set=\"v => box.Name = v ?? string.Empty\"")]
    public async Task AReportOnWhatRazorWrites_SaysWhatToWriteInstead(string source, string way)
    {
        var report = Assert.Single(await Reports(("Page.cs", Component + source)));
        var message = report.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(way, string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v")]
    [InlineData("v1")]
    public async Task TheBindSetterSuggested_CompilesWhereTheTargetUsesItsParameterName(string item)
    {
        var declared = Component + "public sealed class Box { public string Name = \"\"; public string[] All = []; }\n";
        var source = declared + "public sealed class P : ComponentBase { void M(Box[] list) { foreach (var " + item + " in list) " +
            "EventCallback.Factory.CreateBinder(this, (string? x) => " + item + ".Name = x!, " + item + ".Name); } }";
        var message = Assert.Single(await Reports(("Page.cs", source))).GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        var suggested = message.Split("@bind:set=\"")[1].Split('"')[0];

        var written = declared + "public static class Q { static void M(Box[] list) { foreach (var " + item + " in list) " +
            "{ System.Action<string?> set = " + suggested + "; set(null); } } }";
        Assert.Empty(await Reports(("Page.cs", written)));
    }

    [Fact]
    public async Task AReportOnAnInjectedMember_SaysWhatToWriteForALineInImports()
    {
        const string source = "public sealed partial class P : ComponentBase { [Inject] private string S { get; set; } = default!; }";
        var message = Assert.Single(await Reports(("Page.cs", Component + source))).GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("`_Imports.razor` cannot hold `@code`", message, StringComparison.Ordinal);
        Assert.Contains("base class", message, StringComparison.Ordinal);
    }

    // What the Razor compiler writes for the ways forward, as a real Razor build gave it.
    [Theory]
    [InlineData("public sealed class P : ComponentBase { [Inject] public required string S { get; set; } }")]
    [InlineData("public sealed class P : ComponentBase { private string _t = \"\"; object M() => EventCallback.Factory.CreateBinder(this, " +
        "Microsoft.AspNetCore.Components.CompilerServices.RuntimeHelpers.CreateInferredBindSetter(callback: v => _t = v ?? string.Empty, value: _t), _t); }")]
    [InlineData("public sealed class P : ComponentBase { private string? _t = \"\"; object M() => EventCallback.Factory.CreateBinder(this, __value => _t = __value, _t); }")]
    public async Task TheWaysForwardOfARazorReport_AreNotReported(string source) =>
        Assert.Empty(await ReportedTexts(("Page.cs", Component + source)));
}
