using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// An <c>[Invariant]</c> over the items of a <c>ReadOnlyMemory&lt;T&gt;</c> (or another view of memory) holds only until the
/// array under the view is changed, which code outside the verified code can do at any time after the value is checked
/// (#323). Such an invariant is refused (<c>VER101</c>), with <c>ImmutableArray&lt;T&gt;</c> as the fix; its length is fine.
/// </summary>
public class InvariantViewTests
{
    private const string Title = "INVARIANT OVER MUTABLE MEMORY";

    private static async Task<Diagnostic[]> Refusals(string source)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        Assert.DoesNotContain(diagnostics, d => d.Id == "AD0001");
        return diagnostics.Where(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(Title, StringComparison.Ordinal)).ToArray();
    }

    [Fact]
    public async Task AnInvariantOverTheItemsOfAMemory_IsRefused()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Readings(ReadOnlyMemory<int> Values)
            {
                [Invariant("The first reading is positive.")]
                public bool FirstPositive => Values.Length > 0 && Values.Span[0] > 0;
            }
            """;
        var refused = Assert.Single(await Refusals(source));
        Assert.Contains("ImmutableArray<T>", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("FirstPositive", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInvariantThatHandsTheMemoryToAHelper_IsRefused()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public static class Check
            {
                public static bool Small(ReadOnlyMemory<int> values) => values.Length < 10;
            }
            [Verifiable]
            public sealed record Readings(ReadOnlyMemory<int> Values)
            {
                [Invariant("Few readings.")]
                public bool Few => Check.Small(Values);
            }
            """;
        Assert.Single(await Refusals(source));
    }

    [Fact]
    public async Task AnInvariantThatReadsAPartsMemoryThroughItsMembers_IsRefused()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Inner(ReadOnlyMemory<int> Values)
            {
                public bool StartsHigh() => Values.Length > 0 && Values.Span[0] > 5;
            }
            [Verifiable]
            public sealed record Outer(Inner Part)
            {
                [Invariant("The part starts high.")]
                public bool High => Part.StartsHigh();
            }
            """;
        Assert.Single(await Refusals(source));
    }

    [Fact]
    public async Task TheLengthOfAMemory_AndTheItemsOfAnImmutableArray_AreFine()
    {
        const string source = """
            using System;
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Readings(ReadOnlyMemory<int> Values, ImmutableArray<int> Kept)
            {
                [Invariant("Some readings.")]
                public bool Some => !Values.IsEmpty && Values.Length < 100;

                [Invariant("The first kept reading is positive.")]
                public bool FirstKeptPositive => Kept.IsDefaultOrEmpty || Kept[0] > 0;
            }
            """;
        Assert.Empty(await Refusals(source));
    }

    [Fact]
    public async Task AnInvariantThatReadsAMemoryThroughATypeOfAnotherAssembly_IsRefused()
    {
        // The library's record keeps its values in a private backing field, which another assembly does not import.
        var library = AnalyzerTestHarness.CompileLibraryReference("""
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Inner(ReadOnlyMemory<int> Values)
            {
                public bool StartsHigh() => Values.Length > 0 && Values.Span[0] > 5;
            }
            [Verifiable]
            public sealed record Plain(int Count)
            {
                public bool Positive() => Count > 0;
            }
            """, "ViewLibrary");
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Outer(Inner Part)
            {
                [Invariant("The part starts high.")]
                public bool High => Part.StartsHigh();
            }
            [Verifiable]
            public sealed record Counted(Plain Part)
            {
                [Invariant("The part is positive.")]
                public bool Positive => Part.Positive();
            }
            [Verifiable]
            public static class Use
            {
                public static bool High(Outer outer) => outer.High;
            }
            """;
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, new[] { library }, buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer());
        var refused = Assert.Single(diagnostics.Where(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(Title, StringComparison.Ordinal)));
        Assert.Contains("`High` of `Outer`", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInvariantThatReadsAMemoryKeptByABaseType_IsRefused(bool baseInLibrary)
    {
        // Inner keeps nothing itself: the memory is in Base's backing field.
        const string types = """
            [Verifiable]
            public record Base(ReadOnlyMemory<int> Values);
            [Verifiable]
            public sealed record Inner(ReadOnlyMemory<int> Values) : Base(Values)
            {
                public bool StartsHigh() => Values.Length > 0 && Values.Span[0] > 5;
            }
            """;
        const string outer = """
            [Verifiable]
            public sealed record Outer(Inner Part)
            {
                [Invariant("The part starts high.")]
                public bool High => Part.StartsHigh();
            }
            [Verifiable]
            public static class Use
            {
                public static bool High(Outer outer) => outer.High;
            }
            """;
        const string usings = "using System;\nusing Verifiable.Contracts;\n";
        var diagnostics = baseInLibrary
            ? await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
                usings + outer, new[] { AnalyzerTestHarness.CompileLibraryReference(usings + types, "BaseViewLibrary") }, buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer())
            : await AnalyzerTestHarness.AnalyzeAsync(usings + types + "\n" + outer, new VerifiableSmtAnalyzer());
        var refused = Assert.Single(diagnostics.Where(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(Title, StringComparison.Ordinal)));
        Assert.Contains("`High` of `Outer`", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInvariantThatReadsAMemoryInAFieldTypedByATypeParameterOfAnotherAssembly_IsRefused()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference("""
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public static class Pool<T>
            {
                public sealed record Slot(T Value);
            }
            [Verifiable]
            public static class Reader
            {
                public static bool High(Pool<ReadOnlyMemory<int>>.Slot slot) => slot.Value.Length > 0 && slot.Value.Span[0] > 5;
            }
            """, "PoolLibrary");
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Outer(Pool<ReadOnlyMemory<int>>.Slot Part)
            {
                [Invariant("The part starts high.")]
                public bool High => Reader.High(Part);
            }
            [Verifiable]
            public sealed record Counted(Pool<int>.Slot Part)
            {
                [Invariant("The part is positive.")]
                public bool Positive => Part.Value > 0;
            }
            [Verifiable]
            public static class Use
            {
                public static bool High(Outer outer) => outer.High;
            }
            """;
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, new[] { library }, buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer());
        var refused = Assert.Single(diagnostics.Where(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(Title, StringComparison.Ordinal)));
        Assert.Contains("`High` of `Outer`", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInvariantThatReadsAMemoryInAPartialMember_IsRefused()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed partial record Readings(ReadOnlyMemory<int> Values)
            {
                [Invariant("The first reading is positive.")]
                public bool FirstPositive => StartsPositive() && Positive;

                private partial bool StartsPositive();

                private partial bool Positive { get; }
            }
            public sealed partial record Readings
            {
                private partial bool StartsPositive() => Values.Length > 0;

                private partial bool Positive => Values.Length > 0 && Values.Span[0] > 0;
            }
            """;
        Assert.Single(await Refusals(source));
    }
}
