using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>Type tests on a closed family of records (<see cref="SmtTypeSystem.CaseOf"/>): <c>payment is Cash cash</c>.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The test that a value of a closed family is of the case <paramref name="matchedType"/>. Any other type test is refused. What is true of every value of the case's type (a range, a count that
    /// is not negative) is known of it from here on. The rules of the case's own type are not: the checks where a method starts
    /// follow the declared type, the base record, so nothing has checked them.
    /// </summary>
    private string TestCase(SmtTypedTerm subject, ITypeSymbol? matchedType, IOperation pattern)
    {
        if (matchedType is null || _types.CaseOf(subject.Type, matchedType) is not { } matched)
        {
            throw new ContractLoweringException($"Unsupported type pattern '{pattern.Syntax}'{WhyNoCase(subject.Type, matchedType)}.");
        }

        // Under a binder the value mentions a bound variable, so no fact can be added about it outside.
        if (_inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0)
        {
            _withoutTypeRules++;
            try
            {
                EmitTypeAssumptions(CaseValue(subject, matched), pattern.Syntax.GetLocation());
            }
            finally
            {
                _withoutTypeRules--;
            }
        }

        return SmtPrinter.Print(SmtTerm.Terms.IsBuiltBy(matched.Constructor, SmtTerm.Raw(subject.Term, FamilyValue)));
    }

    /// <summary>The end of the message that refuses a type test: why the subject's type is not a closed family, where it could be one.</summary>
    private string WhyNoCase(ITypeSymbol subject, ITypeSymbol? matched) =>
        matched is not null && _types.IsProperBaseClass(matched, subject) && _types.WhyNotClosed(subject) is { } open
            ? $": {open}"
            : " in specification or body";

    /// <summary>The value a pattern that tested <paramref name="matched"/> goes on with: the case's own, or the subject as it is.</summary>
    private SmtTypedTerm AsMatchedCase(SmtTypedTerm subject, ITypeSymbol? matched) =>
        matched is not null && _types.CaseOf(subject.Type, matched) is { } closedCase ? CaseValue(subject, closedCase) : subject;

    private static SmtTypedTerm CaseValue(SmtTypedTerm subject, SmtCase closedCase) =>
        new(SmtPrinter.Print(SmtTerm.Terms.Call(closedCase.DowncastFunction, FamilyValue, SmtTerm.Raw(subject.Term, FamilyValue))), closedCase.Symbol);

    private static readonly SmtSort FamilyValue = SmtSort.Datatype("ClosedFamily");
}
