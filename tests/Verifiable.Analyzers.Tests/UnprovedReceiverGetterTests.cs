using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #364: a getter's body is proved as if <c>this</c> keeps its type's rules, so a getter that runs on a value whose rules were
/// never proved (<c>G.F&lt;M&gt;()</c>, a default <c>M</c>) is refused, as a method call on it is. Each program of
/// <see cref="Refused"/> throws when it runs.
/// </summary>
public class UnprovedReceiverGetterTests
{
    private const string Types = """
        [TypeAlias<int>("p")] public readonly partial record struct M
        {
            public static bool IsValid(int v) => v > 0;
            public int Inv { get { var v = Value; return 100 / v; } }
            public int Short => 100 / Value;
            public int this[int k] { get { var v = Value; return k / v; } }
            public int Promised { get { Spec.Ensures<int>(r => r >= 0, "r"); var v = Value; return 100 / v; } }
            public int Zero() => 100 / Value;
            public int Raw => Value;
        }
        public sealed record R
        {
            public int N { get; init; }
            [Invariant("n")] public bool Ok() => N > 0;
            public int Inv { get { var v = N; return 100 / v; } }
        }
        public readonly record struct S
        {
            public int N { get; init; }
            [Invariant("n")] public bool Ok() => N > 0;
            public int Inv { get { var v = N; return 100 / v; } }
        }
        public readonly record struct Holds(M P)
        {
            public int Inv { get { var v = P.Value; return 100 / v; } }
        }
        public readonly record struct Box<T>(M P, T Item)
        {
            public int Inv { get { var v = P.Value; return 100 / v; } }
        }
        public sealed record Outer(M P);
        public interface IInv { int Inv { get; } }
        public readonly record struct Impl : IInv
        {
            public int N { get; init; }
            [Invariant("n")] public bool Ok() => N > 0;
            public int Inv { get { var v = N; return 100 / v; } }
        }
        public record Open
        {
            public M P { get; init; }
            public virtual int Inv { get { var v = P.Value; return 100 / v; } }
        }
        public sealed record Shut : Open
        {
            public override int Inv { get { var v = P.Value; return 100 / v; } }
        }
        public static class G
        {
            public static T F<T>() where T : struct => default;
        }
        """;

    private static readonly (string Name, string Body)[] Refused =
    [
        ("Direct", "return G.F<M>().Inv;"),
        ("Local", "var m = G.F<M>(); return m.Inv;"),
        ("ExpressionBodied", "return G.F<M>().Short;"),
        ("Pattern", "return G.F<M>() is { Inv: > 0 } ? 1 : 0;"),
        ("NestedPattern", "var h = G.F<Holds>(); return h is { P: { Inv: > 0 } } ? 1 : 0;"),
        ("PositionalPattern", "var h = (G.F<M>(), 1); return h is ({ Inv: > 0 }, 1) ? 1 : 0;"),
        ("Indexer", "return G.F<M>()[1];"),
        ("WithEnsures", "return G.F<M>().Promised;"),
        ("Conditional", "M? m = G.F<M>(); return m?.Inv ?? 1;"),
        ("WithClause", "var s = G.F<S>() with { }; return s.Inv;"),
        ("Generic", "return G.F<Box<int>>().Inv;"),
        ("InvariantStruct", "return G.F<S>().Inv;"),
        ("HoldsAlias", "return G.F<Holds>().Inv;"),
        ("HeldPart", "return G.F<Holds>().P.Inv;"),
        ("Interface", "IInv i = G.F<Impl>(); return i.Inv;"),
        ("Sealed", "var s = new Shut { P = G.F<M>() }; return s.Inv;"),
        ("Method", "return G.F<M>().Zero();"),
        ("Stored", "Spec.Ensures<int>(r => r > 0, \"r\"); return G.F<M>().Raw;"),
        ("InvariantRecordClass", "var r = new R(); return r.Inv;"),
    ];

    private static readonly (string Name, string Parameters, string Body)[] Kept =
    [
        ("Direct", "M m", "return m.Inv;"),
        ("Short", "M m", "return m.Short;"),
        ("Indexer", "M m", "return m[1];"),
        ("Ensured", "M m", "return m.Promised;"),
        ("Pattern", "M m", "return m is { Inv: > 0 } ? 1 : 0;"),
        ("FromValue", "", "var m = M.From(5); return m.Inv;"),
        ("New", "", "var r = new R { N = 2 }; return r.Inv;"),
        ("Result", "", "return Make().Inv;"),
        ("Field", "Outer o", "return o.P.Inv;"),
        ("Record", "R r", "return r.Inv;"),
        ("Struct", "S s", "return s.Inv;"),
        ("Holder", "Holds h", "return h.Inv;"),
        ("Held", "Holds h", "return h.P.Inv;"),
        ("InSpec", "M m", "Spec.Ensures<int>(r => r == m.Short, \"r\"); return m.Short;"),
    ];

    private static string Source(IEnumerable<(string Name, string Parameters, string Body)> methods) => $$"""
        #nullable enable
        using Verifiable.Contracts;
        [assembly: Verifiable]
        {{Types}}
        public static class App
        {
            public static M Make() => M.From(1);
        {{string.Join('\n', methods.Select(m => $"    public static int {m.Name}({m.Parameters}) {{ {m.Body} }}"))}}
        }
        """;

    private static async Task<List<string>> Errors(string source, params MetadataReference[] references)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        var lines = source.Split('\n');
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id} {lines[d.Location.GetLineSpan().StartLinePosition.Line].Trim()} :: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")
            .ToList();
    }

    [Fact]
    public async Task AGetterOnAnUnprovedReceiver_IsRefused()
    {
        var errors = await Errors(Source(Refused.Select(c => (c.Name, "", c.Body))));
        var accepted = Refused.Where(c => !errors.Exists(e => e.Contains($" of App.{c.Name} ", StringComparison.Ordinal) || e.Contains($" int {c.Name}(", StringComparison.Ordinal))).Select(c => c.Name);
        Assert.True(!accepted.Any(), "accepted: " + string.Join(", ", accepted) + "\n" + string.Join('\n', errors));
    }

    [Fact]
    public void EachRefusedProgram_ThrowsWhenItRuns()
    {
        using var image = new MemoryStream();
        var emitted = AnalyzerTestHarness.LibraryCompilation(Source(Refused.Select(c => (c.Name, "", c.Body))), "Unproved", buildProperties: null, generators: null, extraReferences: null).Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        var app = new AssemblyLoadContext("unproved-" + Guid.NewGuid().ToString("N"), isCollectible: true).LoadFromStream(image).GetType("App")!;
        var ran = new List<string>();
        foreach (var (name, _) in Refused)
        {
            if (string.Equals(name, "Stored", StringComparison.Ordinal))
            {
                Assert.Equal(0, app.GetMethod(name)!.Invoke(obj: null, parameters: null));
                continue;
            }

            try
            {
                app.GetMethod(name)!.Invoke(obj: null, parameters: null);
                ran.Add(name);
            }
            catch (TargetInvocationException e) when (e.InnerException is DivideByZeroException)
            {
                // The witness.
            }
        }

        Assert.Empty(ran);
    }

    [Fact]
    public async Task AGetterOnAProvedReceiver_StaysProved() => Assert.Empty(await Errors(Source(Kept)));

    [Fact]
    public async Task AcrossTwoVerifiedAssemblies()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference($"#nullable enable\nusing Verifiable.Contracts;\n[assembly: Verifiable]\n{Types}", "Lib");
        const string Head = "#nullable enable\nusing Verifiable.Contracts;\n[assembly: Verifiable]\npublic static class App\n{\n";
        var refused = await Errors(Head + "public static int Direct() => G.F<M>().Inv;\npublic static int Pattern() => G.F<M>() is { Inv: > 0 } ? 1 : 0;\n}", library);
        Assert.Contains(refused, e => e.Contains(" of App.Direct ", StringComparison.Ordinal));
        Assert.Contains(refused, e => e.Contains(" of App.Pattern ", StringComparison.Ordinal));
        Assert.Empty(await Errors(Head + "public static int Parameter(M m) => m.Inv;\npublic static int FromValue() => M.From(2).Inv;\n}", library));
    }
}
