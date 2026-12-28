using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>Type tests on a closed family of records (<see cref="SmtTypeSystem.CaseOf"/>): <c>payment is Cash cash</c>.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The test that a value of a closed family is of the case <paramref name="matchedType"/>. Any other type test is refused.
    /// What is true of every value of the case's type (a range, a count that is not negative) is known of it from here on. Its
    /// type's rules are known where the value came in (<see cref="AssumeCaseFacts"/>), for they were checked there.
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

        return CaseTest(subject, matched);
    }

    private static string CaseTest(SmtTypedTerm subject, SmtCase closedCase) =>
        SmtPrinter.Print(SmtTerm.Terms.IsBuiltBy(closedCase.Constructor, SmtTerm.Raw(subject.Term, FamilyValue)));

    /// <summary>The rules of each case of a closed family, of a value that came in with its type's rules, for when it is that case.</summary>
    private void AssumeCaseFacts(string guard, SmtTypedTerm value, SmtCompositeInfo family, Location loc)
    {
        foreach (var c in family.Cases)
        {
            EmitOnDemandElementAssumptions(CombineAnd(guard, CaseTest(value, c)), CaseValue(value, c), loc);
        }
    }

    /// <summary>
    /// The goals for a case of another assembly's closed family where a conversion makes it a value of another type: the
    /// family, or one it is cast to the family from. The code of that assembly assumes the rules of the case it finds, and
    /// here the family's cases are not told apart, so no later hand-off would ask for them.
    /// </summary>
    private void CheckCaseOfAnotherAssembly(IOperation op, string gamma, bool emitObligations)
    {
        if (ChecksThrowingOperations(emitObligations) &&
            op is IConversionOperation { Conversion.IsUserDefined: false, Operand: var operand, Type: { } target } &&
            _loweredValues.TryGetValue(operand, out var value))
        {
            CheckCasesOfAnotherAssembly(OwnTypedValue(operand, value), target, gamma, op.Syntax.GetLocation());
        }
    }

    /// <summary><see cref="CheckCaseOfAnotherAssembly"/> of a value, or of each element of a tuple that is converted with it.</summary>
    private void CheckCasesOfAnotherAssembly(SmtTypedTerm value, ITypeSymbol target, string gamma, Location location)
    {
        if (SymbolEqualityComparer.Default.Equals(value.Type, target))
        {
            return;
        }

        if (_types.TryGetNullableInfo(value.Type, out _, out var optional, out var inner))
        {
            var id = optional.ToString(CultureInfo.InvariantCulture);
            CheckCasesOfAnotherAssembly(new SmtTypedTerm(Applied("opt-val-" + id, value.Term), inner!), NullablePayload(target) ?? target,
                CombineAnd(gamma, Differs(value.Term, "opt-none-" + id)), location);
        }
        else if (value.Type is INamedTypeSymbol { IsTupleType: true } && (NullablePayload(target) ?? target) is INamedTypeSymbol { IsTupleType: true } tuple &&
                 _types.TryGetComposite(value.Type, out var elements))
        {
            for (var i = 0; i < elements!.Fields.Count && i < tuple.TupleElements.Length; i++)
            {
                var element = elements.Fields[i];
                CheckCasesOfAnotherAssembly(new SmtTypedTerm(Applied(element.AccessorName, value.Term), element.Type), tuple.TupleElements[i].Type, gamma, location);
            }
        }
        else if (IsCaseOfAnotherAssembly(value.Type))
        {
            EmitCaseGoals(value, gamma, location);
        }
    }

    private bool IsCaseOfAnotherAssembly(ITypeSymbol type) =>
        type.BaseType is { } family && !SymbolEqualityComparer.Default.Equals(family.ContainingAssembly, _compilation.Assembly) &&
        ClosedFamily.CasesOf(family).Contains(type, SymbolEqualityComparer.Default);

    private void EmitCaseGoals(SmtTypedTerm value, string gamma, Location location)
    {
        var isNotNull = _types.TryGetNullTerm(value.Type, out var nullTerm) ? CombineAnd(gamma, Differs(value.Term, nullTerm)) : gamma;
        EmitValueInvariantObligations(value, isNotNull, location);
        CheckNestedNonNull(value, value.Type, value.Type, isNotNull, location, new NonNullTarget(
            value.Type,
            $"the '{Shown(value.Type)}' given as its base record",
            $"The '{Shown(value.Type)}' given as its base record must have its parts non-null",
            $"Code that is given the base record and finds a '{Shown(value.Type)}' relies on its parts being what their types say."), depth: 0);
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
