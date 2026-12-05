using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for <c>ReadOnlySpan&lt;T&gt;</c>, <c>ReadOnlyMemory&lt;T&gt;</c>, <c>System.Index</c> and <c>System.Range</c> (#203): generated
/// expressions over <c>AsSpan</c>, <c>AsMemory</c>, <c>Slice</c>, the indexer, <c>x[^k]</c>, <c>x[a..b]</c> and the members of Index and Range, on a
/// string, an ImmutableArray, an ImmutableList and spans of them, run on edge inputs (null, default, empty, indexes past the end, int.MinValue,
/// int.MaxValue). The analyzer must admit and prove the CLR's result and refute an obligation exactly where the CLR threw. See <see cref="TvSpanOracle"/>.
/// </summary>
public class TranslationValidationSpanProperties
{
    private const int Iterations = 60;

    [Property(Iterations = Iterations, Seed = 20301, ShrinkLimit = 60)]
    public Property Spans_AnalyzerAgreesWithClr() => TvSpanProperty.Agrees();

    [Property(Iterations = Iterations, Seed = 20302, ShrinkLimit = 60)]
    public Property Spans_AnalyzerAgreesWithClr_SecondSeed() => TvSpanProperty.Agrees();
}
