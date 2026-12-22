using System;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The only place where a premise reaches Z3 (#364). Each public-to-the-lowerer entry point names one <see cref="Justification"/>;
/// it checks that the <see cref="PremiseLedger"/> row of the kind allows that justification, and then goes through the one private
/// <c>AddAssertion</c>. <c>PremiseTests</c> keeps the raw text (<c>AddAssertion(</c>, a write to the assertion list, <c>(assert</c>) out of every other lowerer file.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>A fact of the cage entry contract (<c>VER008</c> and the run-time guard enforce it for callers that are not proved).</summary>
    private void AssumeEntryFact(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null)
    {
        // Past the depth of the entry check nothing has checked the fact (#402).
        if (PastTheEntryCheck) return;
        Assume(Justification.EntryFact, smtFormula, kind, label, loc, reason, clause);
    }

    /// <summary>A type rule that holds because the type is made only by checked code. The fact is an entry fact kind in the ledger today.</summary>
    private void AssumeConstruction(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.Construction, smtFormula, kind, label, loc, reason, clause);

    /// <summary>What a callee or a constructor gives back.</summary>
    private void AssumeCalleeGuarantee(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.CalleeGuarantee, smtFormula, kind, label, loc, reason, clause);

    /// <summary>The meaning of a fresh symbol the prover introduced itself.</summary>
    private void AssumeDefinition(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.Definition, smtFormula, kind, label, loc, reason, clause);

    /// <summary>
    /// The meaning of the null constant of a collection sort: its count is -1. It is stated with the declarations, before every assertion,
    /// and not among the assertions, so the order of the text Z3 reads stays what it was.
    /// </summary>
    private void AssumeDefinitionOfNullCount(string countFunction, string nullName) =>
        _decls.Add(SmtPrinter.Print(SmtTerm.Terms.Assert(SmtTerm.Terms.Eq(
            SmtTerm.Terms.Call(countFunction, SmtSort.Int, SmtTerm.Terms.Var(nullName, SmtSort.Datatype("Null"))),
            SmtTerm.Terms.IntLit(-1)))));

    /// <summary>True of every value of the type at run time (a range, a size limit).</summary>
    private void AssumeDomain(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.TypeDomain, smtFormula, kind, label, loc, reason, clause);

    /// <summary>The meaning of a .NET member or operator the prover models.</summary>
    private void AssumeModelled(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.Modelled, smtFormula, kind, label, loc, reason, clause);

    /// <summary>The <c>--assume</c> of a <c>verifiable-query</c> question. It never occurs in a build.</summary>
    private void AssumeQuery(string smtFormula, PremiseKind kind, string label, Location loc, string? reason = null, string? clause = null) =>
        Assume(Justification.QueryOnly, smtFormula, kind, label, loc, reason, clause);

    /// <summary>Refuses (<c>VER101</c>) a kind whose ledger row does not allow <paramref name="justification"/>, then adds the premise.</summary>
    private void Assume(Justification justification, string smtFormula, PremiseKind kind, string label, Location loc, string? reason, string? clause)
    {
        if (!Allows(kind, justification))
        {
            _errors.Add((kind.ToString(), loc,
                $"The prover would send Z3 a premise of kind '{kind}' as '{justification}' in '{_method.Name}', and the premise ledger, PremiseLedger, does not give it that justification. This is a bug in Verifiable.NET; please report it."));
        }

        AddAssertion(smtFormula, kind.ToString(), label, loc, reason, clause);
    }

    /// <summary>Whether the ledger row of <paramref name="kind"/> has <paramref name="justification"/>, as its own or as its second one. An entry fact kind may also be kept by construction.</summary>
    private static bool Allows(PremiseKind kind, Justification justification)
    {
        if (!PremiseLedger.TryGet(kind.ToString(), out var row)) return false;
        if (row.Justification == justification || row.MixedWith == justification) return true;
        return justification == Justification.Construction && row.Justification == Justification.EntryFact;
    }

    private void AddAssertion(string smtFormula, string kind, string label, Location loc, string? reason = null, string? clause = null)
    {
        FlushRoundingLinks();
        if (!PremiseLedger.TryGet(kind, out _))
        {
            _errors.Add((kind, loc,
                $"The prover would send Z3 a premise of kind '{kind}' in '{_method.Name}', and the premise ledger, PremiseLedger, has no row for it, so nothing says why it may be assumed. This is a bug in Verifiable.NET; please report it."));
        }

        if (kind is "Requires" or "TypeAlias" or "TypeInvariant") _userRuleCount++;

        var premise = SmtTerm.Raw(smtFormula, SmtSort.Bool);
        if (_assertionBinders.Count > 0)
        {
            var binders = _assertionBinders.Select(b => (b, _binderSorts.TryGetValue(b, out var bs) ? bs : "Int"));
            premise = SmtTerm.Terms.Forall(binders, SmtTerm.Terms.Pattern(premise, _assertionPatterns[_assertionPatterns.Count - 1]));
            smtFormula = SmtPrinter.Print(premise);
        }

        _assertionKinds.Add(kind);
        if (_entryAssumptionDepth > 0)
        {
            RecordEntryAssumption(kind, loc);
        }

        if (!_trackProofPremises)
        {
            _assertions.Add(SmtPrinter.Print(SmtTerm.Terms.Assert(premise)));
            return;
        }

        var id = $"p_{++_premiseCounter}_{kind}";
        var (filePath, line) = ExtractFileAndLine(loc);
        _premises.Add(new NamedPremise(id, kind, label, reason, filePath, line, smtFormula, clause));
        _assertions.Add(SmtPrinter.Print(SmtTerm.Terms.Assert(SmtTerm.Terms.Named(premise, id))));
    }
}
