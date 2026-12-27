using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Verifiable.Core;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>What the one-answer check found for a method.</summary>
internal enum OneAnswerStatus
{
    /// <summary>Any two results that meet the contract are equal: any body that passes is correct.</summary>
    Fixed,

    /// <summary>Some input has two different results that both meet the contract.</summary>
    Open,

    /// <summary>Open, and the method carries <c>[AnyValidResult]</c>.</summary>
    OpenAllowed,

    /// <summary>The solver could not decide, or the results cannot be compared.</summary>
    Inconclusive,

    /// <summary>The method has no postcondition about its result, so there is nothing to check.</summary>
    NoContract,
}

/// <summary>The outcome of the one-answer check for one method.</summary>
internal sealed record OneAnswerOutcome(
    string Symbol,
    OneAnswerStatus Status,
    string? Reason,
    IReadOnlyList<KeyValuePair<string, string>> Input,
    string? Result1,
    string? Result2,
    IReadOnlyList<string> Clauses,
    Location Location,
    bool CacheMiss = false);

/// <summary>
/// Requirement R5: does a method's contract fix one answer? A probe method is added next to the method: the
/// same parameters plus two candidate results, the method's preconditions, both results meeting every
/// postcondition. The prover is asked whether the two results must be equal. A refutation is an input with two
/// different valid results.
/// </summary>
internal static class OneAnswerCheck
{
    private const string ProbePrefix = "__VerifiableOneAnswer_";
    private const string R1 = "__r1";
    private const string R2 = "__r2";

    /// <summary>The ordinary methods with a body, a result, and a contract block, in verified scope.</summary>
    public static bool IsCandidate(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary &&
        !method.ReturnsVoid &&
        !method.IsAbstract &&
        InvariantViewCheck.ProvedByThisBuild(method, method.ContainingAssembly) &&
        !method.Name.StartsWith(ProbePrefix, StringComparison.Ordinal) &&
        !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) &&
        !(method.Name == "IsValid" && method.IsStatic) &&
        !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.InvariantAttr) &&
        method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is MethodDeclarationSyntax;

    /// <summary>The marker's reason, or <see langword="null"/> when the method is not marked.</summary>
    public static string? AnyValidReason(IMethodSymbol method)
    {
        var any = method.GetAttributes().FirstOrDefault(a => Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass) == "Verifiable.Contracts.AnyValidResultAttribute");
        return any is null ? null : any.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty;
    }

    public static OneAnswerOutcome Check(
        Compilation compilation,
        IMethodSymbol method,
        string? z3Path,
        int timeoutMs,
        bool closedEnums = false,
        bool nonDefaultImmutableArrays = false,
        string? cacheDirectory = null,
        System.Threading.CancellationToken cancellationToken = default,
        bool cacheOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var decl = (MethodDeclarationSyntax)method.DeclaringSyntaxReferences.First().GetSyntax(cancellationToken);
        var location = decl.Identifier.GetLocation();
        var symbol = $"{method.ContainingType?.Name}.{method.Name}";
        var anyReason = AnyValidReason(method);

        var calls = LeadingContractBlock.GetLeadingSpecCalls(decl, c => SpecName(c) is not null);
        var requires = calls.Where(c => SpecName(c) is "Requires" or "RequiresWhen").ToList();
        var ensures = calls.Where(c => SpecName(c) is "Ensures" or "EnsuresWhen").ToList();
        var clauses = ensures
            .Select(Clause)
            .Where(c => c is not null)
            .Select(c => c!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        OneAnswerOutcome Result(
            OneAnswerStatus s,
            string? reason = null,
            IReadOnlyList<KeyValuePair<string, string>>? input = null,
            string? r1 = null,
            string? r2 = null,
            bool cacheMiss = false) =>
            new(symbol, s, reason, input ?? Array.Empty<KeyValuePair<string, string>>(), r1, r2, clauses, location, cacheMiss);

        if (ensures.Count == 0)
        {
            return Result(OneAnswerStatus.NoContract, "The method has no postcondition about its result.");
        }

        if (method.IsAsync || method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            return Result(OneAnswerStatus.Inconclusive, "Async, ref and out members are not covered by the one-answer check.");
        }

        var posts = new List<(string R1, string R2)>();
        foreach (var e in ensures)
        {
            var p = Postcondition(e);
            if (p is null)
            {
                return Result(OneAnswerStatus.Inconclusive, $"Cannot read the postcondition `{e}`.");
            }
            posts.Add(p.Value);
        }

        var returnType = decl.ReturnType.ToString();
        var probeName = ProbePrefix + method.Name;
        var parameters = decl.ParameterList.Parameters.Select(p => p.ToString())
            .Concat(new[] { $"{returnType} {R1}", $"{returnType} {R2}" });
        var both = string.Join(" && ", posts.Select(p => $"({p.R1})").Concat(posts.Select(p => $"({p.R2})")));
        var probeText =
            "[global::Verifiable.Contracts.VerifiableAttribute]\n" +
            $"{(method.IsStatic ? "public static " : "public ")}bool {probeName}{decl.TypeParameterList}({string.Join(", ", parameters)}){string.Concat(decl.ConstraintClauses.Select(c => " " + c))}\n" +
            "{\n" +
            string.Concat(requires.Select(r => "    " + r + ";\n")) +
            $"    global::Verifiable.Contracts.Spec.Requires({both}, \"Both results meet the contract.\");\n" +
            "    global::Verifiable.Contracts.Spec.Ensures<bool>(__ok => __ok, \"The contract fixes one answer.\");\n" +
            $"    return {Same(method.ReturnType)};\n" +
            "}\n";

        var probe = SyntaxFactory.ParseMemberDeclaration(probeText);
        var typeDecl = decl.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (probe is not MethodDeclarationSyntax || typeDecl is null)
        {
            return Result(OneAnswerStatus.Inconclusive, "Could not build the probe.");
        }

        var oldTree = decl.SyntaxTree;
        var newRoot = oldTree.GetRoot(cancellationToken).ReplaceNode(typeDecl, typeDecl.AddMembers(probe));
        var newTree = oldTree.WithRootAndOptions(newRoot, oldTree.Options);
        var probed = compilation.ReplaceSyntaxTree(oldTree, newTree);
        var probeDecl = newTree.GetRoot(cancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.ValueText == probeName && m.ParameterList.Parameters.Count == decl.ParameterList.Parameters.Count + 2);
        if (probeDecl is null)
        {
            return Result(OneAnswerStatus.Inconclusive, "Could not build the probe.");
        }

        var model = probed.GetSemanticModel(newTree);
        var compileError = model.GetDiagnostics(probeDecl.Span, cancellationToken).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error && !d.IsWarningAsError);
        if (compileError is not null)
        {
            return Result(OneAnswerStatus.Inconclusive,
                $"Two results of type `{returnType}` cannot be compared with `==` ({compileError.Id}: {compileError.GetMessage()}).");
        }

        var probeSymbol = model.GetDeclaredSymbol(probeDecl, cancellationToken);
        var op = model.GetOperation(probeDecl, cancellationToken);
        var cfg = op switch
        {
            Microsoft.CodeAnalysis.Operations.IMethodBodyOperation mbo => ControlFlowGraph.Create(mbo),
            Microsoft.CodeAnalysis.Operations.IBlockOperation blk => ControlFlowGraph.Create(blk),
            _ => null,
        };
        if (probeSymbol is null || op is null || cfg is null)
        {
            return Result(OneAnswerStatus.Inconclusive, "Could not build the probe.");
        }

        ProofOutcomeView lowered;
        try
        {
            // A result that is an immutable collection is compared by its items, not by reference (#202).
            var lowerer = new CfgSsaLowerer(probed, probeSymbol, closedEnums: closedEnums, nonDefaultImmutableArrays: nonDefaultImmutableArrays,
                extensionalCollectionEquality: true);
            var outcome = lowerer.Lower(cfg, System.Collections.Immutable.ImmutableArray.Create(op));
            lowered = new ProofOutcomeView(outcome.Obligations, outcome.Errors.Select(e => $"{e.Contract}: {e.Error}").ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result(OneAnswerStatus.Inconclusive, $"Internal error while translating the contract ({ex.GetType().Name}).");
        }

        if (lowered.Errors.Count > 0)
        {
            return Result(OneAnswerStatus.Inconclusive, $"The contract cannot be translated for the check: {lowered.Errors[0]}");
        }

        var ob = lowered.Obligations.FirstOrDefault(o => o.Kind == "Postcondition");
        if (ob is null)
        {
            return Result(OneAnswerStatus.Inconclusive, "The contract produced nothing to check.");
        }

        var script = VerifiableSmtAnalyzer.BuildQueryScript(ob);
        var res = Z3SolverRunner.Execute(script, z3Path, oldTree.FilePath, timeoutMs, cacheDirectory: cacheDirectory, cancellationToken: cancellationToken, cacheOnly: cacheOnly);
        if (res.CacheMiss)
        {
            return Result(OneAnswerStatus.Inconclusive, null, cacheMiss: true);
        }
        switch (ProofKernel.Decide(res.Status))
        {
            case ObligationVerdict.Proved:
                return Result(OneAnswerStatus.Fixed);
            case ObligationVerdict.Refuted:
                var input = new List<KeyValuePair<string, string>>();
                string? v1 = null, v2 = null;
                foreach (var (paramName, smtName) in ob.TrackedParameters)
                {
                    if (!res.Model.TryGetValue(smtName, out var val)) continue;
                    val = System.Text.RegularExpressions.Regex.Replace(val, @"\s+", " ").Trim();
                    if (paramName == R1) v1 = val;
                    else if (paramName == R2) v2 = val;
                    else input.Add(new KeyValuePair<string, string>(paramName, val));
                }
                input.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                if (anyReason is not null)
                {
                    return Result(OneAnswerStatus.OpenAllowed, anyReason, input, v1, v2);
                }
                if (IsSequenceOfPlainItems(method.ReturnType))
                {
                    // An ImmutableArray, ImmutableList, ImmutableStack or ImmutableQueue is its count and its items at the indexes
                    // below it, all of which the model ties to a real collection: two results with different items are two answers.
                    return Result(OneAnswerStatus.Open, null, input, v1, v2);
                }
                if (IsMapOrSet(method.ReturnType))
                {
                    return Result(OneAnswerStatus.Inconclusive,
                        "The two results differ, but the model of a dictionary or set does not tie its Count to its keys, so the two may not both exist; check the witness by hand.",
                        input, v1, v2);
                }
                if (HoldsCollection(method.ReturnType))
                {
                    // The solver's model of a collection carries state nobody can observe (what an array holds for a
                    // key that is not in the dictionary), so two results can differ only there. Not reported as a proven gap.
                    return Result(OneAnswerStatus.Inconclusive,
                        "The two results differ, but the result holds a collection and the difference may only be in state the collection model does not expose; check the witness by hand.",
                        input, v1, v2);
                }
                return Result(OneAnswerStatus.Open, null, input, v1, v2);
            case ObligationVerdict.SolverMissing:
                return Result(OneAnswerStatus.Inconclusive, "Z3 was not found.");
            default:
                return Result(OneAnswerStatus.Inconclusive,
                    $"Z3 returned {res.Status}" + (string.IsNullOrWhiteSpace(res.ErrorMessage) ? "." : $": {res.ErrorMessage}"));
        }
    }

    /// <summary>
    /// The text that says the two results are the same answer. A <c>Result&lt;T, TError&gt;</c> is the same when both succeed
    /// with equal values or both fail with equal errors: the unused payload of the other case is not part of the answer.
    /// </summary>
    private static string Same(ITypeSymbol returnType) =>
        returnType is INamedTypeSymbol named &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal)
            ? $"{R1}.IsSuccess == {R2}.IsSuccess && ({R1}.IsSuccess ? {R1}.Value == {R2}.Value : {R1}.Error == {R2}.Error)"
            : $"{R1} == {R2}";

    private static string? ImmutableDefinition(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true } named && string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkNamespace(named), "System.Collections.Immutable", StringComparison.Ordinal)
            ? named.OriginalDefinition.ToDisplayString()
            : null;

    /// <summary>An immutable sequence (array, list, stack, queue) whose items hold no collection, so the model's items are all of it (#202).</summary>
    private static bool IsSequenceOfPlainItems(ITypeSymbol type) =>
        ImmutableDefinition(type) is "System.Collections.Immutable.ImmutableArray<T>" or "System.Collections.Immutable.ImmutableList<T>" or
            "System.Collections.Immutable.ImmutableStack<T>" or "System.Collections.Immutable.ImmutableQueue<T>" &&
        !HoldsCollection(((INamedTypeSymbol)type).TypeArguments[0]);

    private static bool IsMapOrSet(ITypeSymbol type) =>
        ImmutableDefinition(type) is "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableHashSet<T>" or
            "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableSortedSet<T>";

    /// <summary>Whether a value of <paramref name="type"/> contains an immutable collection, through records, tuples and type arguments.</summary>
    private static bool HoldsCollection(ITypeSymbol type)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var ancestors = new Stack<ITypeSymbol>();
        var larger = 0;
        return Holds(type);

        bool Holds(ITypeSymbol part)
        {
            if (!seen.Add(part)) return false;
            if (part is IArrayTypeSymbol) return true;
            if (part is not INamedTypeSymbol named) return false;
            // A name match makes this advisory check stricter, never looser, so it need not be .NET's (#250).
            if (named.OriginalDefinition.ContainingNamespace?.ToDisplayString() is "System.Collections.Immutable" or "System.Collections.Generic") return true;
            // A type that grows as it nests has no last part (#366): it may hold one, the strict answer.
            if (RuledShape.GrowsPastTheWalk(named, ancestors, ref larger)) return true;
            ancestors.Push(named);
            var holds = named.TypeArguments.Any(Holds) || (named.TypeKind is TypeKind.Class or TypeKind.Struct &&
                named.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic).Any(f => Holds(f.Type)));
            ancestors.Pop();
            return holds;
        }
    }

    private sealed record ProofOutcomeView(IReadOnlyList<ProofObligation> Obligations, IReadOnlyList<string> Errors);

    private static string? SpecName(InvocationExpressionSyntax call)
    {
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax g, Expression: var e } when IsSpec(e) => g.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax i, Expression: var e } when IsSpec(e) => i.Identifier.ValueText,
            _ => null,
        };
        return name is "Requires" or "RequiresWhen" or "Ensures" or "EnsuresWhen" or "LoopInvariant" or "Decreases" ? name : null;
    }

    // By syntax (#250): this check only advises (it proves nothing, and trusts nothing it matches).
    private static bool IsSpec(ExpressionSyntax e) => e.ToString() is "Spec" or "Verifiable.Contracts.Spec" or "global::Verifiable.Contracts.Spec";

    private static string? Clause(InvocationExpressionSyntax call)
    {
        var name = SpecName(call);
        if (name is null) return null;
        return SpecCallArguments.Get(call, name, SpecCallArguments.ClauseOrdinal(name)) is LiteralExpressionSyntax lit &&
               lit.IsKind(SyntaxKind.StringLiteralExpression)
            ? lit.Token.ValueText
            : null;
    }

    /// <summary>The postcondition with the result renamed to <c>__r1</c> and to <c>__r2</c>, as C# text.</summary>
    private static (string R1, string R2)? Postcondition(InvocationExpressionSyntax ensures)
    {
        var name = SpecName(ensures)!;
        var isWhen = name == "EnsuresWhen";
        var guard = isWhen ? SpecCallArguments.Get(ensures, name, 0) : null;
        var body = SpecCallArguments.Get(ensures, name, isWhen ? 1 : 0);
        if (body is null || (isWhen && guard is null)) return null;

        string Rename(string to)
        {
            ExpressionSyntax renamed;
            switch (body)
            {
                case SimpleLambdaExpressionSyntax { ExpressionBody: { } eb } sl:
                    renamed = new Renamer(sl.Parameter.Identifier.ValueText, to).Visit(eb) as ExpressionSyntax ?? eb;
                    break;
                case ParenthesizedLambdaExpressionSyntax { ExpressionBody: { } pb } pl when pl.ParameterList.Parameters.Count == 1:
                    renamed = new Renamer(pl.ParameterList.Parameters[0].Identifier.ValueText, to).Visit(pb) as ExpressionSyntax ?? pb;
                    break;
                default:
                    renamed = new ResultCallRenamer(to).Visit(body) as ExpressionSyntax ?? body;
                    break;
            }
            return guard is null ? renamed.ToString() : $"(!({guard}) || ({renamed}))";
        }

        return (Rename(R1), Rename(R2));
    }

    /// <summary>Renames a lambda parameter, leaving nested lambdas that shadow it alone.</summary>
    private sealed class Renamer(string from, string to) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            var isMemberName = node.Parent is MemberAccessExpressionSyntax ma && ma.Name == node;
            var isArgumentLabel = node.Parent is NameColonSyntax;
            return node.Identifier.ValueText == from && !isMemberName && !isArgumentLabel
                ? SyntaxFactory.IdentifierName(to).WithTriviaFrom(node)
                : node;
        }

        public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) =>
            node.Parameter.Identifier.ValueText == from ? node : base.VisitSimpleLambdaExpression(node);
    }

    /// <summary>Replaces <c>Spec.Result&lt;T&gt;()</c> with a named result.</summary>
    private sealed class ResultCallRenamer(string to) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node) =>
            node.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Result" } ma2 } ma &&
            IsSpec(ma.Expression)
                ? SyntaxFactory.IdentifierName(to).WithTriviaFrom(node)
                : base.VisitInvocationExpression(node);
    }
}
