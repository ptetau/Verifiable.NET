using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Generators;

/// <summary>
/// Exports canonical contract metadata (<c>[assembly: VerifiableContractMetadata(...)]</c>) for externally
/// accessible <c>[Verifiable]</c>, <c>[Ghost]</c>, <c>[Invariant]</c>, and <c>[TypeAlias&lt;T&gt;]</c> members
/// so referencing compilations can verify helper predicates, specifications, and invariants across assembly boundaries.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ContractMetadataGenerator : IIncrementalGenerator
{
    internal sealed record ExportedEntry(
        string MemberId,
        string Kind,
        string Expression,
        string? Description,
        int Order,
        string Tree,
        string? NotExported = null);

    /// <summary>
    /// A contract of an exported member that could not be written into the metadata (#101). A precondition makes
    /// calls from other assemblies fail closed (see <see cref="NotExportedMarker"/>); a postcondition is only dropped.
    /// </summary>
    internal sealed record ExportProblem(
        Location Location,
        bool IsPrecondition,
        string Member,
        string Contract,
        string Reason,
        string Fix);

    internal sealed record ExtractResult(ImmutableArray<ExportedEntry> Entries, ImmutableArray<ExportProblem> Problems)
    {
        public static readonly ExtractResult Empty = new(ImmutableArray<ExportedEntry>.Empty, ImmutableArray<ExportProblem>.Empty);
    }

    /// <summary>The expression a not-exported precondition is written as: no caller can prove it.</summary>
    internal const string NotExportedExpression = "false";

    private const string HelperFix =
        "Make every helper the contract uses public (or internal, with [InternalsVisibleTo] for the calling assembly), " +
        "or write the condition inline with public members.";

    private const string ShapeFix =
        "Call it only from this assembly, or call it through a public, non-generic [Verifiable] method with ordinary " +
        "parameters whose preconditions say the same thing.";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var hasMetadataAttr = context.CompilationProvider.Select(static (comp, _) =>
            comp.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is not null);

        var memberEntries = context.SyntaxProvider.CreateSyntaxProvider(
            predicate: static (node, _) => node is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax,
            transform: static (ctx, _) => ExtractEntries(ctx))
            .Where(static r => !r.Entries.IsDefaultOrEmpty || !r.Problems.IsDefaultOrEmpty)
            .Collect();

        var combined = hasMetadataAttr.Combine(memberEntries);

        context.RegisterSourceOutput(combined, static (spc, pair) =>
        {
            var (canEmit, groups) = pair;
            if (!canEmit || groups.IsDefaultOrEmpty)
            {
                return;
            }

            foreach (var problem in groups.SelectMany(static g => g.Problems))
            {
                spc.ReportDiagnostic(ProblemDiagnostic(problem));
            }

            var source = Format(groups.SelectMany(static g => g.Entries));
            if (source is null)
            {
                return;
            }

            spc.AddSource("Verifiable.ContractMetadata.g.cs", source);
        });
    }

    /// <summary>
    /// The <c>[assembly: VerifiableContractMetadata(...)]</c> lines for <paramref name="entries"/>, deduplicated and in
    /// a stable order; null when there are none.
    /// </summary>
    internal static string? Format(IEnumerable<ExportedEntry> entries)
    {
        var all = new List<ExportedEntry>();
        var seen = new HashSet<(string MemberId, string Kind, string Expression, string? NotExported)>();
        foreach (var entry in entries)
        {
            if (seen.Add((entry.MemberId, entry.Kind, entry.Expression, entry.NotExported)))
            {
                all.Add(entry);
            }
        }

        if (all.Count == 0)
        {
            return null;
        }

        all.Sort(static (a, b) =>
        {
            var c = StringComparer.Ordinal.Compare(a.MemberId, b.MemberId);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(a.Kind, b.Kind);
            if (c != 0) return c;
            c = a.Order.CompareTo(b.Order);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(a.Expression, b.Expression);
            return c != 0 ? c : StringComparer.Ordinal.Compare(a.NotExported, b.NotExported);
        });

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        foreach (var entry in all)
        {
            sb.Append("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(")
                .Append(TypeRefHelper.EscapeStringLiteral(entry.MemberId))
                .Append(", ")
                .Append(TypeRefHelper.EscapeStringLiteral(entry.Kind))
                .Append(", ")
                .Append(TypeRefHelper.EscapeStringLiteral(entry.Expression));
            if (entry.Description is not null)
            {
                sb.Append(", ").Append(TypeRefHelper.EscapeStringLiteral(entry.Description));
            }
            sb.Append(", ExprTree = ").Append(TypeRefHelper.EscapeStringLiteral(entry.Tree));
            if (entry.NotExported is not null)
            {
                sb.Append(", NotExported = ").Append(TypeRefHelper.EscapeStringLiteral(entry.NotExported));
            }
            sb.AppendLine(")]");
        }

        return sb.ToString();
    }

    /// <summary>
    /// The contract metadata of the members in <paramref name="generatedSource"/>, a file another Verifiable generator
    /// adds to <paramref name="compilation"/>. Generators do not see each other's output, so this generator never
    /// reads that file; the generator that writes it calls this to export its members' contracts in the same format,
    /// so callers in other assemblies prove against them (#99). Null when there is nothing to export.
    /// </summary>
    internal static string? ForGeneratedSource(Compilation compilation, string generatedSource, System.Threading.CancellationToken cancellationToken = default)
    {
        if (compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is null)
        {
            return null;
        }

        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(generatedSource, options, cancellationToken: cancellationToken);
        var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
        var entries = tree.GetRoot(cancellationToken)
            .DescendantNodes()
            .Where(static n => n is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax)
            .SelectMany(n => ExtractEntries(model, n).Entries);
        // A contract of generated code that cannot be exported still gets its fail-closed marker; the generator
        // that wrote the code owns any report about it, so the problems are not reported here.
        return Format(entries);
    }

    // The same expression tree `verifiable-query export` writes (one shared builder), as compact JSON.
    private static string Tree(SemanticModel model, ExpressionSyntax expr, IParameterSymbol? resultParam = null) =>
        ContractJson.Write(ContractTreeBuilder.Build(model, expr, resultParam?.Name), indented: false);

    private static string TreeImplies(SemanticModel model, ExpressionSyntax guard, ExpressionSyntax body, IParameterSymbol? resultParam = null) =>
        ContractJson.Write(
            ContractTreeBuilder.Implies(ContractTreeBuilder.Build(model, guard), ContractTreeBuilder.Build(model, body, resultParam?.Name)),
            indented: false);

    private static ExtractResult ExtractEntries(GeneratorSyntaxContext context) =>
        ExtractEntries(context.SemanticModel, context.Node);

    private static ExtractResult ExtractEntries(SemanticModel model, SyntaxNode node)
    {
        var assembly = model.Compilation.Assembly;
        var allowInternal = HasInternalsVisibleTo(assembly);

        if (node is BaseMethodDeclarationSyntax md)
        {
            if (model.GetDeclaredSymbol(md) is not IMethodSymbol method)
            {
                return ExtractResult.Empty;
            }

            return ExtractMethodEntries(model, md, method, allowInternal);
        }

        if (node is PropertyDeclarationSyntax pd)
        {
            if (model.GetDeclaredSymbol(pd) is not IPropertySymbol prop)
            {
                return ExtractResult.Empty;
            }

            return new ExtractResult(ExtractPropertyEntries(model, pd, prop, allowInternal), ImmutableArray<ExportProblem>.Empty);
        }

        return ExtractResult.Empty;
    }

    /// <summary>
    /// Why no contract of <paramref name="method"/> can be exported at all, or null when its contracts can be.
    /// </summary>
    private static string? UnsupportedShape(IMethodSymbol method) =>
        method.MethodKind switch
        {
            MethodKind.Constructor => "the contracts of constructors are not exported",
            MethodKind.UserDefinedOperator or MethodKind.Conversion => "the contracts of operators are not exported",
            MethodKind.Ordinary when method.IsGenericMethod || method.ContainingType is { IsGenericType: true } =>
                "the contracts of generic methods, and of methods of generic types, are not exported",
            MethodKind.Ordinary when method.ReturnsByRef || method.ReturnsByRefReadonly || method.Parameters.Any(p => p.RefKind != RefKind.None) =>
                "the contracts of methods with ref, in or out parameters or a ref return are not exported",
            MethodKind.Ordinary => null,
            _ => "the contracts of this kind of member are not exported"
        };

    private static bool IsSpecCall(SemanticModel model, InvocationExpressionSyntax inv, out IMethodSymbol target)
    {
        if (model.GetSymbolInfo(inv).Symbol is IMethodSymbol m &&
            m.ContainingType?.ToDisplayString() == "Verifiable.Contracts.Spec")
        {
            target = m;
            return true;
        }

        target = null!;
        return false;
    }

    /// <summary>
    /// The entry written in place of a precondition that cannot be exported (#101). It is a <c>Requires</c> of
    /// <c>false</c>, so an analyzer that does not know <c>NotExported</c> refuses every call too (it cannot prove
    /// <c>false</c>), and one that does reports the reason instead.
    /// </summary>
    private static ExportedEntry NotExportedMarker(string memberId, string notExported, int order) =>
        new(
            memberId,
            "Requires",
            NotExportedExpression,
            $"This precondition could not be exported, so calls from other assemblies are refused: {notExported}.",
            order,
            ContractJson.Write(
                new ContractJsonObject().Add("op", "const").Add("type", "bool").Add("value", "false"),
                indented: false),
            notExported);

    private static string NotExportedText(string contract, string? because, string reason) =>
        because is null
            ? $"the precondition `{contract}` cannot be exported: {reason}"
            : $"the precondition `{contract}` (\"{because}\") cannot be exported: {reason}";

    private static string ContractText(InvocationExpressionSyntax inv) =>
        ContractTreeBuilder.OneLine(inv.ToString());

    private static string MemberDisplay(IMethodSymbol method) =>
        method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);

    private static string? ConstantBecause(SemanticModel model, InvocationExpressionSyntax inv, IMethodSymbol target)
    {
        if (SpecCallArguments.Get(inv, target.Name, SpecCallArguments.BecauseOrdinal(target.Name)) is { } becauseExpr)
        {
            var constBecause = model.GetConstantValue(becauseExpr);
            if (constBecause.HasValue && constBecause.Value is string bStr)
            {
                return bStr;
            }
        }

        return null;
    }

    private static ExtractResult ExtractMethodEntries(
        SemanticModel model,
        BaseMethodDeclarationSyntax decl,
        IMethodSymbol method,
        bool allowInternal)
    {
        if (method.ContainingType is null ||
            !IsExternallyExportable(method, allowInternal) ||
            HasAttribute(method, TypeRefHelper.GeneratedRegexAttributeMetadataName))
        {
            return ExtractResult.Empty;
        }

        var memberId = method.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(memberId))
        {
            return ExtractResult.Empty;
        }

        var isPureAxiom = HasAttribute(method, TypeRefHelper.PureAxiomAttributeMetadataName);
        var isVerifiable = IsInVerifiableScope(method);
        var isGhost = HasAttribute(method, TypeRefHelper.GhostAttributeMetadataName);

        var leading = new HashSet<InvocationExpressionSyntax>(LeadingContractBlock.GetLeadingSpecCalls(
            decl,
            c => IsSpecCall(model, c, out _)));

        // A member none of whose contracts can be exported. Callers in other assemblies must still be held to its
        // preconditions, so each one gets a fail-closed marker (#101).
        var unsupported = UnsupportedShape(method);
        if (unsupported is not null || decl is not MethodDeclarationSyntax md)
        {
            if (!isVerifiable && !isGhost && !isPureAxiom)
            {
                return ExtractResult.Empty;
            }

            var markers = ImmutableArray.CreateBuilder<ExportedEntry>();
            var problems = ImmutableArray.CreateBuilder<ExportProblem>();
            foreach (var inv in leading)
            {
                if (IsSpecCall(model, inv, out var target) && target.Name is "Requires" or "RequiresWhen")
                {
                    var reason = unsupported ?? "the contracts of this kind of member are not exported";
                    var because = ConstantBecause(model, inv, target);
                    markers.Add(NotExportedMarker(memberId!, NotExportedText(ContractText(inv), because, reason), markers.Count));
                    problems.Add(new ExportProblem(inv.GetLocation(), true, MemberDisplay(method), ContractText(inv), reason, ShapeFix));
                }
            }

            return new ExtractResult(markers.ToImmutable(), problems.ToImmutable());
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();
        var problemsBuilder = ImmutableArray.CreateBuilder<ExportProblem>();
        var order = 0;

        if (!isPureAxiom)
        {
            // 1. [TypeAlias<T>] / [Refined<T>] IsValid(T value)
            if (method.IsStatic &&
                method.Name == "IsValid" &&
                method.ReturnType.SpecialType == SpecialType.System_Boolean &&
                method.Parameters.Length == 1 &&
                TypeRefHelper.TryGetConstrainedUnderlyingType(method.ContainingType, out var underlying, out var aliasDesc) &&
                underlying is not null &&
                SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, underlying))
            {
                if (TryGetSingleReturnExpression(md, model, allowLeadingSpecs: false, out var isValidExpr) &&
                    isValidExpr is not null &&
                    ContractExpressionCanonicalizer.TryCanonicalize(model, isValidExpr, allowInternal, out var canon))
                {
                    builder.Add(new ExportedEntry(memberId!, "IsValid", canon, aliasDesc, order++, Tree(model, isValidExpr)));
                }
                return new ExtractResult(builder.ToImmutable(), ImmutableArray<ExportProblem>.Empty);
            }

            // 2. [Invariant] parameterless bool instance method
            if (!method.IsStatic &&
                method.Parameters.Length == 0 &&
                method.ReturnType.SpecialType == SpecialType.System_Boolean &&
                TryGetInvariantDescription(method, out var invDesc))
            {
                if (TryGetSingleReturnExpression(md, model, allowLeadingSpecs: false, out var invExpr) &&
                    invExpr is not null &&
                    ContractExpressionCanonicalizer.TryCanonicalize(model, invExpr, allowInternal, out var canon))
                {
                    builder.Add(new ExportedEntry(memberId!, "Invariant", canon, invDesc, order++, Tree(model, invExpr)));
                }
                return new ExtractResult(builder.ToImmutable(), ImmutableArray<ExportProblem>.Empty);
            }
        }

        if (!isVerifiable && !isGhost && !isPureAxiom)
        {
            return ExtractResult.Empty;
        }

        void RequiresNotExported(InvocationExpressionSyntax inv, string? because, string reason)
        {
            builder.Add(NotExportedMarker(memberId!, NotExportedText(ContractText(inv), because, reason), order++));
            problemsBuilder.Add(new ExportProblem(inv.GetLocation(), true, MemberDisplay(method), ContractText(inv), reason, HelperFix));
        }

        void EnsuresNotExported(InvocationExpressionSyntax inv, string reason) =>
            problemsBuilder.Add(new ExportProblem(inv.GetLocation(), false, MemberDisplay(method), ContractText(inv), reason, HelperFix));

        // 3. Spec.Requires / Spec.Ensures contracts. Only a Requires in the leading contract block is a
        // precondition (the analyzer reports any other as VER101), so only those are exported. A precondition that
        // cannot be exported is written as a fail-closed marker and reported; a postcondition is reported and left
        // out, which only weakens what callers may assume (#101).
        // `void M(int x) => Spec.Requires(...);` is a contract block of one call.
        var calls = md.Body is { } body
            ? body.Statements.OfType<ExpressionStatementSyntax>().Select(static e => e.Expression).OfType<InvocationExpressionSyntax>().ToList()
            : md.ExpressionBody?.Expression is InvocationExpressionSyntax bodyCall
                ? new List<InvocationExpressionSyntax> { bodyCall }
                : new List<InvocationExpressionSyntax>();
        {
            foreach (var inv in calls)
            {
                if (!IsSpecCall(model, inv, out var target))
                {
                    continue;
                }

                var isWhen = target.Name is "RequiresWhen" or "EnsuresWhen";
                var arg0 = SpecCallArguments.Get(inv, target.Name, 0);
                var arg1 = isWhen ? SpecCallArguments.Get(inv, target.Name, 1) : null;
                var because = ConstantBecause(model, inv, target);
                var isRequires = target.Name is "Requires" or "RequiresWhen";

                if (isRequires && !leading.Contains(inv))
                {
                    continue;
                }

                if (arg0 is null || (isWhen && arg1 is null))
                {
                    if (isRequires)
                    {
                        RequiresNotExported(inv, because, "its condition could not be found");
                    }
                    continue;
                }

                if (target.Name == "Requires")
                {
                    if (ContractExpressionCanonicalizer.TryCanonicalize(model, arg0, allowInternal, out var canonReq, out var why))
                    {
                        builder.Add(new ExportedEntry(memberId!, "Requires", canonReq, because, order++, Tree(model, arg0)));
                    }
                    else
                    {
                        RequiresNotExported(inv, because, why!);
                    }
                }
                else if (target.Name == "RequiresWhen")
                {
                    if (!ContractExpressionCanonicalizer.TryCanonicalize(model, arg0, allowInternal, out var canonGuard, out var why))
                    {
                        RequiresNotExported(inv, because, why!);
                    }
                    else if (!ContractExpressionCanonicalizer.TryCanonicalize(model, arg1!, allowInternal, out var canonReq, out why))
                    {
                        RequiresNotExported(inv, because, why!);
                    }
                    else
                    {
                        builder.Add(new ExportedEntry(
                            memberId!,
                            "Requires",
                            $"global::Verifiable.Contracts.Spec.Implies({canonGuard}, {canonReq})",
                            because,
                            order++,
                            TreeImplies(model, arg0, arg1!)));
                    }
                }
                else if (target.Name is "Ensures" or "EnsuresWhen" && !method.ReturnsVoid)
                {
                    var predArg = isWhen ? arg1! : arg0;
                    ExpressionSyntax? ensExpr = null;
                    IParameterSymbol? lambdaParam = null;

                    if (predArg is SimpleLambdaExpressionSyntax simpleLambda &&
                        simpleLambda.ExpressionBody is not null)
                    {
                        ensExpr = simpleLambda.ExpressionBody;
                        lambdaParam = model.GetDeclaredSymbol(simpleLambda.Parameter);
                    }
                    else if (predArg is ParenthesizedLambdaExpressionSyntax parenLambda &&
                             parenLambda.ParameterList.Parameters.Count == 1 &&
                             parenLambda.ExpressionBody is not null)
                    {
                        ensExpr = parenLambda.ExpressionBody;
                        lambdaParam = model.GetDeclaredSymbol(parenLambda.ParameterList.Parameters[0]);
                    }
                    else if (predArg is not AnonymousFunctionExpressionSyntax)
                    {
                        ensExpr = predArg;
                    }

                    if (ensExpr is null)
                    {
                        EnsuresNotExported(inv, "its lambda is not a single expression of one parameter");
                    }
                    else if (!ContractExpressionCanonicalizer.TryCanonicalize(model, ensExpr, allowInternal, out var canonEns, out var why, lambdaParam))
                    {
                        EnsuresNotExported(inv, why!);
                    }
                    else if (isWhen)
                    {
                        if (ContractExpressionCanonicalizer.TryCanonicalize(model, arg0, allowInternal, out var canonGuard, out why))
                        {
                            builder.Add(new ExportedEntry(
                                memberId!,
                                "Ensures",
                                $"global::Verifiable.Contracts.Spec.Implies({canonGuard}, {canonEns})",
                                because,
                                order++,
                                TreeImplies(model, arg0, ensExpr, lambdaParam)));
                        }
                        else
                        {
                            EnsuresNotExported(inv, why!);
                        }
                    }
                    else
                    {
                        builder.Add(new ExportedEntry(memberId!, "Ensures", canonEns, because, order++, Tree(model, ensExpr, lambdaParam)));
                    }
                }
            }
        }

        // 4. Definitional / single-return body for pure helpers & [Ghost] methods. An axiom's body is not its meaning.
        if (!isPureAxiom &&
            !method.ReturnsVoid &&
            ((!method.IsVirtual && !method.IsOverride) || method.IsSealed || method.ContainingType.IsSealed) &&
            TryGetSingleReturnExpression(md, model, allowLeadingSpecs: true, out var bodyExpr) &&
            bodyExpr is not null &&
            ContractExpressionCanonicalizer.TryCanonicalize(model, bodyExpr, allowInternal, out var canonBody))
        {
            builder.Add(new ExportedEntry(memberId!, "Body", canonBody, null, order++, Tree(model, bodyExpr)));
        }

        return new ExtractResult(builder.ToImmutable(), problemsBuilder.ToImmutable());
    }

    private static Diagnostic ProblemDiagnostic(ExportProblem problem)
    {
        var descriptor = problem.IsPrecondition
            ? GeneratorDescriptors.PreconditionNotExported
            : GeneratorDescriptors.PostconditionNotExported;
        var message = problem.IsPrecondition
            ? ElmGeneratorFormatter.Format(
                "PRECONDITION NOT EXPORTED",
                problem.Location,
                $"The precondition `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                "A caller in another assembly must be held to every precondition, so verified callers there are refused (VER006) rather than proved against a weaker contract. Callers in this assembly are not affected.",
                problem.Fix)
            : ElmGeneratorFormatter.Format(
                "POSTCONDITION NOT EXPORTED",
                problem.Location,
                $"The postcondition `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                "Callers in other assemblies can still call it, but cannot rely on this postcondition.",
                problem.Fix);
        return Diagnostic.Create(descriptor, problem.Location, message);
    }

    private static ImmutableArray<ExportedEntry> ExtractPropertyEntries(
        SemanticModel model,
        PropertyDeclarationSyntax pd,
        IPropertySymbol prop,
        bool allowInternal)
    {
        if (prop.IsStatic ||
            prop.IsIndexer ||
            prop.ContainingType is null ||
            prop.ContainingType.IsGenericType ||
            !IsExternallyExportable(prop, allowInternal))
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        var memberId = prop.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(memberId))
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        ExpressionSyntax? bodyExpr = null;
        if (pd.ExpressionBody is not null)
        {
            bodyExpr = pd.ExpressionBody.Expression;
        }
        else if (pd.AccessorList is not null)
        {
            var getter = pd.AccessorList.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword));
            if (getter?.ExpressionBody is not null)
            {
                bodyExpr = getter.ExpressionBody.Expression;
            }
            else if (getter?.Body is { Statements.Count: 1 } gBody &&
                     gBody.Statements[0] is ReturnStatementSyntax gRet)
            {
                bodyExpr = gRet.Expression;
            }
        }

        if (bodyExpr is null)
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        // [Invariant] bool property
        if (prop.Type.SpecialType == SpecialType.System_Boolean &&
            TryGetInvariantDescription(prop, out var invDesc))
        {
            if (ContractExpressionCanonicalizer.TryCanonicalize(model, bodyExpr, allowInternal, out var canon))
            {
                return ImmutableArray.Create(new ExportedEntry(memberId!, "Invariant", canon, invDesc, 0, Tree(model, bodyExpr)));
            }
            return ImmutableArray<ExportedEntry>.Empty;
        }

        // Computed property on [Verifiable] type or marked [Ghost]
        if (IsInVerifiableScope(prop) || HasAttribute(prop, TypeRefHelper.GhostAttributeMetadataName))
        {
            if (ContractExpressionCanonicalizer.TryCanonicalize(model, bodyExpr, allowInternal, out var canon))
            {
                return ImmutableArray.Create(new ExportedEntry(memberId!, "Body", canon, null, 0, Tree(model, bodyExpr)));
            }
        }

        return ImmutableArray<ExportedEntry>.Empty;
    }

    private static bool TryGetSingleReturnExpression(
        MethodDeclarationSyntax md,
        SemanticModel model,
        bool allowLeadingSpecs,
        out ExpressionSyntax? expr)
    {
        if (md.ExpressionBody is not null)
        {
            expr = md.ExpressionBody.Expression;
            return true;
        }

        if (md.Body is { Statements.Count: > 0 } body &&
            body.Statements.Last() is ReturnStatementSyntax ret &&
            ret.Expression is not null)
        {
            if (body.Statements.Count == 1)
            {
                expr = ret.Expression;
                return true;
            }

            if (allowLeadingSpecs)
            {
                for (var i = 0; i < body.Statements.Count - 1; i++)
                {
                    if (body.Statements[i] is not ExpressionStatementSyntax exprStmt ||
                        exprStmt.Expression is not InvocationExpressionSyntax inv ||
                        model.GetSymbolInfo(inv).Symbol is not IMethodSymbol target ||
                        target.ContainingType?.ToDisplayString() != "Verifiable.Contracts.Spec" ||
                        target.Name is not ("Requires" or "RequiresWhen" or "Ensures" or "EnsuresWhen"))
                    {
                        expr = null;
                        return false;
                    }
                }

                expr = ret.Expression;
                return true;
            }
        }

        expr = null;
        return false;
    }

    private static bool HasInternalsVisibleTo(IAssemblySymbol assembly) =>
        assembly.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InternalsVisibleToAttribute");

    private static bool IsExternallyExportable(ISymbol symbol, bool allowInternal)
    {
        if (!IsAccessibilityExportable(symbol.DeclaredAccessibility, allowInternal))
        {
            return false;
        }

        if (symbol is IPropertySymbol prop && prop.GetMethod is not null &&
            !IsAccessibilityExportable(prop.GetMethod.DeclaredAccessibility, allowInternal))
        {
            return false;
        }

        for (var cur = symbol.ContainingType; cur is not null; cur = cur.ContainingType)
        {
            if (!IsAccessibilityExportable(cur.DeclaredAccessibility, allowInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAccessibilityExportable(Accessibility accessibility, bool allowInternal) =>
        accessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal ||
        (allowInternal && accessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal);

    private static bool HasAttribute(ISymbol symbol, string metadataFullName) =>
        symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == metadataFullName);

    private static bool TryGetInvariantDescription(ISymbol symbol, out string? description)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == TypeRefHelper.InvariantAttributeMetadataName)
            {
                description = attr.ConstructorArguments.Length >= 1
                    ? attr.ConstructorArguments[0].Value as string
                    : null;
                return true;
            }
        }

        description = null;
        return false;
    }

    private static bool IsInVerifiableScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null; cur = cur.ContainingSymbol)
        {
            if (cur is INamespaceSymbol or IModuleSymbol)
            {
                break;
            }

            if (HasAttribute(cur, TypeRefHelper.UnverifiableAttributeMetadataName))
            {
                return false;
            }

            if (HasAttribute(cur, TypeRefHelper.VerifiableAttributeMetadataName))
            {
                return true;
            }
        }

        return symbol.ContainingAssembly is { } asm &&
            HasAttribute(asm, TypeRefHelper.VerifiableAttributeMetadataName);
    }
}
