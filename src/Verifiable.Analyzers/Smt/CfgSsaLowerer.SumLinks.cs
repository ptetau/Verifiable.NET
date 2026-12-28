using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// "Every account's balance is the sum of its own lines" (decision 0018) is a sum with the account as a parameter:
/// <c>Spec.ForAll(0, n, a => balance[a] == Spec.Sum(..., k => ... == a ...))</c>. The balance of one account is a sum over
/// the same lines with that account written in its term. They are two functions to Z3, so each call of the second is
/// stated to be the first at that account.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary><see cref="Function"/> is <see cref="General"/> with <see cref="Arguments"/> for its parameters.</summary>
    private sealed record SumLink(string Function, string General, string[] Arguments);

    private readonly List<SumLink> _sumLinks = [];

    /// <summary>
    /// A term with a binder of its own is not linked, so an argument never holds a name that means something only inside it.
    /// </summary>
    private static bool HasBinder(string term) => term.Split('(', ' ').Any(word => word is "let" or "forall" or "exists");

    private static string KindOfSum(string sort, string idxSort, string idxVar, bool roundedDecimal) =>
        $"{sort}|{idxSort}|{idxVar}|{(roundedDecimal ? "rounded" : "exact")}";

    /// <summary>Links a new function to those made before it that are the same sum, one with parameters and one without.</summary>
    private void LinkSumFunctions(SumFunctionInfo made)
    {
        // Under a binder the declarations and facts made may be dropped again (see EmitSequenceElementAssumptions).
        if (_assertionBinders.Count > 0 || HasBinder(made.Term)) return;
        foreach (var other in _sumFunctions.Values.Where(f => string.Equals(f.Kind, made.Kind, StringComparison.Ordinal) && _decls.Contains(f.Declaration)).ToList())
        {
            var (function, general) = made.ParamNames.Length == 0 ? (made, other) : (other, made);
            if (function.ParamNames.Length > 0 || general.ParamNames.Length == 0 || ArgumentsThatGive(general, function.Term) is not { } arguments) continue;

            var link = new SumLink(function.Name, general.Name, arguments);
            _sumLinks.Add(link);
            if (_sumCalls.TryGetValue(function.Name, out var calls))
            {
                foreach (var (start, end, _) in calls) EmitSumLink(link, start, end, Location.None);
            }
        }
    }

    /// <summary>States each link of <paramref name="function"/> for one call of it, unless a bound is a quantifier's variable.</summary>
    private void EmitSumLinks(string function, string start, string end, Location loc)
    {
        if (BoundNameToken.IsMatch(start) || BoundNameToken.IsMatch(end)) return;
        foreach (var link in _sumLinks.Where(l => string.Equals(l.Function, function, StringComparison.Ordinal))) EmitSumLink(link, start, end, loc);
    }

    /// <summary>True of the real sums: they add the same terms in the same order.</summary>
    private void EmitSumLink(SumLink link, string start, string end, Location loc)
    {
        static SmtTerm Sum(string function, IEnumerable<string> arguments) =>
            SmtTerm.Terms.Call(function, SmtSort.Real, arguments.Select(a => SmtTerm.Raw(a, SmtSort.Int)).ToArray());
        string[] bounds = [start, end];
        AssumeModelled(SmtPrinter.Print(SmtTerm.Terms.Eq(Sum(link.Function, bounds), Sum(link.General, bounds.Concat(link.Arguments)))),
            PremiseKind.SumCongruence, "Spec.Sum of one term, written with and without a parameter", loc);
    }

    /// <summary>
    /// The arguments for which the term of <paramref name="general"/> reads exactly as <paramref name="term"/>, or null.
    /// </summary>
    private static string[]? ArgumentsThatGive(SumFunctionInfo general, string term)
    {
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = 0;
        var read = 0;
        foreach (var parameter in BoundNameToken.Matches(general.Term).Cast<Match>().Where(m => general.ParamNames.Contains(m.Value, StringComparer.Ordinal)))
        {
            var between = general.Term.Substring(read, parameter.Index - read);
            if (string.CompareOrdinal(term, at, between, 0, between.Length) != 0) return null;
            at += between.Length;
            if (ReadSmtForm(term, at) is not { } argument || BoundNameToken.IsMatch(argument)) return null;
            if (arguments.TryGetValue(parameter.Value, out var given) && !string.Equals(given, argument, StringComparison.Ordinal)) return null;
            arguments[parameter.Value] = argument;
            at += argument.Length;
            read = parameter.Index + parameter.Length;
        }

        return arguments.Count == general.ParamNames.Length && string.Equals(term.Substring(at), general.Term.Substring(read), StringComparison.Ordinal)
            ? general.ParamNames.Select(p => arguments[p]).ToArray()
            : null;
    }
}
