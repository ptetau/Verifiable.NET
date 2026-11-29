using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// An operand that is evaluated only on some paths (an arm of <c>?:</c>, the right of <c>&amp;&amp;</c>, <c>||</c>
/// or <c>??</c>) outside the control flow graph, where such operators are not split into blocks: in a constructor
/// body the prover follows (<c>A = flag ? (x = 10) : 0; B = x;</c>) or in an inlined helper. A write in it happens
/// only on that path, so the variables it writes are merged with what they held before (#151).
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Lowers <paramref name="operand"/>, which runs only when <paramref name="cond"/> holds.</summary>
    private SmtTypedTerm LowerConditionalOperand(IOperation operand, string gamma, string cond, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var operandGamma = CombineAnd(gamma, cond);
        if (!WritesSomething(operand))
        {
            return LowerExpression(operand, operandGamma, env, emitObligations, inlineDepth);
        }

        var taken = env.Clone();
        var value = LowerExpression(operand, operandGamma, taken, emitObligations, inlineDepth);
        ReplaceEnv(env, MergeBranchEnvs(cond, taken, env.Clone()));
        return value;
    }

    /// <summary>Lowers both arms of <c>cond ? whenTrue : whenFalse</c>, each in its own copy of the state.</summary>
    private (SmtTypedTerm WhenTrue, SmtTypedTerm WhenFalse) LowerConditionalArms(
        IOperation whenTrue, IOperation whenFalse, string gamma, string cond, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (!WritesSomething(whenTrue) && !WritesSomething(whenFalse))
        {
            return (LowerExpression(whenTrue, CombineAnd(gamma, cond), env, emitObligations, inlineDepth),
                LowerExpression(whenFalse, CombineAnd(gamma, $"(not {cond})"), env, emitObligations, inlineDepth));
        }

        var trueEnv = env.Clone();
        var falseEnv = env.Clone();
        var t = LowerExpression(whenTrue, CombineAnd(gamma, cond), trueEnv, emitObligations, inlineDepth);
        var f = LowerExpression(whenFalse, CombineAnd(gamma, $"(not {cond})"), falseEnv, emitObligations, inlineDepth);
        ReplaceEnv(env, MergeBranchEnvs(cond, trueEnv, falseEnv));
        return (t, f);
    }

    private static bool WritesSomething(IOperation op) => op.DescendantsAndSelf().Any(IsWriteInLambda);

    private BlockEnv MergeBranchEnvs(string cond, BlockEnv whenTrue, BlockEnv whenFalse) =>
        MergeIncomingEdges(new List<IncomingEdge>
        {
            new(null!, cond, whenTrue),
            new(null!, $"(not {cond})", whenFalse),
        }).Env;

    private static void ReplaceEnv(BlockEnv env, BlockEnv merged)
    {
        env.Vars.Clear();
        foreach (var kv in merged.Vars) env.Vars[kv.Key] = kv.Value;
        env.Captures.Clear();
        foreach (var kv in merged.Captures) env.Captures[kv.Key] = kv.Value;
        env.CaptureAliases.Clear();
        foreach (var kv in merged.CaptureAliases) env.CaptureAliases[kv.Key] = kv.Value;
        env.CaptureAliasChoices.Clear();
        foreach (var kv in merged.CaptureAliasChoices) env.CaptureAliasChoices[kv.Key] = kv.Value;
        env.ThisOverride = merged.ThisOverride;
    }
}
