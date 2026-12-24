using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: <see cref="AliasDefaults"/> does not look inside a generic body. A default made there is held by the prover, which
/// must not believe that what a generic member makes of its type parameter keeps the alias's rule. Here the rule refuses the
/// default value, so a program that relies on such a value must not be proved.
/// </summary>
public class GenericAliasDefaultTests
{
    private const string Alias = """
        using Verifiable.Contracts;
        [assembly: Verifiable]
        [TypeAlias<int>("Positive.")] public readonly partial record struct N { public static bool IsValid(int v) => v > 0; }

        """;

    public enum Way
    {
        Default, New, SecondGenericType, Property, StaticAutoProperty, StaticReadOnly, ConstructorSets, NullableValueOrDefault,
        TuplePart, Operator, InterfaceMember,
    }

    /// <summary>Per way: the generic members, and the proved expression of an <c>N</c> whose <c>Value</c> is relied on.</summary>
    private static readonly Dictionary<Way, (string Generic, string Expression)> Ways = new()
    {
        [Way.Default] = ("public static class G { public static T F<T>() => default!; }", "G.F<N>()"),
        [Way.New] = ("public static class G { public static T F<T>() where T : new() => new T(); }", "G.F<N>()"),
        [Way.SecondGenericType] = ("public static class B<T> { public static T F() => default!; } public static class A<T> { public static T F() => B<T>.F(); }", "A<N>.F()"),
        [Way.Property] = ("public static class G<T> { public static T P => default!; }", "G<N>.P"),
        [Way.StaticAutoProperty] = ("public static class G<T> { public static T? P { get; } }", "G<N>.P"),
        [Way.StaticReadOnly] = ("public static class G<T> { public static readonly T V = default!; }", "G<N>.V"),
        [Way.ConstructorSets] = ("public sealed class Box<T> { public Box() { V = default!; } public T V { get; } }", "new Box<N>().V"),
        [Way.NullableValueOrDefault] = ("public static class G { public static T F<T>() where T : struct { T? x = null; return x.GetValueOrDefault(); } }", "G.F<N>()"),
        [Way.TuplePart] = ("public static class G { public static T F<T>() => default((T, int)).Item1; }", "G.F<N>()"),
        [Way.Operator] = ("public sealed record Box<T> { public static T operator !(Box<T> box) => default!; }", "(!new Box<N>())"),
        [Way.InterfaceMember] = ("public interface IMake<T> { T Make(); } public sealed record Maker<T> : IMake<T> { public T Make() => default!; }", "((IMake<N>)new Maker<N>()).Make()"),
    };

    public static TheoryData<Way> AllWays => [.. Enum.GetValues<Way>()];

    private static string Reader(string expression) =>
        "public static class C { public static int Read() { Spec.Ensures<int>(r => r > 0); return " + expression + ".Value; } }";

    [Theory]
    [MemberData(nameof(AllWays))]
    public async Task WhatAGenericMemberMakes_IsNotBelieved(Way way)
    {
        var (generic, expression) = Ways[way];
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Alias + generic + Reader(expression), Analyzers());

        AssertRefused(diags);
    }

    /// <summary>The control: a generic member that hands on the value it is given is proved.</summary>
    [Fact]
    public async Task AValueHandedThroughAGenericMember_IsProved()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            Alias + "public static class G { public static T F<T>(T value) => value; }" + Reader("G.F<N>(N.From(1))"), Analyzers());

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    private const string Library = "using Verifiable.Contracts; [assembly: Verifiable] public static class G { public static T F<T>() => default!; }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatALibrarysGenericMemberMakes_IsNotBelieved(bool sourceReferenced)
    {
        var compiled = AnalyzerTestHarness.LibraryCompilation(Library, "GenericLib", buildProperties: null, generators: null, extraReferences: null);
        using var image = new MemoryStream();
        Assert.True(compiled.Emit(image).Success);
        var reference = sourceReferenced ? compiled.ToMetadataReference() : (MetadataReference)MetadataReference.CreateFromImage(image.ToArray());

        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Alias + Reader("G.F<N>()"), [reference], buildProperties: null, extraGenerators: null, Analyzers());

        AssertRefused(diags);
    }

    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() =>
        [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer()];

    private static void AssertRefused(IEnumerable<Diagnostic> diags)
    {
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, d => d.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.NotEmpty(errors);
    }
}
