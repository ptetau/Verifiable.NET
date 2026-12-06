using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for <c>decimal</c> money formulas (#228): generated methods over an amount, a rate and a count,
/// each bounded by a precondition, with <c>+ - * /</c>, <c>decimal.Round</c> (digits and modes), <c>Truncate</c>,
/// <c>Floor</c>, <c>Ceiling</c>, <c>Math.Min/Max/Abs/Clamp</c>, unary <c>-</c> and <c>?:</c>. The CLR runs each formula on many inputs; a claim
/// the analyzer proves over the whole range (the result is in cents, below the largest run, above the smallest, not a
/// value some run returned) must hold on every run, and an input on which the CLR overflows must give an Overflow
/// refutation. See <see cref="TvDecimalOracle.Check"/>.
/// </summary>
public class TranslationValidationDecimalProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 2281, ShrinkLimit = 60)]
    public Property MoneyFormula_AnalyzerAgreesWithClr() => TvDecimalProperty.Agrees();

    [Property(Iterations = Iterations, Seed = 2282, ShrinkLimit = 60)]
    public Property MoneyFormulaSecondSeed_AnalyzerAgreesWithClr() => TvDecimalProperty.Agrees();

    /// <summary>
    /// Formulas around a negation over asymmetric ranges: <c>-a * b</c>, a name for <c>-a</c>, a rounded <c>b - a</c>
    /// followed by <c>Math.Abs(a)</c> or <c>-a</c> (review of #242, where <c>-a</c> was given <c>a</c>'s own bounds), and a
    /// conversion that may throw on one branch with <c>n</c> unbounded on the other (where the conversion's range bounded
    /// <c>n</c> on every path).
    /// </summary>
    [Property(Iterations = Iterations, Seed = 2283, ShrinkLimit = 60)]
    public Property NegationFormula_AnalyzerAgreesWithClr() => TvDecimalProperty.AgreesWithNegation();
}
