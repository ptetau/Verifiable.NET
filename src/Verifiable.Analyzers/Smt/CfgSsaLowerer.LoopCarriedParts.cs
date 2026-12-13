using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Verifiable.Analyzers.Smt;

// #342: a variable a loop carries round is havocked at the loop's head, and the term made there stands for its value on
// every pass. Its type says which of its parts are known not to be null (ContractExpressionTranslator.PartsAsKnown), so it
// takes the parts the value had on entry, not those of the variable's declared type: `Box<Square> b = x!` holds what x
// holds. That is the loop's implicit invariant for the parts, so each pass must keep them: the value at the end of a pass
// is checked against the head's type (CheckNestedNonNull), as a value handed on is.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Per loop header, the variables it carries round whose type at the head says a part is not null, with that type.</summary>
    private readonly Dictionary<BasicBlock, List<(ISymbol Symbol, ITypeSymbol HeadType)>> _loopCarriedParts = new();

    /// <summary>
    /// The type of <paramref name="sym"/>'s value at a loop's head: <paramref name="declared"/>, with each part not null
    /// only where its value on entry says so. A variable whose type then says a part is not null is added to
    /// <paramref name="partsChecked"/>, to be checked after each pass (<see cref="CheckLoopCarriedParts"/>). A local
    /// declared in the body is assigned before it is read, so its value at the head is never read.
    /// </summary>
    private ITypeSymbol LoopHeadType(ISymbol sym, ITypeSymbol declared, BlockEnv preEnv, List<(ISymbol Symbol, ITypeSymbol HeadType)> partsChecked)
    {
        ITypeSymbol headType;
        if (preEnv.Vars.TryGetValue(sym, out var onEntry))
        {
            headType = _translator.PartsAsKnown(onEntry.Type, declared);
        }
        else if (sym is IParameterSymbol)
        {
            // A parameter's value on entry is the caller's, which has the parts its type says.
            headType = declared;
        }
        else
        {
            return declared;
        }

        if (PartsAskMore(null, headType, 0))
        {
            partsChecked.Add((sym, headType));
        }

        return headType;
    }

    /// <summary>On an edge back to <paramref name="header"/>: each variable the loop carries round keeps the parts its head's type says are not null.</summary>
    private void CheckLoopCarriedParts(BasicBlock header, BlockEnv env, string gamma)
    {
        if (!_loopCarriedParts.TryGetValue(header, out var carried))
        {
            return;
        }

        var loc = header.BranchValue?.Syntax.GetLocation() ?? _method.Locations.FirstOrDefault() ?? Location.None;
        foreach (var (sym, headType) in carried)
        {
            if (env.Vars.TryGetValue(sym, out var next))
            {
                CheckNestedNonNull(next, next.Type, headType, gamma, loc, new NonNullTarget(
                    headType,
                    $"'{sym.Name}' (carried round the loop)",
                    $"'{sym.Name}' keeps its parts non-null after a pass",
                    $"The loop assumes '{sym.Name}' is a '{Shown(headType)}' on every pass, as it was on entry, and code that reads it relies on that.",
                    "LoopInvariantStep"), depth: 0);
            }
        }
    }
}
