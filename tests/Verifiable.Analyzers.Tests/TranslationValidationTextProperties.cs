using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for the char and ordinal string members of #201: generated expressions over <c>s[i]</c>,
/// <c>Substring</c>, <c>IndexOf</c>, <c>LastIndexOf</c>, <c>Replace</c>, <c>Trim*</c>, <c>Pad*</c>, <c>Concat</c>,
/// <c>CompareOrdinal</c>, <c>Equals</c>, invariant casing and <c>char.IsAscii*</c>, run on edge inputs (null, empty, NUL,
/// Unicode white space, the Kelvin sign, surrogates, indexes past the end). The analyzer must admit the CLR's result, refute an
/// obligation exactly where the CLR threw, and prove the result where the model is exact. See <see cref="TvTextOracle"/>.
/// </summary>
public class TranslationValidationTextProperties
{
    private const int Iterations = 60;

    [Property(Iterations = Iterations, Seed = 20101, ShrinkLimit = 60)]
    public Property Text_AnalyzerAgreesWithClr() => TvTextProperty.Agrees();

    [Property(Iterations = Iterations, Seed = 20102, ShrinkLimit = 60)]
    public Property Text_AnalyzerAgreesWithClr_SecondSeed() => TvTextProperty.Agrees();

    /// <summary>TryParse of the integers (with and without NumberStyles.Integer) and of bool, on texts built from the grammar's edges.</summary>
    [Property(Iterations = Iterations, Seed = 20103, ShrinkLimit = 60)]
    public Property InvariantTryParse_AnalyzerAgreesWithClr() => TvTextProperty.AgreesOnParsing();
}
