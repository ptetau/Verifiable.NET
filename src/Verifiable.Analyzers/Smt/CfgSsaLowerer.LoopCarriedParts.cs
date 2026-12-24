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

        // The head assumes the parts of its value from the top (#409), type arguments or not.
        if (PartsAskMore(null, headType, 0) || CageEntryContract.DeepestReferenceFact(headType, EntrySettings, CageEntryContract.MaxDepth) >= 0)
        {
            partsChecked.Add((sym, headType));
        }

        return headType;
    }

    /// <summary>
    /// On entry to the loop: a value read from deep inside another has the parts its head assumes checked (#409). Its type
    /// is the head's, so only the parts past what was checked have goals.
    /// </summary>
    private void CheckLoopEntryParts(BasicBlock header, BlockEnv preEnv, string preGamma, Location loc)
    {
        foreach (var (sym, headType) in _loopCarriedParts[header])
        {
            if (preEnv.Vars.TryGetValue(sym, out var onEntry))
            {
                CheckNestedNonNull(onEntry, headType, headType, preGamma, loc, LoopPartTarget(sym, headType,
                    $"'{sym.Name}' has its parts non-null on entry to the loop", "LoopInvariantEntry"), depth: 0);
            }
        }
    }

    /// <summary>The goals a loop's head asks of the value of <paramref name="sym"/>, on entry and after each pass.</summary>
    private static NonNullTarget LoopPartTarget(ISymbol sym, ITypeSymbol headType, string what, string kind) =>
        new(headType,
            $"'{sym.Name}' (carried round the loop)",
            what,
            $"The loop assumes '{sym.Name}' is a '{Shown(headType)}' on every pass, as it was on entry, and code that reads it relies on that.",
            kind);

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
                CheckNestedNonNull(next, next.Type, headType, gamma, loc, LoopPartTarget(sym, headType,
                    $"'{sym.Name}' keeps its parts non-null after a pass", "LoopInvariantStep"), depth: 0);
            }
        }
    }
}
