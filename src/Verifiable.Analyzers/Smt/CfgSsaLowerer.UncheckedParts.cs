using System;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

// #319, #320: where a value is handed on (an argument, a return, a value a loop carries round, a cast), the checks that
// it keeps what its readers assume of it (its type's rules, the parts its type says are not null) walk the value's parts.
// A reader assumes those facts of every part, at any depth: it reads one level at a time, and each read assumes the next
// level afresh. So a part the walk cannot reach (nested deeper than it goes, or of a kind of value it does not follow) is
// refused, never passed over: a part passed over is a fact every reader relies on and nothing proved.
//
// Each walk calls RefuseUncheckedPart wherever it stops while a part is left that its readers assume something of:
// CheckNestedNonNull (the non-null parts), EmitQuantifiedValidity and EmitValueInvariantObligations (the type rules).
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Refuses (<c>VER101</c>) the value at <paramref name="loc"/>: a part of it that its readers assume something of
    /// could not be checked, for <paramref name="reason"/>. Proving the code without the check would prove every reader
    /// of the value on a fact nothing proved.
    /// </summary>
    private void RefuseUncheckedPart(string subject, Location loc, string reason, string fix)
    {
        var message = $"Verifiable cannot check {subject}: {reason}. The code that reads the value relies on this for every part, at any depth, so the value is refused rather than handed on unchecked. {fix}";
        // One place is refused once for one reason. The refusals made are read from the errors themselves, so that one
        // an enclosing step took back (EmitQuantifiedAssumptions rolls back its errors) is made again when it recurs.
        if (!_errors.Any(e => e.Location == loc && string.Equals(e.Error, message, StringComparison.Ordinal)))
        {
            _errors.Add((subject, loc, message));
        }
    }
}
