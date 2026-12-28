using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Easier questions with the same answer. A premise check asks whether some input meets every assumption, and Z3 often
/// gives up when an assumption speaks of every item of a list. One short list is input enough: when the assumptions hold
/// together for lists that are all empty, or all of one item, they can hold. That such lists do not meet them says
/// nothing, so only a <c>sat</c> answer counts.
/// </summary>
internal static class PremiseWitness
{
    private static readonly Regex ListParameter = new(@"^\(declare-const (?<name>p_\S+) Seq_(?<id>[0-9]+)\)", RegexOptions.Compiled | RegexOptions.Multiline, TimeSpan.FromSeconds(30));

    /// <summary><paramref name="script"/> with every list parameter empty, then with every one of one item; none when it has no such parameter.</summary>
    internal static IEnumerable<string> Narrowed(string script)
    {
        var lists = ListParameter.Matches(script).Cast<Match>().Select(m => (Name: m.Groups["name"].Value, Id: m.Groups["id"].Value)).ToList();
        return lists.Count == 0 ? [] : Enumerable.Range(0, 2).Select(length => script + "\n" + string.Concat(lists.Select(l => HasLength(l.Name, l.Id, length) + "\n")));
    }

    private static string HasLength(string name, string id, int length)
    {
        var count = SmtTerm.Terms.Call("seq_count_" + id, SmtSort.Int, SmtTerm.Terms.Var(name, SmtSort.Datatype("Seq_" + id)));
        return SmtPrinter.Print(SmtTerm.Terms.Assert(SmtTerm.Terms.Eq(count, SmtTerm.Terms.IntLit(length))));
    }
}
