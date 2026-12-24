using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: every way checked code writes the <see langword="default"/> of an alias struct, one row each. The rule admits the
/// default value, so no proof refuses it for that. A row is refused by <c>VER008</c>, refused by another rule, or out of reach.
/// A default made inside a generic body is <see cref="GenericAliasDefaultTests"/>.
/// </summary>
public class AliasDefaultTests
{
    private const string Prefix = """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;
        [assembly: Verifiable]
        [TypeAlias<int>("Not negative.")] public readonly partial record struct N { public static bool IsValid(int v) => v >= 0; }
        public readonly record struct W(N Item);
        public static class Sink { public static int Take(N n) => n.Value; }

        """;

    public enum Form
    {
        Literal, Typed, Comparison, New, TargetTypedNew, OptionalParameter, OptionalParameterConstructed, OmittedArgument,
        ClassAutoPropertyUnset, ClassInitPropertyUnset, ConstructorLeavesMemberUnset, StaticUnset, TryFromOut, TryGetValueOut,
        FirstOrDefault, ElementAtOrDefault, DictionaryGetValueOrDefault, NullableGetValueOrDefault, NewArray, ImmutableArrayBuilder,
        StackAlloc, ArrayResize, Tuple, TupleWritten, HoldingStruct, HoldingStructLiteral, HoldingStructConstructed, FrameworkStruct,
        ThisAssigned, GenericTypeUnset, WithValue, Activator, UninitializedObject, HoldingStructEmptyInitializer,
        HoldingStructBareInitializer, HoldingStructPartInitializer,
    }

    /// <summary>Per form: its program, the way <c>VER008</c> names, or else the rule that refuses it, or null for out of reach.</summary>
    private static readonly Dictionary<Form, (string Body, string? Way, string? Other)> Rows = new()
    {
        [Form.Literal] = Value("public static class C { public static N F() => default; }"),
        [Form.Typed] = Value("public static class C { public static N F() => default(N); }"),
        [Form.Comparison] = Value("public static class C { public static bool F(N n) => n == default; }"),
        [Form.New] = Ctor("public static class C { public static N F() => new N(); }"),
        [Form.TargetTypedNew] = Ctor("public static class C { public static N F() { N n = new(); return n; } }"),
        [Form.OptionalParameter] = Value("public static class C { public static int F(N n = default) => n.Value; }"),
        [Form.OptionalParameterConstructed] = Ctor("public static class C { public static int F(N n = new()) => n.Value; }"),
        [Form.OmittedArgument] = Value("public static class C { public static int F(N n = default) => n.Value; public static int G() => F(); }"),
        [Form.ClassAutoPropertyUnset] = Ctor("public sealed record H { public N P { get; } } public static class C { public static int F() => new H().P.Value; }"),
        [Form.ClassInitPropertyUnset] = Ctor("public sealed record H { public N P { get; init; } } public static class C { public static int F() => new H().P.Value; }"),
        [Form.ConstructorLeavesMemberUnset] = Unset("public sealed record H { public H(int x) { } public N P { get; init; } }"),
        [Form.StaticUnset] = Unset("public static class C { public static N P { get; } public static int F() => P.Value; }"),
        // An out value: whether it is the default depends on the path. The prover assumes nothing about it.
        [Form.TryFromOut] = By("VER102", "public static class C { public static int F(int x) { N.TryFrom(x, out var n); return Sink.Take(n); } }"),
        [Form.TryGetValueOut] = By("VER102", "public static class C { public static int F(ImmutableDictionary<int, N> d) { d.TryGetValue(1, out var n); return n.Value; } }"),
        [Form.FirstOrDefault] = OrDefault("public static class C { public static N F(ImmutableArray<N> a) => a.FirstOrDefault(); }"),
        [Form.ElementAtOrDefault] = OrDefault("public static class C { public static N F(ImmutableArray<N> a) => a.ElementAtOrDefault(3); }"),
        [Form.DictionaryGetValueOrDefault] = OrDefault("public static class C { public static N F(ImmutableDictionary<int, N> d) => d.GetValueOrDefault(3); }"),
        [Form.NullableGetValueOrDefault] = OrDefault("public static class C { public static N F(N? a) => a.GetValueOrDefault(); }"),
        [Form.NewArray] = By("VER002", "public static class C { public static int F() { var a = new N[2]; return a[0].Value; } }"),
        [Form.ImmutableArrayBuilder] = By("VER006", "public static class C { public static N F() { var b = ImmutableArray.CreateBuilder<N>(2); b.Count = 2; return b[0]; } }"),
        [Form.StackAlloc] = By("VER002", "public static class C { public static int F() { System.Span<N> s = stackalloc N[2]; return s[0].Value; } }"),
        [Form.ArrayResize] = By("VER006", "public static class C { public static int F() { var a = new N[0]; Array.Resize(ref a, 2); return a[0].Value; } }"),
        [Form.Tuple] = Value("public static class C { public static (N, int) F() => default; }"),
        [Form.TupleWritten] = Value("public static class C { public static int F() { (N a, int b) t = default; return t.a.Value; } }"),
        [Form.HoldingStruct] = Value("public static class C { public static int F() { var w = default(W); return w.Item.Value; } }"),
        [Form.HoldingStructLiteral] = Value("public static class C { public static W F() => default; }"),
        [Form.HoldingStructConstructed] = Ctor("public static class C { public static int F() => new W().Item.Value; }"),
        [Form.HoldingStructEmptyInitializer] = Ctor("public static class C { public static W F() => new W() { }; }"),
        [Form.HoldingStructBareInitializer] = Ctor("public static class C { public static W F() => new W { }; }"),
        [Form.HoldingStructPartInitializer] = Ctor("public record struct H(N P, int X); public static class C { public static H F() => new H { X = 1 }; }"),
        [Form.FrameworkStruct] = Value("public static class C { public static KeyValuePair<N, int> F() => default; }"),
        [Form.ThisAssigned] = Value("public readonly partial record struct H { public N P { get; } public H(int x) { this = default; } }"),
        [Form.GenericTypeUnset] = Ctor("public sealed record Box<T> { public T? P { get; init; } } public static class C { public static N F() => new Box<N>().P; }"),
        // A write of Value in the type's own part (AliasValueWriteTests).
        [Form.WithValue] = By("VER008", "public readonly partial record struct N { public N Bad() => this with { Value = -1 }; }"),
        [Form.Activator] = By("VER006", "public static class C { public static N F() => Activator.CreateInstance<N>(); }"),
        [Form.UninitializedObject] = By("VER006", "public static class C { public static object F() => System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(N)); }"),
    };

    private static (string, string?, string?) Value(string body) => (body, nameof(AliasDefaultWay.Value), null);

    private static (string, string?, string?) Ctor(string body) => (body, nameof(AliasDefaultWay.ImplicitConstructor), null);

    private static (string, string?, string?) Unset(string body) => (body, nameof(AliasDefaultWay.UnsetMember), null);

    private static (string, string?, string?) OrDefault(string body) => (body, nameof(AliasDefaultWay.OrDefaultCall), null);

    private static (string, string?, string?) By(string rule, string body) => (body, null, rule);

    public static TheoryData<Form> Forms => [.. Enum.GetValues<Form>()];

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task EveryFormIsRefused(Form form)
    {
        var (body, way, other) = Rows[form];
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Prefix + body, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer());

        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        if (way is null)
        {
            Assert.Contains(diags, d => string.Equals(d.Id, other, StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        }
        else
        {
            Assert.Contains(diags, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && string.Equals(d.Properties["Way"], way, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void EveryFormAndEveryWayHasARow()
    {
        Assert.Equal(Enum.GetValues<Form>(), Rows.Keys.Order(Comparer<Form>.Default));
        Assert.Empty(Enum.GetNames<AliasDefaultWay>().Except(Rows.Values.Select(r => r.Way), StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("public static class C { public static N F() => N.From(0); public static N? G() => default; public static ImmutableArray<N> H() => default; }")]
    [InlineData("public static class C { public static N F(ImmutableDictionary<int, N> d) => d.GetValueOrDefault(3, N.From(1)); }")]
    [InlineData("public sealed record H { public N P { get; init; } } public static class C { public static H F() => new H { P = N.From(1) }; }")]
    [InlineData("public sealed record Box<T>(T P); public static class C { public static Box<N> F(N n) => new Box<N>(n); }")]
    [InlineData("[Unverifiable] public static class C { public static N F() => default; public static W G() => new W(); }")]
    [InlineData("[VerifiableCandidate] public static class C { public static W F() => default; }")]
    [InlineData("public record struct H(N P, int X); public static class C { public static H F(N n) => new H { P = n }; }")]
    public async Task OtherCodeIsNotRefused(string body)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Prefix + body, new InboundBoundaryAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER008");
    }

    /// <summary>The generic body is not walked: a source-referenced project's member is not read at all.</summary>
    [Fact]
    public async Task ASourceReferencedGenericMember_DoesNotCrashTheAnalyzer()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(
            "public static class G { public static T Make<T>() => default!; }", "GenericSource", buildProperties: null, generators: null, extraReferences: null);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Prefix + "public static class C { public static N F() => G.Make<N>(); }",
            [library.ToMetadataReference()], buildProperties: null, extraGenerators: null, new InboundBoundaryAnalyzer());

        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
    }

    /// <summary>A library's private field is not imported: its property stands for it.</summary>
    [Fact]
    public async Task ALibraryStructThatHoldsAnAlias_IsRefused()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(
            Prefix + "public readonly struct Held { public Held(N item) { Item = item; } public N Item { get; } }", "HeldLib");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            "using Verifiable.Contracts; [Verifiable] public static class App { public static Held F() => default; }",
            [library], buildProperties: null, extraGenerators: null, new InboundBoundaryAnalyzer());

        Assert.Contains(diags, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }
}
