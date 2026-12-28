using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// A switch expression where the code is one expression with no control flow graph: a contract, a member lowered into a
/// contract, and the lambda of a query (decision 0017). In a method's own code the graph has a branch for each arm.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The first arm whose pattern and guard hold gives the value. An arm is lowered under the condition that it is the one
    /// taken, so what it reads is checked only there. A value that no arm takes throws, so where a throw is a failure it must
    /// be shown that some arm takes it; the last arm then stands for "none of the others".
    /// </summary>
    private SmtTypedTerm LowerSwitchExpression(ISwitchExpressionOperation op, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (op.Arms.Any(arm => WritesSomething(arm)))
        {
            throw new ContractLoweringException($"A switch expression whose arms write is not supported in '{op.Syntax}'. Compute the value with statements.");
        }

        var subject = LowerExpression(op.Value, gamma, env, emitObligations, inlineDepth);
        var taken = new List<(string When, SmtTypedTerm Value)>(op.Arms.Length);
        var before = gamma;
        foreach (var arm in op.Arms)
        {
            // The arm's pattern variables are its own.
            var armEnv = env.Clone();
            var when = LowerPatternOp(subject, arm.Pattern, before, armEnv, emitObligations, inlineDepth).Term;
            if (arm.Guard is { } guard)
            {
                when = CombineAnd(when, LowerExpression(guard, CombineAnd(before, when), armEnv, emitObligations, inlineDepth).Term);
            }

            taken.Add((when, LowerExpression(arm.Value, CombineAnd(before, when), armEnv, emitObligations, inlineDepth)));
            before = CombineAnd(before, SmtPrinter.Print(SmtTerm.Terms.Not(Condition(when))));
        }

        if (taken.Count == 0)
        {
            throw new ContractLoweringException($"A switch expression with no arms always throws: '{op.Syntax}'.");
        }

        if (ChecksThrowingOperations(emitObligations) && taken[taken.Count - 1].When is not "true")
        {
            EmitSafetyObligation(
                "SwitchExpressionException",
                "Switch expression covers every value that reaches it",
                op.Syntax.GetLocation(),
                gamma,
                SmtPrinter.Print(SmtTerm.Terms.Or(taken.Select(arm => Condition(arm.When)))),
                "A value that matches no arm makes the switch expression throw SwitchExpressionException.");
        }

        var value = taken[taken.Count - 1].Value;
        for (var i = taken.Count - 2; i >= 0; i--)
        {
            var (when, armValue) = taken[i];
            var (first, rest, type) = _translator.UnifyForComparison(armValue, value);
            // Either arm: a part is not null by the type only where it is so in both (#342).
            type = _translator.PartsKnownOfAll([_translator.PartsAsKnown(armValue.Type, type), _translator.PartsAsKnown(value.Type, type)]);
            value = new SmtTypedTerm(SmtPrinter.Print(SmtTerm.Terms.Ite(Condition(when), SmtTerm.Raw(first, ArmValue), SmtTerm.Raw(rest, ArmValue))), type);
        }

        return value;
    }

    /// <summary>The sort of an arm's value, whatever it really is: the translator already gave both arms one sort.</summary>
    private static readonly SmtSort ArmValue = SmtSort.Datatype("ArmValue");

    private static SmtTerm Condition(string term) => SmtTerm.Raw(term, SmtSort.Bool);
}
