using Verifiable.Analyzers;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Exports canonical contract metadata (<c>[assembly: VerifiableContractMetadata(...)]</c>) for externally
/// accessible <c>[Verifiable]</c>, <c>[Ghost]</c>, <c>[Invariant]</c>, and <c>[TypeAlias&lt;T&gt;]</c> members
/// so referencing compilations can verify helper predicates, specifications, and invariants across assembly boundaries.
/// </summary>
#if VERIFIABLE_ANALYZERS
// The analyzers compile this file too, to recompute the entries on the whole compilation (#348): there it is no generator.
internal sealed partial class ContractMetadataGenerator
#else
[Generator(LanguageNames.CSharp)]
public sealed partial class ContractMetadataGenerator : IIncrementalGenerator
#endif
{
    internal sealed record ExportedEntry(
        string MemberId,
        string Kind,
        string Expression,
        string? Description,
        int Order,
        string Tree,
        string? NotExported = null,
        string? Field = null,
        string? Arithmetic = null);

    /// <summary>What a contract that could not be exported is, which decides how it is reported (#101, #104).</summary>
    internal enum ProblemKind
    {
        /// <summary>A <c>Spec.Requires</c>: calls from other assemblies are refused (VER211).</summary>
        Precondition,

        /// <summary>A <c>Spec.Ensures</c>: only dropped (VER212).</summary>
        Postcondition,

        /// <summary>A type's <c>IsValid</c> or <c>[Invariant]</c> that other assemblies can construct the type around: constructions there are refused (VER211).</summary>
        Rule,

        /// <summary>A type rule of a type other assemblies cannot construct: for them it is only a premise, so it is only dropped (VER212).</summary>
        PremiseRule,

        /// <summary>A computed property whose value cannot be exported: reading it from other assemblies is refused (VER211).</summary>
        PropertyValue,
    }

    /// <summary>
    /// A contract of an exported member that could not be written into the metadata (#101, #104). A precondition, a
    /// type rule or a property value makes uses from other assemblies fail closed (see <see cref="NotExportedMarker"/>);
    /// a postcondition, or a rule that is only a premise there, is only dropped.
    /// </summary>
    internal sealed record ExportProblem(
        Location Location,
        ProblemKind Kind,
        string Member,
        string Contract,
        string Reason,
        string Fix)
    {
        public ExportProblem(Location location, bool isPrecondition, string member, string contract, string reason, string fix)
            : this(location, isPrecondition ? ProblemKind.Precondition : ProblemKind.Postcondition, member, contract, reason, fix)
        {
        }

        public bool IsRefusal => Kind is ProblemKind.Precondition or ProblemKind.Rule or ProblemKind.PropertyValue;
    }

    internal sealed record ExtractResult(ImmutableArray<ExportedEntry> Entries, ImmutableArray<ExportProblem> Problems)
    {
        public static readonly ExtractResult Empty = new(ImmutableArray<ExportedEntry>.Empty, ImmutableArray<ExportProblem>.Empty);
    }

    /// <summary>The expression a not-exported precondition is written as: no caller can prove it.</summary>
    internal const string NotExportedExpression = "false";

    private const string HelperFix =
        "Make every helper the contract uses public (or internal, with [InternalsVisibleTo] for the calling assembly), " +
        "or write the condition inline with public members.";

    private const string RuleFix =
        "Make the rule and every helper it uses public (or internal, with [InternalsVisibleTo] for the calling assembly), " +
        "write it as one expression over public members, or give other assemblies a public [Verifiable] factory method " +
        "instead of public constructors.";

    private const string AccessorFix =
        "Put the precondition on a method instead (for example a `WithX(...)` method, or a `GetX()` method for a getter), " +
        "or use the property only from this assembly.";

    private const string PropertyFix =
        "Write the getter as one expression over public members (or internal ones, with [InternalsVisibleTo] for the " +
        "calling assembly), or read the property only from this assembly.";

    /// <summary>
    /// The expression written for a computed property whose value cannot be exported (#104). It names nothing, so it
    /// compiles nowhere: an analyzer that does not know <c>NotExported</c> skips it, but still sees that the property
    /// has a <c>Body</c> entry, so it does not mistake the property for a stored field, and refuses reads it cannot model.
    /// </summary>
    internal const string NotExportedValueExpression = "global::Verifiable.Contracts.NotExported";

    private const string ShapeFix =
        "Call it only from this assembly, or call it through a public [Verifiable] method with ordinary " +
        "parameters whose preconditions say the same thing.";

#if !VERIFIABLE_ANALYZERS
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var hasMetadataAttr = context.CompilationProvider.Select(static (comp, _) =>
            comp.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is not null);

        var memberEntries = context.SyntaxProvider.CreateSyntaxProvider(
            predicate: static (node, _) => IsEntrySource(node),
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

            spc.AddSource(HintName, GeneratorOutputMarker.Stamp(source));
        });
    }
#endif

    /// <summary>The hint name of the file this generator adds.</summary>
    internal const string HintName = "Verifiable.ContractMetadata.g.cs";

    /// <summary>Whether this generator extracts entries from <paramref name="node"/> (the syntax provider's predicate).</summary>
    internal static bool IsEntrySource(SyntaxNode node) =>
        node is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or TypeDeclarationSyntax;

    /// <summary>
    /// The entries this generator writes for <paramref name="compilation"/>, as the generator collects them:
    /// the analyzers recompute them on the whole compilation, other generators' output included, and report entries that
    /// differ from the ones this generator wrote without seeing it (#348). Null when the compilation has no metadata attribute.
    /// </summary>
    internal static IEnumerable<ExportedEntry>? EntriesFor(Compilation compilation, System.Threading.CancellationToken cancellationToken)
    {
        if (compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is null)
        {
            return null;
        }

        return compilation.SyntaxTrees.SelectMany(tree =>
        {
            var model = compilation.GetSemanticModel(tree);
            return tree.GetRoot(cancellationToken).DescendantNodes().Where(IsEntrySource).SelectMany(node => ExtractEntries(model, node).Entries);
        });
    }

    /// <summary>
    /// The <c>[assembly: VerifiableContractMetadata(...)]</c> lines for <paramref name="entries"/>, deduplicated and in
    /// a stable order; null when there are none.
    /// </summary>
    internal static string? Format(IEnumerable<ExportedEntry> entries)
    {
        var all = new List<ExportedEntry>();
        var seen = new HashSet<(string MemberId, string Kind, string Expression, string? NotExported, string? Field)>();
        foreach (var entry in entries)
        {
            if (seen.Add((entry.MemberId, entry.Kind, entry.Expression, entry.NotExported, entry.Field)))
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
            c = StringComparer.Ordinal.Compare(a.Field, b.Field);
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
            if (entry.Field is not null)
            {
                sb.Append(", Field = ").Append(TypeRefHelper.EscapeStringLiteral(entry.Field));
            }
            if (entry.Arithmetic is not null)
            {
                sb.Append(", Arithmetic = ").Append(TypeRefHelper.EscapeStringLiteral(entry.Arithmetic));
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
    /// <param name="compilation">The compilation the file is added to.</param>
    /// <param name="generatedSource">The file's text.</param>
    /// <param name="checkedOnly">Whether to keep only the <c>Checked</c> and <c>CompilerWritten</c> entries.</param>
    /// <param name="generatedType">The documentation ID of a type whose members in the file also get their
    /// <c>Generated</c> entries (<see cref="GeneratedEntries"/>).</param>
    /// <param name="hintName">The hint name the file is added under, which says whether the analyzers prove it
    /// (<see cref="GeneratedCodeExemptions"/>).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal static string? ForGeneratedSource(Compilation compilation, string generatedSource, string hintName, bool checkedOnly = false, string? generatedType = null, System.Threading.CancellationToken cancellationToken = default)
    {
        if (compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is null)
        {
            return null;
        }

        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(generatedSource, options, cancellationToken: cancellationToken);
        var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
        // Code the analyzers leave out (#332) is never recorded as checked: its members get no Checked entry, only, for
        // a constrained struct's template, the Generated entries its callers model it by.
        var unproved = GeneratedCodeExemptions.Find(hintName) is not null ? MembersWithCode(model, tree, cancellationToken) : null;
        var entries = tree.GetRoot(cancellationToken)
            .DescendantNodes()
            .Where(static n => n is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or TypeDeclarationSyntax)
            .SelectMany(n => ExtractEntries(model, n, checkedOnlyIn: tree).Entries)
            .Where(e => (!checkedOnly || e.Kind is CheckedKind or CompilerWrittenKind) && !IsUnprovedChecked(e, unproved))
            .Concat(generatedType is null ? [] : GeneratedEntries(model, tree, generatedType, cancellationToken));
        // Its own members are recorded as checked when the code they run is (CheckedEntries) and the analyzers prove
        // the file: the generator is not trusted, its output is checked like the project's own code.
        // A contract of generated code that cannot be exported still gets its fail-closed marker; the generator
        // that wrote the code owns any report about it, so the problems are not reported here.
        return Format(entries);
    }

    /// <summary>Whether <paramref name="entry"/> records as checked a member of exempt output (<paramref name="unproved"/>).</summary>
    private static bool IsUnprovedChecked(ExportedEntry entry, HashSet<string>? unproved) =>
        unproved is not null && entry.Kind == CheckedKind && unproved.Contains(entry.MemberId);

    /// <summary>
    /// The documentation IDs of the methods <paramref name="tree"/> declares that run code written there: its methods,
    /// operators, constructors (a record's positional one and a class's implicit one too) and accessors with a body, at any depth of nesting,
    /// and the types declared only there (whose static initialization their <c>T:</c> entry stands for). An
    /// auto-property's accessor runs no code (<see cref="CheckedCodeRules.IsTrivialCompilerWritten"/>), and what the
    /// compiler writes for a type is decided from its own callees, so neither is listed.
    /// </summary>
    private static HashSet<string> MembersWithCode(SemanticModel model, SyntaxTree tree, System.Threading.CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes())
        {
            foreach (var method in DeclaredMethods(model, tree, node, cancellationToken))
            {
                if (!CheckedCodeRules.IsTrivialCompilerWritten(method) &&
                    method.GetDocumentationCommentId() is { Length: > 0 } id)
                {
                    ids.Add(id);
                }
            }

            // A type declared only here: its static initialization (the T: entry) is written here too.
            if (node is TypeDeclarationSyntax &&
                model.GetDeclaredSymbol(node, cancellationToken) is INamedTypeSymbol whole &&
                whole.DeclaringSyntaxReferences.All(r => r.SyntaxTree == tree) &&
                whole.GetDocumentationCommentId() is { Length: > 0 } typeId)
            {
                ids.Add(typeId);
            }

            // A class's implicit constructor runs the instance initializers written in the file.
            if (node is TypeDeclarationSyntax &&
                model.GetDeclaredSymbol(node, cancellationToken) is INamedTypeSymbol { IsReferenceType: true } declared)
            {
                foreach (var constructor in declared.InstanceConstructors)
                {
                    if (constructor.IsImplicitlyDeclared && constructor.GetDocumentationCommentId() is { Length: > 0 } id)
                    {
                        ids.Add(id);
                    }
                }
            }
        }

        return ids;
    }

    /// <summary>The methods <paramref name="node"/> of <paramref name="tree"/> declares itself (see <see cref="MembersWithCode"/>).</summary>
    private static IEnumerable<IMethodSymbol> DeclaredMethods(SemanticModel model, SyntaxTree tree, SyntaxNode node, System.Threading.CancellationToken cancellationToken)
    {
        switch (node)
        {
            case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax:
                if (model.GetDeclaredSymbol(node, cancellationToken) is IMethodSymbol method)
                {
                    yield return method;
                }

                break;
            case BasePropertyDeclarationSyntax property when model.GetDeclaredSymbol(property, cancellationToken) is IPropertySymbol { GetMethod: var getter, SetMethod: var setter }:
                if (getter is not null)
                {
                    yield return getter;
                }

                if (setter is not null)
                {
                    yield return setter;
                }

                break;
            case TypeDeclarationSyntax { ParameterList: not null } type when model.GetDeclaredSymbol(type, cancellationToken) is INamedTypeSymbol declared:
                foreach (var constructor in declared.InstanceConstructors.Where(c => c.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == tree && r.Span == type.Span)))
                {
                    yield return constructor;
                }

                break;
        }
    }

    // The same expression tree `verifiable-query export` writes (one shared builder), as compact JSON.
    private static string Tree(SemanticModel model, ExpressionSyntax expr, IParameterSymbol? resultParam = null) =>
        ContractJson.Write(ContractTreeBuilder.Build(model, expr, resultParam?.Name), indented: false);

    private static string TreeImplies(SemanticModel model, ExpressionSyntax guard, ExpressionSyntax body, IParameterSymbol? resultParam = null) =>
        ContractJson.Write(
            ContractTreeBuilder.Implies(ContractTreeBuilder.Build(model, guard), ContractTreeBuilder.Build(model, body, resultParam?.Name)),
            indented: false);

#if !VERIFIABLE_ANALYZERS
    private static ExtractResult ExtractEntries(GeneratorSyntaxContext context) =>
        ExtractEntries(context.SemanticModel, context.Node);
#endif

    private static ExtractResult ExtractEntries(SemanticModel model, SyntaxNode node, SyntaxTree? checkedOnlyIn = null)
    {
        // A regex member's entry is a marker: it holds no arithmetic.
        if (RegexEntry(model, node) is { } regex)
        {
            return regex;
        }

        var result = ExtractEntriesInDefaultMode(model, node, checkedOnlyIn);
        return result.Entries.IsDefaultOrEmpty
            ? result
            : result with { Entries = result.Entries.Select(e => WithArithmeticMode(model.Compilation, e)).ToImmutableArray() };
    }

    /// <summary>The kinds of the entries that say which members the build checked (#250).</summary>
    private static bool IsCheckedCodeKind(string kind) => kind is CheckedKind or CompilerWrittenKind;

    /// <summary>The kinds of the marker entries: a model's shape, or what the build says of its code. None holds arithmetic.</summary>
    private static readonly HashSet<string> MarkerKinds =
        [with(StringComparer.Ordinal), "Equality", "Copy", "Deconstruct", ConstructionChecks.Kind, RuledShape.Kind];

    /// <summary>
    /// Records the arithmetic mode <paramref name="entry"/>'s expression was written in, when it is not the default
    /// (arithmetic must not overflow), so other assemblies read it the same way (#149): <c>"Unchecked"</c> in
    /// <c>[UncheckedArithmetic]</c> code, where it wraps, and <c>"Checked"</c> when the assembly is built with overflow
    /// checks on, where it throws.
    /// </summary>
    private static ExportedEntry WithArithmeticMode(Compilation compilation, ExportedEntry entry)
    {
        if (MarkerKinds.Contains(entry.Kind) || IsCheckedCodeKind(entry.Kind))
        {
            return entry;
        }

        if (compilation.Options.CheckOverflow)
        {
            return entry with { Arithmetic = "Checked" };
        }

        var member = DocumentationCommentId.GetFirstSymbolForDeclarationId(entry.MemberId, compilation);
        return member is not null && !RequiresNoOverflow(member) ? entry with { Arithmetic = "Unchecked" } : entry;
    }

    /// <summary>The nearest <c>[CheckedArithmetic]</c> or <c>[UncheckedArithmetic]</c> (member, enclosing types, assembly) decides; the default is checked.</summary>
    private static bool RequiresNoOverflow(ISymbol member)
    {
        for (var cur = member; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, TypeRefHelper.CheckedArithmeticAttributeMetadataName)) return true;
            if (HasAttribute(cur, TypeRefHelper.UncheckedArithmeticAttributeMetadataName)) return false;
        }

        return member.ContainingAssembly is not { } asm ||
            HasAttribute(asm, TypeRefHelper.CheckedArithmeticAttributeMetadataName) ||
            !HasAttribute(asm, TypeRefHelper.UncheckedArithmeticAttributeMetadataName);
    }

    /// <summary>
    /// The <c>Generated</c> entry of a <c>[GeneratedRegex]</c> member whose body is the Regex generator's (#330): a caller in
    /// another assembly sees no body, and models the member only on this record. Null for any other declaration.
    /// </summary>
    private static ExtractResult? RegexEntry(SemanticModel model, SyntaxNode node)
    {
        if (node is not (MethodDeclarationSyntax or PropertyDeclarationSyntax) ||
            model.GetDeclaredSymbol(node) is not { } member ||
            !HasAttribute(member, TypeRefHelper.GeneratedRegexAttributeMetadataName))
        {
            return null;
        }

        return IsRecordableRegex(member, HasInternalsVisibleTo(model.Compilation.Assembly)) &&
            member.GetDocumentationCommentId() is { Length: > 0 } id
                ? new ExtractResult([new ExportedEntry(id, GeneratedKind, "true", Description: null, 0, CheckedTree)], [])
                : ExtractResult.Empty;
    }

    private static bool IsRecordableRegex(ISymbol member, bool allowInternal) =>
        IsAccessibilityExportable(member.DeclaredAccessibility, allowInternal) && ContainersExportable(member, allowInternal) &&
        member.GetAttributes().Any(a => CheckedCodeRules.IsGeneratedRegexAttribute(a.AttributeClass)) &&
        CheckedCodeRules.HasRegexGeneratorBody(member);

    private static ExtractResult ExtractEntriesInDefaultMode(SemanticModel model, SyntaxNode node, SyntaxTree? checkedOnlyIn)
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

        if (node is BasePropertyDeclarationSyntax pd and (PropertyDeclarationSyntax or IndexerDeclarationSyntax))
        {
            if (model.GetDeclaredSymbol(pd) is not IPropertySymbol prop)
            {
                return ExtractResult.Empty;
            }

            return ExtractPropertyEntries(model, pd, prop, allowInternal);
        }

        if (node is TypeDeclarationSyntax td)
        {
            if (model.GetDeclaredSymbol(td) is not INamedTypeSymbol type)
            {
                return ExtractResult.Empty;
            }

            var rules = ExtractTypeRuleEntries(model, td, type, allowInternal);
            var construction = ExtractConstructionEntries(model, td, type, allowInternal);
            var checkedEntries = BuildRecordEntries(model.Compilation, type, allowInternal, checkedOnlyIn);
            return construction.IsDefaultOrEmpty && checkedEntries.IsEmpty
                ? rules
                : new ExtractResult(rules.Entries.AddRange(construction).AddRange(checkedEntries), rules.Problems);
        }

        return ExtractResult.Empty;
    }

    /// <summary>
    /// Why no contract of <paramref name="method"/> can be exported at all, or null when its contracts can be.
    /// </summary>
    private static string? UnsupportedShape(IMethodSymbol method) =>
        method.MethodKind switch
        {
            MethodKind.Constructor when method.Parameters.Any(p => p.RefKind != RefKind.None) =>
                "the contracts of constructors with ref, in or out parameters are not exported",
            MethodKind.Constructor => null,
            // #203: generic methods, members of generic types and operators are exported; the importing analyzer
            // compiles each contract as a stub generic over the same type parameters, a hidden one renamed (#228).
            // An `in` parameter is read like a value parameter: the callee cannot write through it, and its contract reads
            // the value the caller passed (#271). `ref`, `out` and a ref return can change the caller's variables.
            MethodKind.Ordinary or MethodKind.UserDefinedOperator or MethodKind.Conversion
                when method.ReturnsByRef || method.ReturnsByRefReadonly || method.Parameters.Any(p => p.RefKind is not (RefKind.None or RefKind.In)) =>
                "the contracts of methods with ref or out parameters or a ref return are not exported",
            MethodKind.Ordinary or MethodKind.UserDefinedOperator or MethodKind.Conversion => null,
            _ => "the contracts of this kind of member are not exported"
        };

    private static bool IsSpecCall(SemanticModel model, InvocationExpressionSyntax inv, out IMethodSymbol target)
    {
        if (model.GetSymbolInfo(inv).Symbol is IMethodSymbol m &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(m.ContainingType), "Verifiable.Contracts.Spec", StringComparison.Ordinal))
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
        if (unsupported is not null || decl is not (MethodDeclarationSyntax or ConstructorDeclarationSyntax or OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax))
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

        // [TypeAlias<T>] / [Refined<T>] IsValid and [Invariant] members are a type's rules: the type's declaration
        // exports them, or marks the type when it cannot (see ExtractTypeRuleEntries).
        if (!isPureAxiom && IsRuleMember(method))
        {
            return ExtractResult.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();
        var problemsBuilder = ImmutableArray.CreateBuilder<ExportProblem>();
        var order = 0;
        var isConstructor = method.MethodKind == MethodKind.Constructor;
        // A [Ghost] lemma's postconditions are what calling it is for (#203): a static void method, so they mention no result.
        var isLemma = isGhost && isVerifiable && method is { IsStatic: true, ReturnsVoid: true, MethodKind: MethodKind.Ordinary };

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
        var calls = decl.Body is { } body
            ? body.Statements.OfType<ExpressionStatementSyntax>().Select(static e => e.Expression).OfType<InvocationExpressionSyntax>().ToList()
            : decl.ExpressionBody?.Expression is InvocationExpressionSyntax bodyCall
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
                    if (!ContractExpressionCanonicalizer.TryCanonicalize(model, arg0, allowInternal, out var canonReq, out var why))
                    {
                        RequiresNotExported(inv, because, why!);
                    }
                    else if (isConstructor && ReadsInstance(canonReq))
                    {
                        RequiresNotExported(inv, because, ConstructedObjectReason);
                    }
                    else
                    {
                        builder.Add(new ExportedEntry(memberId!, "Requires", canonReq, because, order++, Tree(model, arg0)));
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
                    else if (isConstructor && (ReadsInstance(canonGuard) || ReadsInstance(canonReq)))
                    {
                        RequiresNotExported(inv, because, ConstructedObjectReason);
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
                else if (target.Name is "Ensures" or "EnsuresWhen" && (!method.ReturnsVoid || isConstructor || isLemma))
                {
                    // A constructor's postconditions are about the object it built: `this` and the result (#116).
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
            decl is MethodDeclarationSyntax or OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax &&
            decl is BaseMethodDeclarationSyntax md &&
            ((!method.IsVirtual && !method.IsOverride) || method.IsSealed || method.ContainingType.IsSealed) &&
            TryGetSingleReturnExpression(md, model, allowLeadingSpecs: true, out var bodyExpr) &&
            bodyExpr is not null &&
            ContractExpressionCanonicalizer.TryCanonicalize(model, bodyExpr, allowInternal, out var canonBody))
        {
            builder.Add(new ExportedEntry(memberId!, "Body", canonBody, null, order++, Tree(model, bodyExpr)));
        }

        return new ExtractResult(builder.ToImmutable(), problemsBuilder.ToImmutable());
    }

    private const string ConstructedObjectReason = "it reads the object being constructed";

    private static bool ReadsInstance(string canonicalExpression) =>
        canonicalExpression.Contains(ContractExpressionCanonicalizer.ThisPlaceholder);

    /// <summary>A <c>[TypeAlias&lt;T&gt;]</c>/<c>[Refined&lt;T&gt;]</c> <c>IsValid(T)</c> or an <c>[Invariant]</c> method: a rule of its type.</summary>
    private static bool IsRuleMember(IMethodSymbol method) =>
        method.ContainingType is { } type &&
        method.ReturnType.SpecialType == SpecialType.System_Boolean &&
        ((method.IsStatic && method.Name == "IsValid" && method.Parameters.Length == 1 &&
          TypeRefHelper.TryGetConstrainedUnderlyingType(type, out var underlying) && underlying is not null &&
          SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, underlying)) ||
         (!method.IsStatic && method.MethodKind == MethodKind.Ordinary && method.Parameters.Length == 0 &&
          TryGetInvariantDescription(method, out _)));

#if !VERIFIABLE_ANALYZERS
    private static Diagnostic ProblemDiagnostic(ExportProblem problem)
    {
        var descriptor = problem.IsRefusal
            ? GeneratorDescriptors.PreconditionNotExported
            : GeneratorDescriptors.PostconditionNotExported;
        var message = problem.Kind switch
        {
            ProblemKind.Precondition => ElmGeneratorFormatter.Format(
                "PRECONDITION NOT EXPORTED",
                problem.Location,
                $"The precondition `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                "A caller in another assembly must be held to every precondition, so verified callers there are refused (VER006) rather than proved against a weaker contract. Callers in this assembly are not affected.",
                problem.Fix),
            ProblemKind.Rule => ElmGeneratorFormatter.Format(
                "TYPE RULE NOT EXPORTED",
                problem.Location,
                $"The rule `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                $"Code in another assembly could build a `{problem.Member}` that breaks the rule, and this assembly's methods assume every `{problem.Member}` they receive keeps it. So verified code there is refused (VER006) where it constructs one (`new`, `with`, `From`). Code in this assembly is not affected.",
                problem.Fix),
            ProblemKind.PremiseRule => ElmGeneratorFormatter.Format(
                "TYPE RULE NOT EXPORTED",
                problem.Location,
                $"The rule `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                $"Other assemblies cannot construct a `{problem.Member}`, so for them the rule is only a fact about the values they receive: they can still use the type, but cannot rely on the rule.",
                problem.Fix),
            ProblemKind.PropertyValue => ElmGeneratorFormatter.Format(
                "PROPERTY NOT EXPORTED",
                problem.Location,
                $"The value of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                "A caller in another assembly would not know what the property returns, so verified code there is refused (VER006) where it reads it, rather than treating it as a stored field.",
                problem.Fix),
            _ => ElmGeneratorFormatter.Format(
                "POSTCONDITION NOT EXPORTED",
                problem.Location,
                $"The postcondition `{problem.Contract}` of `{problem.Member}` cannot be exported to other assemblies: {problem.Reason}.",
                "Callers in other assemblies can still call it, but cannot rely on this postcondition.",
                problem.Fix),
        };
        return Diagnostic.Create(descriptor, problem.Location, message);
    }
#endif

    private static string PropertyDisplay(IPropertySymbol prop) =>
        prop.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);

    private static ExtractResult ExtractPropertyEntries(
        SemanticModel model,
        BasePropertyDeclarationSyntax pd,
        IPropertySymbol prop,
        bool allowInternal)
    {
        if (prop.ContainingType is null ||
            !IsAccessibilityExportable(prop.DeclaredAccessibility, allowInternal) ||
            !ContainersExportable(prop, allowInternal))
        {
            return ExtractResult.Empty;
        }

        var inScope = IsInVerifiableScope(prop) || HasAttribute(prop, TypeRefHelper.GhostAttributeMetadataName);
        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();
        var problems = ImmutableArray.CreateBuilder<ExportProblem>();

        // A precondition on an accessor binds every caller that reads or writes the property. Callers in other
        // assemblies do not check accessor preconditions, so each one is a fail-closed marker on its accessor (#104).
        if (inScope && pd.AccessorList is not null)
        {
            foreach (var accessorDecl in pd.AccessorList.Accessors)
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
                        builder.Add(NotExportedMarker(accessorId, NotExportedText(ContractText(inv), because, reason), builder.Count));
                        problems.Add(new ExportProblem(inv.GetLocation(), ProblemKind.Precondition, MemberDisplay(accessor), ContractText(inv), reason, AccessorFix));
                    }
                }
            }
        }

        // A static property's accessor preconditions get the markers above (#152: before, a static property was left
        // out altogether, so callers in other assemblies read it without its precondition); nothing else is exported.
        if (prop.IsStatic ||
            pd is not PropertyDeclarationSyntax property ||
            prop.IsIndexer ||
            prop.GetMethod is not { } getMethod ||
            !IsAccessibilityExportable(getMethod.DeclaredAccessibility, allowInternal) ||
            prop.GetDocumentationCommentId() is not { Length: > 0 } memberId)
        {
            return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());
        }

        // An [Invariant] property is a rule of its type: the type's declaration exports it (ExtractTypeRuleEntries).
        if (prop.Type.SpecialType == SpecialType.System_Boolean && TryGetInvariantDescription(prop, out _))
        {
            return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());
        }

        var getter = property.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword));
        var isComputed = property.ExpressionBody is not null || getter?.Body is not null || getter?.ExpressionBody is not null;
        if (!inScope || !isComputed)
        {
            return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());
        }

        // A computed property on a [Verifiable] type or marked [Ghost]. Its value is exported as a Body; when it cannot
        // be, a caller in another assembly would otherwise take the property for a stored field (#104), so the Body
        // entry is a marker that refuses reads there.
        var bodyExpr = PropertyBodyExpression(property);
        string? why;
        if (bodyExpr is null)
        {
            why = "its getter is not a single expression";
        }
        else if (ContractExpressionCanonicalizer.TryCanonicalize(model, bodyExpr, allowInternal, out var canon, out why))
        {
            builder.Add(new ExportedEntry(memberId, "Body", canon, null, 0, Tree(model, bodyExpr)));
            return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());
        }

        var display = PropertyDisplay(prop);
        builder.Add(new ExportedEntry(
            memberId,
            "Body",
            NotExportedValueExpression,
            $"This property's value could not be exported, so reads from other assemblies are refused: {why}.",
            0,
            FalseTree(),
            $"the value of `{display}` cannot be exported: {why}"));
        problems.Add(new ExportProblem(
            bodyExpr?.GetLocation() ?? property.Identifier.GetLocation(),
            ProblemKind.PropertyValue,
            display,
            display,
            why!,
            PropertyFix));
        return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());
    }

    private static ExpressionSyntax? PropertyBodyExpression(PropertyDeclarationSyntax pd)
    {
        if (pd.ExpressionBody is not null)
        {
            return pd.ExpressionBody.Expression;
        }

        var getter = pd.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword));
        if (getter?.ExpressionBody is not null)
        {
            return getter.ExpressionBody.Expression;
        }

        return getter?.Body is { } gBody && LeadingContractBlock.StatementsAfterEntryGuard(gBody).ToList() is { Count: 1 } gStatements &&
               gStatements[0] is ReturnStatementSyntax gRet
            ? gRet.Expression
            : null;
    }

    private static string FalseTree() =>
        ContractJson.Write(
            new ContractJsonObject().Add("op", "const").Add("type", "bool").Add("value", "false"),
            indented: false);

    /// <summary>
    /// The rules declared in one declaration of <paramref name="type"/>: its <c>[TypeAlias&lt;T&gt;]</c> /
    /// <c>[Refined&lt;T&gt;]</c> <c>IsValid</c> and its <c>[Invariant]</c> members. Each is exported as an
    /// <c>IsValid</c> / <c>Invariant</c> entry. One that cannot be (it uses a private helper, or the member itself is
    /// not visible to other assemblies) is not left out (#104): the type gets a marker entry, keyed on the type, with
    /// the reason. Callers in other assemblies are then refused where they construct the type, since they could not
    /// be held to the rule; where they receive one, they simply do not assume it.
    /// </summary>
    private static ExtractResult ExtractTypeRuleEntries(
        SemanticModel model,
        TypeDeclarationSyntax td,
        INamedTypeSymbol type,
        bool allowInternal)
    {
        if (!IsExternallyExportable(type, allowInternal) ||
            type.GetDocumentationCommentId() is not { Length: > 0 } typeId)
        {
            return ExtractResult.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();
        var problems = ImmutableArray.CreateBuilder<ExportProblem>();
        var isAlias = TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out var aliasDesc);
        var constructible = isAlias || IsConstructibleElsewhere(type, allowInternal);
        var typeName = type.Name;

        void NotExported(string kind, string rule, string? description, string reason, Location location)
        {
            var text = description is null
                ? $"the rule `{rule}` cannot be exported: {reason}"
                : $"the rule `{rule}` (\"{description}\") cannot be exported: {reason}";
            builder.Add(new ExportedEntry(
                typeId,
                kind,
                NotExportedExpression,
                $"This rule of {typeName} could not be exported, so other assemblies cannot construct {typeName}: {reason}.",
                builder.Count,
                FalseTree(),
                text));
            problems.Add(new ExportProblem(
                location,
                constructible ? ProblemKind.Rule : ProblemKind.PremiseRule,
                typeName,
                rule,
                reason,
                RuleFix));
        }

        foreach (var member in td.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax md when model.GetDeclaredSymbol(md) is IMethodSymbol method && IsRuleMember(method):
                {
                    var isValid = method.IsStatic;
                    var kind = isValid ? "IsValid" : "Invariant";
                    var description = isValid ? aliasDesc : InvariantDescription(method);
                    var rule = $"{typeName}.{method.Name}({string.Join(", ", method.Parameters.Select(p => p.Type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)))})";
                    ExportRule(kind, rule, description, method, TryGetSingleReturnExpression(md, model, allowLeadingSpecs: false, out var e) ? e : null, md.Identifier.GetLocation());
                    break;
                }

                case PropertyDeclarationSyntax pd when model.GetDeclaredSymbol(pd) is IPropertySymbol prop &&
                                                       !prop.IsStatic && !prop.IsIndexer &&
                                                       prop.Type.SpecialType == SpecialType.System_Boolean &&
                                                       TryGetInvariantDescription(prop, out var invDesc):
                    ExportRule("Invariant", $"{typeName}.{prop.Name}", invDesc, prop, PropertyBodyExpression(pd), pd.Identifier.GetLocation());
                    break;
            }
        }

        return new ExtractResult(builder.ToImmutable(), problems.ToImmutable());

        void ExportRule(string kind, string rule, string? description, ISymbol member, ExpressionSyntax? body, Location location)
        {
            string? why;
            if (!IsAccessibilityExportable(member.DeclaredAccessibility, allowInternal))
            {
                why = $"it is {AccessibilityWord(member.DeclaredAccessibility, allowInternal)}, so other assemblies cannot see it";
            }
            else if (member is IPropertySymbol { GetMethod: { } getter } && !IsAccessibilityExportable(getter.DeclaredAccessibility, allowInternal))
            {
                why = $"its getter is {AccessibilityWord(getter.DeclaredAccessibility, allowInternal)}, so other assemblies cannot see it";
            }
            else if (body is null)
            {
                why = "it is not a single expression";
            }
            else if (ContractExpressionCanonicalizer.TryCanonicalize(model, body, allowInternal, out var canon, out why))
            {
                if (member.GetDocumentationCommentId() is { Length: > 0 } memberId)
                {
                    builder.Add(new ExportedEntry(memberId, kind, canon, description, builder.Count, Tree(model, body)));
                    return;
                }

                why = "it has no documentation ID";
            }

            NotExported(kind, rule, description, why!, body?.GetLocation() ?? location);
        }
    }

    private static string AccessibilityWord(Accessibility accessibility, bool allowInternal) => accessibility switch
    {
        Accessibility.Private => "private",
        Accessibility.Internal or Accessibility.ProtectedAndInternal => allowInternal ? "internal" : "internal and this assembly has no [InternalsVisibleTo]",
        _ => "not visible to other assemblies",
    };

    private static string? InvariantDescription(ISymbol symbol) =>
        TryGetInvariantDescription(symbol, out var description) ? description : null;

    /// <summary>
    /// True when code in another assembly can make a new value of <paramref name="type"/>: through a constructor it can
    /// call (other than a parameterless one, which the gatekeeper already refuses for a type with rules, VER003), or
    /// with <c>with</c> on a record that has members it can set.
    /// </summary>
    private static bool IsConstructibleElsewhere(INamedTypeSymbol type, bool allowInternal)
    {
        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0 ||
                (type.IsRecord && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type)))
            {
                continue;
            }

            if (IsAccessibilityExportable(ctor.DeclaredAccessibility, allowInternal))
            {
                return true;
            }
        }

        if (type.IsRecord)
        {
            foreach (var member in type.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, SetMethod: { } setter } p &&
                    IsAccessibilityExportable(p.DeclaredAccessibility, allowInternal) &&
                    IsAccessibilityExportable(setter.DeclaredAccessibility, allowInternal))
                {
                    return true;
                }

                if (member is IFieldSymbol { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false } f &&
                    IsAccessibilityExportable(f.DeclaredAccessibility, allowInternal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainersExportable(ISymbol symbol, bool allowInternal)
    {
        for (var cur = symbol.ContainingType; cur is not null; cur = cur.ContainingType)
        {
            if (!IsAccessibilityExportable(cur.DeclaredAccessibility, allowInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetSingleReturnExpression(
        BaseMethodDeclarationSyntax md,
        SemanticModel model,
        bool allowLeadingSpecs,
        out ExpressionSyntax? expr)
    {
        if (md.ExpressionBody is not null)
        {
            expr = md.ExpressionBody.Expression;
            return true;
        }

        // The entry guard (#323) changes nothing the body computes, so it is not part of what is exported.
        if (LeadingContractBlock.StatementsAfterEntryGuardOrNull(md.Body) is { Count: > 0 } statements &&
            statements[statements.Count - 1] is ReturnStatementSyntax ret &&
            ret.Expression is not null)
        {
            if (statements.Count == 1)
            {
                expr = ret.Expression;
                return true;
            }

            if (allowLeadingSpecs)
            {
                for (var i = 0; i < statements.Count - 1; i++)
                {
                    if (statements[i] is not ExpressionStatementSyntax exprStmt ||
                        exprStmt.Expression is not InvocationExpressionSyntax inv ||
                        model.GetSymbolInfo(inv).Symbol is not IMethodSymbol target ||
                        !string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(target.ContainingType), "Verifiable.Contracts.Spec", StringComparison.Ordinal) ||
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

    // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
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

    /// <summary>
    /// Whether <paramref name="symbol"/> has the attribute. An attribute of namespace <c>Verifiable.Contracts</c> counts only
    /// when the <c>Verifiable.Contracts</c> assembly declares it, as the analyzers read it (#250): a look-alike declared
    /// elsewhere makes nothing <c>[Verifiable]</c>, so nothing is recorded as checked for it.
    /// </summary>
    private static bool HasAttribute(ISymbol symbol, string metadataFullName) =>
        symbol.GetAttributes().Any(a => a.AttributeClass is { } c && string.Equals(c.ToDisplayString(), metadataFullName, StringComparison.Ordinal) &&
            (!metadataFullName.StartsWith("Verifiable.Contracts.", StringComparison.Ordinal) || CheckedCodeRules.IsContracts(c)));

    private static bool TryGetInvariantDescription(ISymbol symbol, out string? description)
    {
        var attr = symbol.GetAttributes().FirstOrDefault(a =>
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), TypeRefHelper.InvariantAttributeMetadataName, StringComparison.Ordinal));
        description = attr is { ConstructorArguments.Length: >= 1 } ? attr.ConstructorArguments[0].Value as string : null;
        return attr is not null;
    }

    /// <summary>The same scope as <c>VerifiableSymbolHelpers.IsProved</c> (#334): [VerifiableCandidate] and [Effects] members are not in it.</summary>
    private static bool IsInVerifiableScope(ISymbol symbol) => IsVerifiedScope(symbol);
}
