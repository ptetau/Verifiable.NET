using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

// #330: the one funnel for running user code. What must hold before user code runs is checked here and nowhere else
// (UserCodeFunnelTests): the code and its type's static initialization were checked, no static dispatch through a type
// parameter, the recursion edge, the argument rules, the receiver's validity and the callee's Spec.Requires. A site that
// leaves a part out names it (Omits) and says why. After a body is lowered, a call it makes that never came here is
// refused (RefuseCallsThatSkippedTheFunnel).
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The parts of <see cref="EnterUserCode"/> that a site leaves out.</summary>
    [System.Flags]
    private enum Omits
    {
        None = 0,

        /// <summary>Checked code, static dispatch, static initialization, and the refusal of code the prover cannot see.</summary>
        CheckedCode = 1,

        /// <summary>The recursion edge (<c>Spec.Decreases</c>).</summary>
        Recursion = 2,

        /// <summary>The receiver's validity rules.</summary>
        ReceiverValidity = 4,

        /// <summary>
        /// What is done with the operands of a call: the argument rules, the receiver's validity, <c>Spec.Requires</c>, and
        /// the refusal of a delegate or an unmodelled .NET member (<see cref="RefuseUnmodelledImplementationCall"/>). The
        /// recursion edge is not part of it.
        /// </summary>
        CallBlock = 8,
    }

    /// <summary>The user code that entered the funnel.</summary>
    private readonly HashSet<IMethodSymbol> _entered = new([], SymbolEqualityComparer.Default);

    /// <summary>Where user code runs. A site that omits <see cref="Omits.CallBlock"/> gives only the operands its recursion measure reads.</summary>
    private readonly record struct UserCodeSite(Omits Omits, SmtTypedTerm? Receiver = null, IReadOnlyList<SmtTypedTerm>? Args = null,
        string Gamma = "true", Location? Location = null);

    /// <summary>What a call that passed the funnel is lowered with: its operands (large ones named) and its contract.</summary>
    private readonly record struct EnteredCall(SmtTypedTerm? Receiver, IReadOnlyList<SmtTypedTerm> Args, MethodSpecs Specs,
        BlockEnv CalleeEnv, IReadOnlyList<string> Requires);

    /// <summary>Checks that <paramref name="target"/> may run at <paramref name="site"/>. Null when the site omits the call block.</summary>
    private EnteredCall? EnterUserCode(IMethodSymbol? target, UserCodeSite site)
    {
        var runs = !site.Omits.HasFlag(Omits.CheckedCode);
        // Code of another assembly is relied on only when that assembly recorded it as checked (#250).
        if (runs)
        {
            RequireCheckedCode(target);
            RefuseSynthesizedPreconditions(target);
        }

        if (target is not null) _entered.Add(CallGraphNode(target));
        if (!site.Omits.HasFlag(Omits.CallBlock)) return EnterCall(target!, site, runs);
        if (target is not null && !site.Omits.HasFlag(Omits.Recursion))
        {
            CheckRecursiveCall(target, receiver: null, site.Args ?? System.Array.Empty<SmtTypedTerm>(), site.Gamma, site.Location!);
        }

        return null;
    }

    /// <summary>
    /// A member the compiler wrote (a record's <c>GetHashCode</c> or <c>ToString</c>, a class's implicit constructor) checks
    /// no precondition of what it calls, and the proof does not see the values it calls with, so one that calls a member
    /// with a precondition is refused.
    /// </summary>
    private void RefuseSynthesizedPreconditions(IMethodSymbol? member)
    {
        if (member is null)
        {
            return;
        }

        var pending = new Stack<IMethodSymbol>();
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        pending.Push(member.OriginalDefinition);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!current.IsImplicitlyDeclared || !seen.Add(current) || !CheckedCodeRules.TryGetSynthesizedCallees(current, out var callees, out _))
            {
                continue;
            }

            foreach (var callee in callees.Select(c => c.OriginalDefinition))
            {
                if (ExtractMethodSpecs(_compilation, callee, default).Requires.Count > 0)
                {
                    throw new ContractLoweringException(
                        $"'{member.ContainingType.Name}.{member.Name}', which the compiler wrote, calls '{callee.ContainingType.Name}.{callee.Name}', whose Spec.Requires is not checked there. " +
                        $"Write '{member.Name}' yourself, or remove the precondition.");
                }

                pending.Push(callee);
            }
        }
    }

    /// <summary>
    /// Refuses (<c>VER101</c>) each call <paramref name="body"/> makes as it runs (<see cref="ExecutedCalls.Of"/>) that never
    /// entered the funnel, so a way of running code that the lowering does not know is not proved.
    /// </summary>
    private void RefuseCallsThatSkippedTheFunnel(IOperation? body)
    {
        // A body that already failed to lower is refused, and its later calls were never reached.
        if (body is null || _errors.Count > 0)
        {
            return;
        }

        foreach (var op in body.DescendantsAndSelf())
        {
            if (IsInsideSpecCall(op) || IsAnnotationFragment(op))
            {
                continue;
            }

            foreach (var call in ExecutedCalls.Of(op))
            {
                if (call.Method is { } method && RunsUserCode(method) && !HasEntered(method))
                {
                    _errors.Add((_method.Name, op.Syntax.GetLocation(),
                        $"'{op.Syntax}' runs '{method.ContainingType?.Name}.{method.Name}' ({call.Why}), and the prover did not check that call. " +
                        "Call it explicitly, or move this code out of verified code."));
                }
            }
        }
    }

    private bool RunsUserCode(IMethodSymbol method) =>
        method.ContainingType is { } type && !CheckedCodeRules.IsTrivialCompilerWritten(method) &&
        !NeedsNoCheck(_compilation, method.OriginalDefinition, type) &&
        // The .NET regex generator writes it, and the prover models the pattern instead of calling it.
        !VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(method.AssociatedSymbol ?? method, out _, out _);

    /// <summary>Whether <paramref name="listed"/>, or an override or implementation of it, entered the funnel.</summary>
    private bool HasEntered(IMethodSymbol listed)
    {
        var target = CallGraphNode((listed.ReducedFrom ?? listed).OriginalDefinition);
        return _entered.Contains(target) || _entered.Any(e => Overrides(e, target) ||
            target.ContainingType.TypeKind == TypeKind.Interface &&
            SymbolEqualityComparer.Default.Equals(e.ContainingType.FindImplementationForInterfaceMember(target)?.OriginalDefinition, e.OriginalDefinition));
    }

    private static bool Overrides(IMethodSymbol method, IMethodSymbol declared)
    {
        for (var cur = method.OverriddenMethod; cur is not null; cur = cur.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declared))
            {
                return true;
            }
        }

        return false;
    }

    private EnteredCall EnterCall(IMethodSymbol method, UserCodeSite site, bool runs)
    {
        var (args, receiver) = ShareLargeCallOperands(site.Args!, site.Receiver);
        var gamma = site.Gamma;
        var loc = site.Location!;

        RefuseUnmodelledImplementationCall(method, runs);

        if (!site.Omits.HasFlag(Omits.Recursion))
        {
            CheckRecursiveCall(method, receiver, args, gamma, loc);
        }

        var specs = ExtractMethodSpecs(_compilation, method, default);
        _errors.AddRange(specs.Errors);
        var calleeEnv = BindCalleeParameters(method, specs, receiver, args, gamma, loc);

        EmitArgumentValidityObligations(method, args, gamma, loc);
        if (!site.Omits.HasFlag(Omits.ReceiverValidity)) EmitReceiverValidityObligations(method, receiver, gamma, loc);

        var requires = CheckMethodRequires(method, specs, calleeEnv, gamma, loc);
        return new EnteredCall(receiver, args, specs, calleeEnv, requires);
    }

    /// <summary>
    /// Refuses (<see cref="ContractLoweringException"/>, so <c>VER101</c> at the caller) a use of <paramref name="member"/>
    /// when its code, or the static initialization of its type, was not checked (<see cref="UncheckedCodeReason(Compilation, IMethodSymbol)"/>).
    /// </summary>
    private void RequireCheckedCode(IMethodSymbol? member)
    {
        if (member is null)
        {
            return;
        }

        if (UncheckedCodeReason(_compilation, member) is { } reason)
        {
            // Checking the member would not help a call that is refused for its dispatch, so that is the reason to give.
            RefuseStaticDispatch(member);
            throw new ContractLoweringException(reason);
        }

        if (RunsStaticInitializationFirst(member))
        {
            RequireCheckedStaticInitialization(member.ContainingType);
        }

        RefuseStaticDispatch(member);
    }

    /// <summary>
    /// Refuses a static virtual or static abstract interface member (#411). C# calls one only through a type parameter, so
    /// the member that runs is the type argument's, which nothing here checked: the rule of an instance call on a value of
    /// a type parameter (<see cref="ResolveVirtualCallTarget"/>), whatever the interface member is marked with.
    /// </summary>
    private static void RefuseStaticDispatch(IMethodSymbol member)
    {
        if (!member.IsStatic || !(member.IsVirtual || member.IsAbstract))
        {
            return;
        }

        var kind = member.IsAbstract ? "abstract" : "virtual";
        var name = member.AssociatedSymbol?.Name ?? member.Name;
        throw new ContractLoweringException(
            $"Call to the static {kind} member '{member.ContainingType.Name}.{name}' through a type parameter cannot be verified: " +
            "any type may supply its own version, which may throw or give another value. Pass the value in, or call the member on a named checked type.");
    }

    /// <summary>Names a long argument and the receiver once, so that a callee that reads them many times stays linear in size.</summary>
    private (IReadOnlyList<SmtTypedTerm> Args, SmtTypedTerm? Receiver) ShareLargeCallOperands(IReadOnlyList<SmtTypedTerm> args, SmtTypedTerm? receiver)
    {
        // The contract and body read each argument as often as they name the parameter: a large argument is named once,
        // so nested expression-bodied helpers (`H2(a, b) => H1(H1(b, a), H1(a, b))`) grow linearly, not exponentially
        // (#218). The name is a define-fun, which the solver reads as the term itself.
        if (_inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0 && args.Any(a => a.Term.Length > 48))
        {
            args = args.Select(a => ShareTerm("arg", a)).ToList();
        }
        if (receiver is not null && _inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0)
        {
            receiver = ShareTerm("recv", receiver);
        }

        return (args, receiver);
    }
}
