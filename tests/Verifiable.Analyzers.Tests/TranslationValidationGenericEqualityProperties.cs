using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for generic helpers expanded at a call (#228): <c>EqualityComparer&lt;T&gt;.Default.Equals</c>,
/// <c>IEquatable&lt;T&gt;.Equals</c> and <c>is null</c> on a value of a type parameter, for <c>T</c> a floating-point type
/// (NaN of either sign, -0.0), <c>decimal</c> (scale), the integers, <c>char</c>, <c>bool</c>, <c>Nullable</c>, <c>string</c>
/// (null, case, composed and decomposed é), an enum (an undefined value), a record struct and a sealed record with a NaN
/// field. The analyzer must prove the CLR's answer, refute the other, and refute the receiver's obligation exactly where
/// <c>IEquatable&lt;T&gt;.Equals</c> threw on a null receiver. See <see cref="TvGenericEqualityOracle"/>.
/// </summary>
public class TranslationValidationGenericEqualityProperties
{
    private const int Iterations = 40;

    [Property(Iterations = Iterations, Seed = 22801, ShrinkLimit = 40)]
    public Property GenericEquality_AnalyzerAgreesWithClr() => TvGenericEqualityProperty.Agrees();
}
