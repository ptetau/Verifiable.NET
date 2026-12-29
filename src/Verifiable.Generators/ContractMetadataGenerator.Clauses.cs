using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers;
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

// The Spec.Requires and Spec.Ensures calls of a member. Only a Requires in the leading contract block is a precondition (the
// analyzer reports any other as VER101), so only those are exported. A precondition that cannot be exported is written as a
// fail-closed marker and reported; a postcondition is reported and left out, which only weakens what callers may assume (#101).
// An interface's postcondition gets a marker too: a type of another assembly that implements the member must be held to it.
partial class ContractMetadataGenerator
{
    /// <summary>The member whose clauses are exported. Its postconditions are about a result, unless it is a lemma.</summary>
    private sealed record ClauseSource(SemanticModel Model, IMethodSymbol Method, string MemberId, bool AllowInternal, bool IsLemma)
    {
        public bool IsConstructor => Method.MethodKind == MethodKind.Constructor;

        /// <summary>A constructor's postconditions are about the object it built: <see langword="this"/> and the result (#116).</summary>
        public bool ExportsPostconditions => !Method.ReturnsVoid || IsConstructor || IsLemma;

        public bool IsOfInterface => Method.ContainingType.TypeKind == TypeKind.Interface;
    }

    /// <summary>What is exported of a member and what could not be. <see cref="Next"/> is the place of the next entry.</summary>
    private sealed record ClauseOutput(ImmutableArray<ExportedEntry>.Builder Entries, ImmutableArray<ExportProblem>.Builder Problems)
    {
        public int Next { get; set; }
    }

    private static void AddClauses(ClauseSource source, IReadOnlyCollection<InvocationExpressionSyntax> calls, HashSet<InvocationExpressionSyntax> leading, ClauseOutput output)
    {
        foreach (var inv in calls)
        {
            if (!IsSpecCall(source.Model, inv, out var target))
            {
                continue;
            }

            if (target.Name is "Requires" or "RequiresWhen")
            {
                if (leading.Contains(inv))
                {
                    AddRequires(source, inv, target, output);
                }
            }
            else if (target.Name is "Ensures" or "EnsuresWhen")
            {
                AddEnsures(source, inv, target, output);
            }
        }
    }

    private static void AddRequires(ClauseSource source, InvocationExpressionSyntax inv, IMethodSymbol target, ClauseOutput output)
    {
        var because = ConstantBecause(source.Model, inv, target);
        if (ExportedRequires(source, inv, target, because, output.Next, out var why) is { } entry)
        {
            output.Entries.Add(entry);
        }
        else
        {
            output.Entries.Add(NotExportedMarker(source.MemberId, NotExportedText("precondition", ContractText(inv), because, why!), output.Next));
            output.Problems.Add(new ExportProblem(inv.GetLocation(), true, MemberDisplay(source.Method), ContractText(inv), why!, HelperFix));
        }

        output.Next++;
    }

    private static ExportedEntry? ExportedRequires(ClauseSource source, InvocationExpressionSyntax inv, IMethodSymbol target, string? because, int order, out string? why)
    {
        if (!TryGetClause(inv, target, out var guard, out var condition))
        {
            why = "its condition could not be found";
            return null;
        }

        string? canonGuard = null;
        if (guard is not null && !ContractExpressionCanonicalizer.TryCanonicalize(source.Model, guard, source.AllowInternal, out canonGuard, out why) ||
            !ContractExpressionCanonicalizer.TryCanonicalize(source.Model, condition!, source.AllowInternal, out var canon, out why))
        {
            return null;
        }

        if (source.IsConstructor && (ReadsInstance(canonGuard ?? string.Empty) || ReadsInstance(canon)))
        {
            why = ConstructedObjectReason;
            return null;
        }

        return guard is null
            ? new ExportedEntry(source.MemberId, "Requires", canon, because, order, Tree(source.Model, condition!))
            : new ExportedEntry(source.MemberId, "Requires", Implied(canonGuard!, canon), because, order, TreeImplies(source.Model, guard, condition!));
    }

    private static void AddEnsures(ClauseSource source, InvocationExpressionSyntax inv, IMethodSymbol target, ClauseOutput output)
    {
        if (source.ExportsPostconditions && !TryGetClause(inv, target, out _, out _))
        {
            return; // The code does not compile.
        }

        string? why = "the postconditions of a method with no result are not exported";
        if (source.ExportsPostconditions && ExportedEnsures(source, inv, target, output.Next, out why) is { } entry)
        {
            output.Entries.Add(entry);
            output.Next++;
            return;
        }

        if (source.IsOfInterface)
        {
            output.Entries.Add(PostconditionMarker(source.MemberId, NotExportedText("postcondition", ContractText(inv), ConstantBecause(source.Model, inv, target), why!), output.Next++));
        }

        if (source.ExportsPostconditions || source.IsOfInterface)
        {
            output.Problems.Add(new ExportProblem(inv.GetLocation(), false, MemberDisplay(source.Method), ContractText(inv), why!, HelperFix));
        }
    }

    private static ExportedEntry? ExportedEnsures(ClauseSource source, InvocationExpressionSyntax inv, IMethodSymbol target, int order, out string? why)
    {
        TryGetClause(inv, target, out var guard, out var predicate);
        var (condition, result) = PostconditionOf(source.Model, predicate!);
        if (condition is null)
        {
            why = "its lambda is not a single expression of one parameter";
            return null;
        }

        string? canonGuard = null;
        if (!ContractExpressionCanonicalizer.TryCanonicalize(source.Model, condition, source.AllowInternal, out var canon, out why, result) ||
            guard is not null && !ContractExpressionCanonicalizer.TryCanonicalize(source.Model, guard, source.AllowInternal, out canonGuard, out why))
        {
            return null;
        }

        var because = ConstantBecause(source.Model, inv, target);
        return guard is null
            ? new ExportedEntry(source.MemberId, "Ensures", canon, because, order, Tree(source.Model, condition, result))
            : new ExportedEntry(source.MemberId, "Ensures", Implied(canonGuard!, canon), because, order, TreeImplies(source.Model, guard, condition, result));
    }

    /// <summary>What a postcondition states, and the lambda parameter that is the result. No expression when it is a lambda of another kind.</summary>
    private static (ExpressionSyntax? Condition, IParameterSymbol? Result) PostconditionOf(SemanticModel model, ExpressionSyntax predicate) => predicate switch
    {
        SimpleLambdaExpressionSyntax { ExpressionBody: { } body } lambda => (body, model.GetDeclaredSymbol(lambda.Parameter)),
        ParenthesizedLambdaExpressionSyntax { ExpressionBody: { } body, ParameterList.Parameters: { Count: 1 } parameters } => (body, model.GetDeclaredSymbol(parameters[0])),
        AnonymousFunctionExpressionSyntax => (null, null),
        _ => (predicate, null),
    };

    /// <summary>The condition of a clause and, for the <c>When</c> forms, the guard before it. False when the call lacks one of them.</summary>
    private static bool TryGetClause(InvocationExpressionSyntax inv, IMethodSymbol target, out ExpressionSyntax? guard, out ExpressionSyntax? condition)
    {
        var isWhen = target.Name is "RequiresWhen" or "EnsuresWhen";
        guard = isWhen ? SpecCallArguments.Get(inv, target.Name, 0) : null;
        condition = SpecCallArguments.Get(inv, target.Name, isWhen ? 1 : 0);
        return condition is not null && (!isWhen || guard is not null);
    }

    private static string Implied(string guard, string condition) => $"global::Verifiable.Contracts.Spec.Implies({guard}, {condition})";

    /// <summary>
    /// A precondition on an accessor binds every caller that reads or writes the property. Callers in other
    /// assemblies do not check accessor preconditions, so each one is a fail-closed marker on its accessor (#104).
    /// </summary>
    private static void MarkAccessorPreconditions(
        SemanticModel model,
        AccessorListSyntax accessors,
        bool allowInternal,
        ImmutableArray<ExportedEntry>.Builder builder,
        ImmutableArray<ExportProblem>.Builder problems)
    {
        foreach (var accessorDecl in accessors.Accessors)
        {
            if (model.GetDeclaredSymbol(accessorDecl) is not IMethodSymbol accessor ||
                !IsAccessibilityExportable(accessor.DeclaredAccessibility, allowInternal) ||
                accessor.GetDocumentationCommentId() is not { Length: > 0 } accessorId)
            {
                continue;
            }

            foreach (var inv in LeadingContractBlock.GetLeadingSpecCalls(accessorDecl, c => IsSpecCall(model, c, out _)))
            {
                if (IsSpecCall(model, inv, out var target) && target.Name is "Requires" or "RequiresWhen")
                {
                    const string reason = "the preconditions of property accessors are not exported";
                    var because = ConstantBecause(model, inv, target);
                    builder.Add(NotExportedMarker(accessorId, NotExportedText("precondition", ContractText(inv), because, reason), builder.Count));
                    problems.Add(new ExportProblem(inv.GetLocation(), ProblemKind.Precondition, MemberDisplay(accessor), ContractText(inv), reason, AccessorFix));
                }
            }
        }
    }

    /// <summary>
    /// The rules of a getter of an interface marked <c>[Verifiable]</c> (decision 0019): a type of another assembly that implements it is held
    /// to them, and a caller there relies on them. A precondition keeps the marker every accessor's has.
    /// </summary>
    private static void AddInterfaceGetterClauses(SemanticModel model, AccessorDeclarationSyntax? getter, IMethodSymbol method, bool allowInternal, ClauseOutput output)
    {
        if (getter is not null && method.GetDocumentationCommentId() is { Length: > 0 } id)
        {
            AddClauses(new ClauseSource(model, method, id, allowInternal, IsLemma: false), SpecCalls(getter), [], output);
        }
    }

    /// <summary>Every call in the member, nested ones too: a postcondition is one wherever it is written.</summary>
    private static List<InvocationExpressionSyntax> SpecCalls(CSharpSyntaxNode member) => [.. member.DescendantNodes().OfType<InvocationExpressionSyntax>()];
}
