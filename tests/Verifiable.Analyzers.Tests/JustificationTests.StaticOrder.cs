using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#366: a static read before it is set is never believed to hold a valid value.</summary>
public partial class JustificationTests
{
    private const string Ruled = "public sealed record Square(int Size); ";

    private const string Shell = "[Unverifiable] public static object Shell() => ";

    /// <summary>A static read before its initializer runs is <see langword="null"/> in proved code.</summary>
    [Theory]
    // The issue's program, and each way the read can be hidden.
    [InlineData("static readonly Square A = B; static readonly Square B = new(1); " + Shell + "A.Size;")]
    [InlineData("static Square A { get; } = B; static Square B { get; } = new(1); " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Get(); static readonly Square B = new(1); static Square Get() => B; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Got; static readonly Square B = new(1); static Square Got => B; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = new Square(B.Size); static readonly Square B = new(1); " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = ((Func<Square>)(() => B))(); static readonly Square B = new(1); " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Nested.C; static readonly Square B = new(1); static class Nested { public static readonly Square C = B; } " + Shell + "A.Size;")]
    public async Task AStaticReadBeforeItIsSet_IsRefused_AndItsProgramThrows(string members) =>
        await AssertRefusedAndThrows(Program(Ruled + Class(members)));

    [Fact]
    public async Task ACycleThroughAnotherType_IsRefused_AndItsProgramThrows() =>
        await AssertRefusedAndThrows(Program(Ruled + "[Verifiable] public static class Q { public static readonly Square C = P.A; } " +
            Class("public static readonly Square A = Q.C; " + Shell + "A.Size;")));

    /// <summary>C# gives the parts of a partial type no order, so a read of another part's static may run first.</summary>
    [Fact]
    public async Task AStaticOfAnotherPartOfAPartialType_IsRefused() =>
        Assert.Contains(await Refusals(Program(Ruled + "[Verifiable] public static partial class Q { static readonly Square B = new(1); } " +
            "public static partial class Q { static readonly Square A = B; public static int Use() => A.Size; }")),
            d => Is(d, "VER101", "Q.B"));

    [Theory]
    [InlineData("static readonly Square B = new(1); static readonly Square A = B; " + Shell + "A.Size;")]
    [InlineData("static readonly int A = B; static readonly int B = 1; " + Shell + "A;")]
    [InlineData("static readonly Square A = new(Size); const int Size = 2; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Make(); static readonly Square B = new(1); static Square Make() => new(3); " + Shell + "A.Size + B.Size;")]
    public async Task AStaticReadAfterItIsSet_IsAccepted(string members) => Assert.Empty(await Refusals(Program(Ruled + Class(members))));

    /// <summary>The same in a type that is not proved, which proved code reads: the read of it is refused.</summary>
    [Fact]
    public async Task AnUnprovedStaticConstructorThatReadsBeforeItSets_IsRefused_WhereProvedCodeReadsIt() =>
        await AssertRefusedAndThrows(Program(Ruled + "[Unverifiable] public static class Q { public static readonly Square A; static readonly Square B; static Q() { A = B; B = new(1); } } " +
            Class("static int Use() => Q.A.Size; " + Shell + "Use();")));

    private static async Task AssertRefusedAndThrows(string source)
    {
        Assert.NotEmpty(await Refusals(source).ConfigureAwait(false));
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness366", buildProperties: null, generators: null, extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("witness-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, n) => string.Equals(n.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var shell = context.LoadFromStream(pe).GetType("N.P", throwOnError: true)!.GetMethod("Shell")!;
        var thrown = Assert.ThrowsAny<Exception>(() => shell.Invoke(obj: null, parameters: null));
        while (thrown is TargetInvocationException or TypeInitializationException && thrown.InnerException is not null)
        {
            thrown = thrown.InnerException;
        }

        Assert.IsType<NullReferenceException>(thrown);
    }
}
