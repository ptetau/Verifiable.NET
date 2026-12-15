namespace Verifiable.Core;

/// <summary>
/// Rules for believing a definite answer. Z3 is asked to check each model it finds against the query
/// (<see cref="ValidateModelOption"/>), and it reports a model that fails as an <c>(error ...)</c> line after its
/// <c>sat</c> (#326: Z3 5.3.3 answers <c>sat</c> wrongly on some Int to floating-point queries).
/// </summary>
/// <remarks>
/// A wrong <c>sat</c> on a goal only rejects a correct program. A wrong <c>sat</c> on a premise or vacuity check says
/// "these assumptions can hold" when they cannot, which would hide a vacuous proof. So an answer Z3 itself flags is
/// never believed: it becomes undecided, whatever it was.
/// </remarks>
internal static class ModelValidationKernel
{
    /// <summary>The Z3 option that makes it check each model against the assertions and report a failure as an error.</summary>
    internal const string ValidateModelOption = "(set-option :model_validate true)";

    /// <summary>Whether any line of Z3's reply to a check is an error.</summary>
    internal static bool ReportsError(System.Collections.Immutable.ImmutableArray<string> lines)
    {
        Spec.Requires(
            !lines.IsDefault && Spec.ForAll(0, lines.Length, k => lines[k] is not null),
            "The output is always split into an initialised array of non-null lines.");
        Spec.Ensures<bool>(
            r => r == Spec.Exists(0, lines.Length, k => lines[k].StartsWith("(error", System.StringComparison.Ordinal)),
            "Exactly: the reply reports an error when some line of it, anywhere, is an error line.");

        var i = 0;
        while (i < lines.Length)
        {
            Spec.LoopInvariant(
                i >= 0 && i <= lines.Length &&
                Spec.ForAll(0, i, j => !lines[j].StartsWith("(error", System.StringComparison.Ordinal)),
                "No line already passed over is an error line.");
            Spec.Decreases(lines.Length - i, "One line is consumed per step.");

            if (lines[i].StartsWith("(error", System.StringComparison.Ordinal))
            {
                return true;
            }

            i = i + 1;
        }

        return false;
    }

    /// <summary>
    /// The answer to act on, given the answer read from the reply and whether the reply reports an error anywhere.
    /// </summary>
    internal static SmtStatus Confirm(SmtStatus answer, bool replyReportsError)
    {
        Spec.Ensures<SmtStatus>(
            r => (r == SmtStatus.Sat) == (answer == SmtStatus.Sat && !replyReportsError),
            "Sat is acted on only when Z3 reported no error with it, so a model Z3 found invalid never counts as a refutation or as proof that premises can hold.");
        Spec.Ensures<SmtStatus>(
            r => (r == SmtStatus.Unsat) == (answer == SmtStatus.Unsat && !replyReportsError),
            "Unsat is acted on only when Z3 reported no error with it.");
        Spec.Ensures<SmtStatus>(
            r => Spec.Implies((answer == SmtStatus.Sat || answer == SmtStatus.Unsat) && replyReportsError, r == SmtStatus.Unknown),
            "A definite answer that comes with an error is undecided.");
        Spec.Ensures<SmtStatus>(
            r => Spec.Implies(answer != SmtStatus.Sat && answer != SmtStatus.Unsat, r == answer),
            "Any other answer is passed on as it is.");

        if ((answer == SmtStatus.Sat || answer == SmtStatus.Unsat) && replyReportsError) return SmtStatus.Unknown;
        return answer;
    }
}
