using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>Reads the contracts of a method: its Spec calls, the contract of a partial implementation, and the contract another assembly recorded.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>What reading the contracts of one method needs, and where the contracts it finds go.</summary>
    private sealed record SpecWalk(
        Compilation Compilation,
        IMethodSymbol Method,
        MethodSpecs Specs,
        Dictionary<ILoopOperation, LoopSpecGroup> LoopGroups,
        Dictionary<ILoopOperation, HashSet<SyntaxNode>> LoopLeadingCalls);

    /// <summary>One call of a Spec method, with what every kind of clause reads from it.</summary>
    private sealed record SpecCall(IInvocationOperation Inv, Location Loc, string Text, string? Because, string? Clause);

    /// <summary>The contract of <paramref name="method"/>: the one it states, and those of the checked interfaces' methods it implements.</summary>
    private static MethodSpecs ExtractMethodSpecs(Compilation compilation, IMethodSymbol method, ImmutableArray<IOperation> existingBlocks)
    {
        var specs = ExtractOwnSpecs(compilation, method, existingBlocks);
        AddContractsOfCheckedInterfaces(compilation, method, specs);
        return specs;
    }

    private static MethodSpecs ExtractOwnSpecs(
        Compilation compilation,
        IMethodSymbol method,
        ImmutableArray<IOperation> existingBlocks)
    {
        if (existingBlocks.IsDefaultOrEmpty && VerifiableSymbolHelpers.PartialImplementation(method) is { } partialImpl)
        {
            return BindPartialImplementationSpecs(compilation, partialImpl);
        }

        var specs = new MethodSpecs();
        var roots = CollectSpecRoots(compilation, method, existingBlocks);

        if (roots.Count == 0 &&
            existingBlocks.IsDefaultOrEmpty &&
            CrossAssemblyContractCache.TryGetMethodSpecs(compilation, method, out var extReqs, out var extEns))
        {
            AddExternalSpecs(specs, extReqs, extEns);

            return specs;
        }

        var loopGroups = new Dictionary<ILoopOperation, LoopSpecGroup>();
        var loopLeadingCalls = new Dictionary<ILoopOperation, HashSet<SyntaxNode>>();
        var walk = new SpecWalk(compilation, method, specs, loopGroups, loopLeadingCalls);

        foreach (var root in roots)
        {
            WalkSpecs(root, enclosingLoop: null, walk);
        }

        return specs;
    }

    /// <summary>The contract of a partial method: written in the implementing declaration, against its parameters.</summary>
    private static MethodSpecs BindPartialImplementationSpecs(Compilation compilation, IMethodSymbol partialImpl)
    {
        // A call binds to a partial method's defining declaration, which has no body; the contract is written in the
        // implementing declaration, against its parameters (#252: before, a caller assumed no precondition at all).
        var implSpecs = ExtractOwnSpecs(compilation, partialImpl, default);
        var bound = new MethodSpecs();
        bound.MethodDecreases.AddRange(implSpecs.MethodDecreases);
        bound.AnnotationCalls.UnionWith(implSpecs.AnnotationCalls);
        bound.Requires.AddRange(implSpecs.Requires.Select(r => r.StubMethod is null ? r with { StubMethod = partialImpl } : r));
        bound.Ensures.AddRange(implSpecs.Ensures.Select(e => e.StubMethod is null ? e with { StubMethod = partialImpl } : e));
        bound.Loops.AddRange(implSpecs.Loops);
        bound.Errors.AddRange(implSpecs.Errors);
        return bound;
    }

    /// <summary>The operations to read contracts from: the blocks given, or the method's bodies in this compilation.</summary>
    private static List<IOperation> CollectSpecRoots(Compilation compilation, IMethodSymbol method, ImmutableArray<IOperation> existingBlocks)
    {
        var roots = new List<IOperation>();

        if (!existingBlocks.IsDefaultOrEmpty)
        {
            roots.AddRange(existingBlocks);
        }
        else
        {
            foreach (var synRef in method.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if (!compilation.SyntaxTrees.Contains(syn.SyntaxTree))
                {
                    continue;
                }

                var model = compilation.GetSemanticModel(syn.SyntaxTree);
                if (model.GetOperation(syn) is { } bodyOp)
                {
                    roots.Add(bodyOp);
                }
            }
        }

        return roots;
    }

    /// <summary>The contract another assembly recorded for the method.</summary>
    private static void AddExternalSpecs(MethodSpecs specs, IReadOnlyList<CrossAssemblyContractCache.StubEntry> extReqs, IReadOnlyList<CrossAssemblyContractCache.StubEntry> extEns)
    {
        foreach (var req in extReqs)
        {
            specs.Requires.Add(new RequiresSpec(
                req.Expression,
                Location.None,
                $"Spec.Requires({req.RawExpression})",
                req.Description,
                req.StubMethod));
        }

        foreach (var ens in extEns)
        {
            var resultParam = ens.StubMethod.Parameters.LastOrDefault(p => p.Name == CrossAssemblyContractCache.ResultPlaceholder);
            specs.Ensures.Add(new EnsuresSpec(
                resultParam,
                ens.Expression,
                Location.None,
                $"Spec.Ensures({ens.RawExpression})",
                ens.Description,
                ens.StubMethod));
        }
    }

    /// <summary>Walks the operations of a body and records each Spec call; a nested function is not read.</summary>
    private static void WalkSpecs(IOperation op, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        if (op is ILocalFunctionOperation or IAnonymousFunctionOperation)
        {
            return;
        }

        if (op is ILoopOperation loopOp)
        {
            if (!walk.LoopGroups.ContainsKey(loopOp))
            {
                RegisterLoop(loopOp, walk);
            }

            foreach (var child in op.ChildOperations)
            {
                WalkSpecs(child, loopOp, walk);
            }
            return;
        }

        if (op is IInvocationOperation inv &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal) &&
            TryReadSpecCall(inv, enclosingLoop, walk))
        {
            return;
        }

        foreach (var child in op.ChildOperations)
        {
            WalkSpecs(child, enclosingLoop, walk);
        }
    }

    /// <summary>Starts the contract group of a loop, with the calls that lead its body.</summary>
    private static void RegisterLoop(ILoopOperation loopOp, SpecWalk walk)
    {
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;

        var grp = new LoopSpecGroup(loopOp, new(), new());
        loopGroups[loopOp] = grp;
        specs.Loops.Add(grp);
        loopLeadingCalls[loopOp] = LeadingLoopContractCalls(loopOp);
    }

    /// <summary>Records the clause of one Spec call. False when the call is no contract clause, so the walk goes on into it.</summary>
    private static bool TryAddSpecClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        switch (inv.TargetMethod.Name)
        {
            case "Requires" when inv.Arguments.Length is 2 or 3:
                specs.Requires.Add(new RequiresSpec(GetOrderedArgOp(inv, 0), loc, text, because, Clause: clause));
                return true;

            case "RequiresWhen" when inv.Arguments.Length is 3 or 4:
                specs.Requires.Add(new RequiresSpec(GetOrderedArgOp(inv, 1), loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
                return true;

            case "Ensures" when inv.TargetMethod.TypeArguments.Length == 1 && inv.Arguments.Length is 2 or 3:
                AddTypedEnsuresClause(call, walk);
                return true;

            case "Ensures" when inv.TargetMethod.TypeArguments.Length == 0 && inv.Arguments.Length is 2 or 3:
                specs.Ensures.Add(new EnsuresSpec(null, GetOrderedArgOp(inv, 0), loc, text, because, Clause: clause));
                return true;

            case "EnsuresWhen" when inv.TargetMethod.TypeArguments.Length == 1 && inv.Arguments.Length is 3 or 4:
                AddTypedEnsuresWhenClause(call, walk);
                return true;

            case "EnsuresWhen" when inv.TargetMethod.TypeArguments.Length == 0 && inv.Arguments.Length is 3 or 4:
                specs.Ensures.Add(new EnsuresSpec(null, GetOrderedArgOp(inv, 1), loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
                return true;

            case "LoopInvariant" when inv.Arguments.Length is 2 or 3:
                AddLoopInvariantClause(call, enclosingLoop, walk);
                return true;

            case "Decreases" when inv.Arguments.Length is 2 or 3:
                AddDecreasesClause(call, enclosingLoop, walk);
                return true;
        }

        return false;
    }

    /// <summary>Reads one Spec call: refuses a state change in its arguments, drops a misplaced Requires, records the clause.</summary>
    private static bool TryReadSpecCall(IInvocationOperation inv, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var compilation = walk.Compilation;
        var method = walk.Method;
        var specs = walk.Specs;

        var loc = inv.Syntax.GetLocation();
        var text = inv.Syntax.ToString();
        if (inv.TargetMethod.Name is "Ensures" or "EnsuresWhen" or "Requires" or "RequiresWhen" or "LoopInvariant" or "Decreases")
            specs.AnnotationCalls.Add(inv.Syntax);

        if (SpecArgumentStateChange(inv) is { } specEffect)
        {
            // #266: a contract is a fact, and the compiler removes the call with its arguments.
            specs.Errors.Add((text, loc, specEffect));
            return true;
        }

        var because = ReadBecause(inv);
        var clause = ClauseCatalog.FromInvocation(inv, method)?.Clause;

        // A Requires outside the leading contract block is not a precondition. VerifiableSmtAnalyzer reports it
        // as VER101; here it is dropped, so it is neither assumed at entry nor required of callers.
        if (inv.TargetMethod.Name is "Requires" or "RequiresWhen" &&
            !IsPreconditionCall(compilation, inv))
        {
            return true;
        }

        return TryAddSpecClause(new SpecCall(inv, loc, text, because, clause), enclosingLoop, walk);
    }

    /// <summary>The plain-English reason of a Spec call: its last argument, when it is written.</summary>
    private static string? ReadBecause(IInvocationOperation inv)
    {
        var isWhen = inv.TargetMethod.Name is "RequiresWhen" or "EnsuresWhen";
        var becauseIdx = isWhen ? 2 : 1;
        var because = inv.Arguments.Length > becauseIdx
            ? ExtractConstantStringArg(GetOrderedArgOp(inv, becauseIdx))
            : null;
        return because;
    }

    /// <summary>Spec.Ensures&lt;T&gt;: a postcondition about the result, written as a lambda.</summary>
    private static void AddTypedEnsuresClause(SpecCall call, SpecWalk walk)
    {
        var method = walk.Method;
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        var declaredType = inv.TargetMethod.TypeArguments[0];
        // The contract is written against the declaration: a generic method's Spec.Ensures<Box<T>> is checked
        // against the declaration's result, not an instantiation's Box<int> (#228).
        if (!SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method)) &&
            !SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method.OriginalDefinition)))
        {
            specs.Errors.Add((text, loc,
                $"Spec.Ensures<{declaredType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}> type argument does not match method return type '{ResultType(method).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'."));
            return;
        }

        if (!TryExtractLambdaPredicate(GetOrderedArgOp(inv, 0), out var lambdaParam, out var bodyExpr, out var lambdaError))
        {
            specs.Errors.Add((text, loc, lambdaError!));
            return;
        }

        specs.Ensures.Add(new EnsuresSpec(lambdaParam, bodyExpr!, loc, text, because, Clause: clause));
    }

    /// <summary>Spec.EnsuresWhen&lt;T&gt;: a guarded postcondition about the result, written as a lambda.</summary>
    private static void AddTypedEnsuresWhenClause(SpecCall call, SpecWalk walk)
    {
        var method = walk.Method;
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        var declaredType = inv.TargetMethod.TypeArguments[0];
        // The contract is written against the declaration: a generic method's Spec.EnsuresWhen<Box<T>> is checked
        // against the declaration's result, not an instantiation's Box<int> (#228).
        if (!SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method)) &&
            !SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method.OriginalDefinition)))
        {
            specs.Errors.Add((text, loc,
                $"Spec.EnsuresWhen<{declaredType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}> type argument does not match method return type '{ResultType(method).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'."));
            return;
        }

        if (!TryExtractLambdaPredicate(GetOrderedArgOp(inv, 1), out var lambdaParam, out var bodyExpr, out var lambdaError))
        {
            specs.Errors.Add((text, loc, lambdaError!));
            return;
        }

        specs.Ensures.Add(new EnsuresSpec(lambdaParam, bodyExpr!, loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
    }

    /// <summary>Spec.LoopInvariant: an invariant of the loop whose body it leads.</summary>
    private static void AddLoopInvariantClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;

        if (enclosingLoop is null)
        {
            specs.Errors.Add((text, loc, "Spec.LoopInvariant(...) must be called inside a loop body."));
            return;
        }
        if (!loopLeadingCalls[enclosingLoop].Contains(inv.Syntax))
        {
            loopGroups[enclosingLoop].Misplaced.Add((loc, text));
            return;
        }
        loopGroups[enclosingLoop].LoopInvariants.Add((GetOrderedArgOp(inv, 0), loc, text, because));
    }

    /// <summary>Spec.Decreases: the measure of its loop, or of the method when it is in the leading contract block.</summary>
    private static void AddDecreasesClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var compilation = walk.Compilation;
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;

        if (enclosingLoop is null)
        {
            if (IsPreconditionCall(compilation, inv))
            {
                specs.MethodDecreases.Add((GetOrderedArgOp(inv, 0), loc, text, because));
                return;
            }
            specs.Errors.Add((text, loc, "Spec.Decreases(...) must be called inside a loop body, or at the top of a recursive method."));
            return;
        }
        if (!loopLeadingCalls[enclosingLoop].Contains(inv.Syntax))
        {
            loopGroups[enclosingLoop].Misplaced.Add((loc, text));
            return;
        }
        loopGroups[enclosingLoop].Decreases.Add((GetOrderedArgOp(inv, 0), loc, text, because));
    }

    /// <summary>
    /// What a postcondition's result is: the return type, or for a constructor the type it builds, since its "result"
    /// is the object it built (#116).
    /// </summary>
    internal static ITypeSymbol ResultType(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Constructor && method.ContainingType is { } built ? built : method.ReturnType;

    private static bool TryExtractLambdaPredicate(
        IOperation argOp,
        out IParameterSymbol? param,
        out IOperation? bodyExpr,
        out string? error)
    {
        var cur = argOp;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
        }

        if (cur is IDelegateCreationOperation del)
        {
            cur = del.Target;
        }

        if (cur is IAnonymousFunctionOperation anon &&
            anon.Symbol.Parameters.Length == 1 &&
            anon.Body is { Operations.Length: 1 } block &&
            block.Operations[0] is IReturnOperation { ReturnedValue: { } retExpr })
        {
            param = anon.Symbol.Parameters[0];
            bodyExpr = retExpr;
            error = null;
            return true;
        }

        param = null;
        bodyExpr = null;
        error = "Spec.Ensures<TResult> requires a single-expression lambda predicate such as 'result => ...'.";
        return false;
    }
}
