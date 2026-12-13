using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Writes through a reference (#151). A write through a <c>ref</c> conditional changes the variable the condition picks;
/// an <c>out</c> or <c>ref</c> argument may be changed in any way by the callee. (<c>ref</c> and <c>ref readonly</c>
/// locals are refused by the gatekeeper, VER001.)
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Where paths meet, a capture refers to the variable every path agrees on, or, when they disagree (the two arms
    /// of <c>flag ? ref x : ref y</c>), to each path's variable under that path's condition.
    /// </summary>
    private static void MergeCaptureAliases(List<IncomingEdge> edges, BlockEnv mergedEnv)
    {
        var ids = new HashSet<CaptureId>();
        foreach (var e in edges)
        {
            ids.UnionWith(e.Env.Captures.Keys);
            ids.UnionWith(e.Env.CaptureAliases.Keys);
            ids.UnionWith(e.Env.CaptureAliasChoices.Keys);
        }

        foreach (var id in ids)
        {
            var choices = new List<(string Cond, ISymbol? Target)>();
            var terms = new HashSet<string>();
            foreach (var e in edges)
            {
                if (e.Env.Captures.TryGetValue(id, out var captured)) terms.Add(captured.Term);

                if (e.Env.CaptureAliasChoices.TryGetValue(id, out var inner))
                {
                    choices.AddRange(inner.Select(c => (CombineAnd(e.ReachCond, c.Cond), c.Target)));
                }
                else if (e.Env.CaptureAliases.TryGetValue(id, out var sym))
                {
                    choices.Add((e.ReachCond, sym));
                }
                else if (e.Env.Captures.ContainsKey(id))
                {
                    choices.Add((e.ReachCond, null));
                }
            }

            if (choices.Count == 0)
            {
                continue;
            }
            var oneTarget = choices.All(c => SymbolEqualityComparer.Default.Equals(c.Target, choices[0].Target));
            if (oneTarget && choices[0].Target is { } target)
            {
                mergedEnv.CaptureAliases[id] = target;
            }
            else if (!oneTarget || terms.Count > 1)
            {
                // The paths disagree on what the capture refers to (or, with no variable to name, on its value: two
                // different places, such as `flag ? ref s.A : ref s.B`).
                mergedEnv.CaptureAliasChoices[id] = choices;
            }
        }
    }

    /// <summary>A write through a capture that refers to one of several variables: each takes the value on its path.</summary>
    private void WriteThroughAliasChoices(List<(string Cond, ISymbol? Target)> choices, SmtTypedTerm value, BlockEnv env, IOperation target)
    {
        if (choices.Any(c => c.Target is null))
        {
            throw new ContractLoweringException(
                $"A write through '{target.Syntax}' is not modelled: it may refer to something other than a local or parameter. Assign each variable in its own branch.");
        }

        foreach (var (cond, sym) in choices)
        {
            var type = GetSymbolType(sym!);
            var old = env.Vars.TryGetValue(sym!, out var current) ? current
                : sym is IParameterSymbol p && _entryParamVars.TryGetValue(p, out var entry) ? entry
                : new SmtTypedTerm(_types.GetDefaultTerm(type), type);
            var written = _translator.ConvertTo(value, type);
            env.Vars[sym!] = BindSsaValue("refw_" + SmtTypeSystem.SymbolPart(sym!.Name),
                new SmtTypedTerm($"(ite {cond} {written.Term} {old.Term})", type));
        }
    }

    private readonly HashSet<IArgumentOperation> _boundOutArguments = new();

    /// <summary>
    /// Validates an <c>out</c> argument before a call without reading its prior value (C# never reads an <c>out</c> argument
    /// on entry, and an inline <c>out var x</c> or <c>out _</c> has no prior value to lower).
    /// </summary>
    private SmtTypedTerm LowerOutArgumentEntry(IArgumentOperation arg, IInvocationOperation inv, bool emitObligations)
    {
        if (!emitObligations || _inQuantifierDepth > 0)
        {
            throw new ContractLoweringException(
                $"The out argument '{arg.Value.Syntax}' in '{inv.Syntax}' is not supported inside a specification or quantifier.");
        }

        var outType = arg.Parameter?.Type ?? arg.Value.Type
            ?? throw new ContractLoweringException($"The out argument '{arg.Value.Syntax}' has no type.");
        return new SmtTypedTerm(_types.GetDefaultTerm(outType), outType);
    }

    /// <summary>
    /// Binds a modelled <c>out</c> parameter (<c>Math.DivRem</c>, <c>TryParse</c>, <c>TryGetValue</c>, ...) to its exact SSA
    /// term in <paramref name="env"/> and marks it so <see cref="HavocByReferenceArguments"/> does not overwrite it.
    /// </summary>
    internal void BindOutArgument(IInvocationOperation? inv, int parameterOrdinal, SmtTypedTerm value, BlockEnv? env)
    {
        if (inv is null || env is null)
        {
            return;
        }

        var arg = inv.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == parameterOrdinal && a.Parameter.RefKind == RefKind.Out);
        if (arg is null)
        {
            return;
        }

        var target = arg.Value;
        while (target is IDeclarationExpressionOperation decl)
        {
            target = decl.Expression;
        }

        if (target is IDiscardOperation)
        {
            _boundOutArguments.Add(arg);
            return;
        }

        if (target is not (ILocalReferenceOperation or IFlowCaptureReferenceOperation))
        {
            throw new ContractLoweringException(
                $"The out argument '{arg.Value.Syntax}' in '{inv.Syntax}' must be a local variable or '_'.");
        }

        AssignTarget(target, value, env);
        _boundOutArguments.Add(arg);
    }

    /// <summary>
    /// After a call, each variable passed as <c>out</c> or <c>ref</c> holds a value the callee chose: anything of its
    /// type (no contract can say which, since verified methods take no <c>ref</c>/<c>out</c> parameters), unless a modelled
    /// framework call already bound the exact <c>out</c> value via <see cref="BindOutArgument"/>. The object
    /// a constructor builds is handled by <see cref="HavocThisIfPassedByReference"/>.
    /// </summary>
    private void HavocByReferenceArguments(ImmutableArray<IArgumentOperation> arguments, BlockEnv env)
    {
        foreach (var arg in arguments)
        {
            if (_boundOutArguments.Remove(arg))
            {
                continue;
            }

            if (arg.Parameter?.RefKind is not (RefKind.Ref or RefKind.Out) || (BuildsThis && WritesThis(arg)))
            {
                continue;
            }

            var target = arg.Value;
            while (target is IDeclarationExpressionOperation decl)
            {
                target = decl.Expression;
            }

            if (target is IDiscardOperation)
            {
                continue;
            }

            if (target is not (ILocalReferenceOperation or IParameterReferenceOperation or IFlowCaptureReferenceOperation or
                IMemberReferenceOperation { Instance: ILocalReferenceOperation or IParameterReferenceOperation }) ||
                target.Type is null)
            {
                throw new ContractLoweringException(
                    $"The {arg.Parameter.RefKind.ToString().ToLowerInvariant()} argument '{arg.Value.Syntax}' is not modelled: pass a local variable.");
            }

            SmtTypedTerm fresh;
            _withoutTypeRules++;
            try
            {
                // The callee proves the parts of what it stores that its parameter's type says are not null, not the variable's (#342).
                fresh = BindSsaValue("byref_" + SmtTypeSystem.SymbolPart(arg.Parameter.Name),
                    new SmtTypedTerm(_types.GetDefaultTerm(target.Type), _translator.PartsAsKnown(_types.Resolve(arg.Parameter.Type), target.Type)), isFreshFreeSymbol: true);
                EmitTypeAssumptions(fresh, arg.Syntax.GetLocation());
            }
            finally
            {
                _withoutTypeRules--;
            }
            AssignTarget(target, fresh, env);
        }
    }
}
