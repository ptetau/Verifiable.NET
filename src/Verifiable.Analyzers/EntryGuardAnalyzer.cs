using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The run-time half of the cage entry contract (#323), <c>VER009</c>. In a build with
/// <c>VerifiableRuntimeBoundaryChecks</c> (which defines <c>VERIFIABLE_RUNTIME_CHECKS</c>), every proved member whose proof
/// assumes a fact of <see cref="CageEntryContract"/> about its receiver or parameters must start with a call of its generated
/// entry guard, <c>VerifiableEntry.&lt;Member&gt;(...)</c> (<see cref="EntryGuardGenerator"/>), and the guard must reach every
/// part the prover assumes a fact of. In every build, a leading guard call must bind to the guard generated for its member,
/// and every guard file must be exactly what the generator writes for the compilation the analyzers prove: the prover takes a
/// leading guard call for a check that changes nothing, so it must be one.
/// </summary>
/// <remarks>
/// Not held to it: members the compiler declares (a record's <c>Equals</c>, a default constructor), whose bodies no proof
/// follows; and members the Verifiable generators write (<c>MapTo</c>, <c>[Dated]</c> dispatchers), which cannot start with
/// a guard. Their entry facts are trusted, as the trusted core lists (docs/trusted-core.md).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EntryGuardAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableArray<SyntaxKind> MemberKinds =
    [
        SyntaxKind.MethodDeclaration, SyntaxKind.ConstructorDeclaration, SyntaxKind.DestructorDeclaration,
        SyntaxKind.OperatorDeclaration, SyntaxKind.ConversionOperatorDeclaration, SyntaxKind.GetAccessorDeclaration,
        SyntaxKind.SetAccessorDeclaration, SyntaxKind.InitAccessorDeclaration, SyntaxKind.AddAccessorDeclaration,
        SyntaxKind.RemoveAccessorDeclaration,
    ];

    private static readonly ImmutableArray<SyntaxKind> TypeKinds =
    [
        SyntaxKind.ClassDeclaration, SyntaxKind.StructDeclaration, SyntaxKind.RecordDeclaration, SyntaxKind.RecordStructDeclaration,
    ];

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [VerifiableDescriptors.EntryNotGuarded];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // The guard files are generated: they are what is checked.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var state = new GuardState(start.Compilation, start.Options);
            start.RegisterSyntaxTreeAction(state.AnalyzeGuardFile);
            start.RegisterSyntaxNodeAction(state.AnalyzeMember, MemberKinds);
            start.RegisterSyntaxNodeAction(state.AnalyzePrimaryConstructor, TypeKinds);
        });
    }

    /// <summary>Whether the run-time checks are on for <paramref name="tree"/>: <c>VERIFIABLE_RUNTIME_CHECKS</c> is defined.</summary>
    internal static bool RuntimeChecksOn(SyntaxTree tree) =>
        tree.Options.PreprocessorSymbolNames.Contains(EntryGuardEmitter.Symbol, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="path"/> is where <see cref="EntryGuardGenerator"/> puts a file (its marker aside).</summary>
    internal static bool IsGuardPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var parts = path!.Split('/', '\\');
        return parts.Length >= 3 &&
            string.Equals(parts[parts.Length - 2], "Verifiable.Analyzers." + nameof(EntryGuardGenerator), StringComparison.Ordinal) &&
            parts[parts.Length - 3] is "Verifiable.Analyzers" or "Verifiable.Analyzers.Bootstrap";
    }

    /// <summary>
    /// Whether <paramref name="member"/> must start with its entry guard when the run-time checks are on: a proved member
    /// written in source whose proof relies on its entry facts (<see cref="CageEntryContract.ProofReliesOnEntry"/>).
    /// </summary>
    internal static bool IsHeldToGuard(IMethodSymbol member) =>
        !member.IsImplicitlyDeclared &&
        CageEntryContract.ProofReliesOnEntry(member) &&
        !VerifiableSymbolHelpers.IsGeneratedByVerifiableGenerators(member) &&
        !VerifiableSymbolHelpers.IsEntryGuardCode(member);

    /// <summary>The call of the entry guard of <paramref name="member"/>, as it is written: <c>VerifiableEntry.Name(this, a, b);</c>.</summary>
    internal static string GuardCall(IMethodSymbol member)
    {
        var arguments = new List<string>();
        if (EntryGuardEmitter.TakesReceiver(member))
        {
            arguments.Add("this");
        }

        arguments.AddRange(EntryGuardEmitter.GuardParameters(member).Select(p => SyntaxFacts.GetKeywordKind(p.Name) != SyntaxKind.None ? "@" + p.Name : p.Name));
        return EntryGuardEmitter.ClassName + "." + EntryGuardEmitter.GuardName(member) + "(" + string.Join(", ", arguments) + ");";
    }

    /// <summary>The per-compilation state: the guard files the generator writes for what the analyzers see.</summary>
    private sealed class GuardState(Compilation compilation, AnalyzerOptions options)
    {
        private readonly Lazy<List<EntryGuardEmitter.GuardFile>> _files = new(
            () => EntryGuardEmitter.Files(
                compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(t => IsGuardPath(t.FilePath))),
                tree => CageEntryContract.SettingsFor(options, tree),
                CancellationToken.None),
            LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>Reports a file at the guard generator's path whose text is not what it writes for this compilation.</summary>
        public void AnalyzeGuardFile(SyntaxTreeAnalysisContext ctx)
        {
            if (!IsGuardPath(ctx.Tree.FilePath))
            {
                return;
            }

            var hintName = ctx.Tree.FilePath.Substring(ctx.Tree.FilePath.LastIndexOfAny(['/', '\\']) + 1);
            var text = ctx.Tree.GetText(ctx.CancellationToken).ToString();
            var expected = _files.Value.Find(f => string.Equals(f.Hint, hintName, StringComparison.Ordinal));
            string? problem = null;
            if (expected is null)
            {
                problem = "the guard generator writes no such file for the compilation the analyzers prove";
            }
            else if (!string.Equals(GeneratorOutputMarker.Stamp(expected.Text), text, StringComparison.Ordinal))
            {
                problem = "it is not what the guard generator writes for the compilation the analyzers prove (" + FirstDifference(text, GeneratorOutputMarker.Stamp(expected.Text)) + ")";
            }

            if (problem is not null)
            {
                var location = Location.Create(ctx.Tree, new TextSpan(0, 0));
                ctx.ReportDiagnostic(Create(
                    location,
                    $"The entry guard file `{hintName}` cannot be trusted: {problem}.",
                    "The prover takes a leading `VerifiableEntry` call for a check that changes nothing, so the guards must be exactly the ones generated from the code that is proved. Another source generator that adds or changes the types they check, or writes a file at this path, makes them differ.",
                    "Remove the generator or file that changes the guarded types, or that writes at this path; then rebuild."));
            }
        }

        /// <summary>Checks a member's leading guard call, and, with the run-time checks on, that a member that needs one has it.</summary>
        public void AnalyzeMember(SyntaxNodeAnalysisContext ctx)
        {
            if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ctx.CancellationToken) is not IMethodSymbol member)
            {
                return;
            }

            var (body, arrow) = ctx.Node switch
            {
                BaseMethodDeclarationSyntax m => (m.Body, (SyntaxNode?)m.ExpressionBody),
                AccessorDeclarationSyntax a => (a.Body, a.ExpressionBody),
                _ => (null, null),
            };
            var leading = body is null ? null : LeadingContractBlock.LeadingEntryGuard(body);
            if (leading is not null)
            {
                CheckGuardCall(ctx, member, (InvocationExpressionSyntax)leading.Expression);
            }

            if ((body is null && arrow is null) || !RuntimeChecksOn(ctx.Node.SyntaxTree) || !IsHeldToGuard(member))
            {
                return;
            }

            var plan = PlanOf(member);
            if (!plan.ChecksAnything && plan.Gaps.Count == 0)
            {
                return;
            }

            var location = Header(ctx.Node);
            if (leading is null)
            {
                ReportMissing(ctx, member, body is null, location);
            }
            else if (plan.Gaps.Count > 0)
            {
                ReportGaps(ctx, member, plan, location);
            }
        }

        /// <summary>
        /// Reports a primary constructor that needs a guard and runs code a proof follows (member initializers, the base
        /// constructor's arguments): it has no body to start with one.
        /// </summary>
        public void AnalyzePrimaryConstructor(SyntaxNodeAnalysisContext ctx)
        {
            if (ctx.Node is not TypeDeclarationSyntax { ParameterList.Parameters.Count: > 0 } declaration ||
                !RuntimeChecksOn(ctx.Node.SyntaxTree) ||
                ctx.SemanticModel.GetDeclaredSymbol(declaration, ctx.CancellationToken) is not INamedTypeSymbol type)
            {
                return;
            }

            var constructor = type.InstanceConstructors.FirstOrDefault(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax(ctx.CancellationToken) == declaration));
            var runsCode = InitializerProjection.HasInstanceMemberInitializers(type) ||
                declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().Any(b => b.ArgumentList.Arguments.Count > 0) == true;
            if (constructor is null || !runsCode || !CageEntryContract.ProofReliesOnEntry(constructor) || !PlanOf(constructor).ChecksAnything)
            {
                return;
            }

            ctx.ReportDiagnostic(Create(
                declaration.ParameterList!.GetLocation(),
                $"The primary constructor of `{type.Name}` assumes facts about its parameters where it starts, and its member initializers or base constructor arguments rely on them, but a primary constructor has no body to start with an entry guard.",
                Spirit,
                $"Write an explicit constructor that starts with `{GuardCall(constructor)}`, and move the initializers into it."));
        }

        private EntryGuardEmitter.GuardPlan PlanOf(IMethodSymbol member) =>
            GeneratedPlanOf(member) ?? EntryGuardEmitter.PlanFor(compilation, member, tree => CageEntryContract.SettingsFor(options, tree));

        /// <summary>
        /// The plan of the guard the generator writes for <paramref name="member"/>, if it writes one. The files are written
        /// from the compilation without them, whose symbols are not this compilation's: a member is found by its declaration.
        /// </summary>
        private EntryGuardEmitter.GuardPlan? GeneratedPlanOf(IMethodSymbol member)
        {
            var declaration = member.DeclaringSyntaxReferences.FirstOrDefault();
            return declaration is null
                ? null
                : _files.Value.SelectMany(f => f.Guards).FirstOrDefault(g =>
                    g.Member.DeclaringSyntaxReferences.FirstOrDefault() is { } other &&
                    other.SyntaxTree == declaration.SyntaxTree && other.Span == declaration.Span);
        }

        /// <summary>Reports a leading guard call that is not the call of the guard generated for <paramref name="member"/>.</summary>
        private void CheckGuardCall(SyntaxNodeAnalysisContext ctx, IMethodSymbol member, InvocationExpressionSyntax call)
        {
            var target = ctx.SemanticModel.GetSymbolInfo(call, ctx.CancellationToken).Symbol as IMethodSymbol;
            var plan = GeneratedPlanOf(member);
            var problem = WhyNotTheGuard(member, call, target, plan);
            if (problem is null)
            {
                return;
            }

            ctx.ReportDiagnostic(Create(
                call.GetLocation(),
                "`" + call.ToString() + "` is not the entry guard generated for `" + member.ToDisplayString() + "`: " + problem + ".",
                "The prover takes a leading `VerifiableEntry` call for a check that changes nothing, so it must be the guard the generator wrote for this member, given this member's own receiver and parameters.",
                $"Write `{GuardCall(member)}` as the first statement."));
        }

        private static string? WhyNotTheGuard(IMethodSymbol member, InvocationExpressionSyntax call, IMethodSymbol? target, EntryGuardEmitter.GuardPlan? plan)
        {
            if (plan is null)
            {
                return EntryGuardEmitter.HolderProblem(member.ContainingType) ?? "no guard is generated for it";
            }

            if (plan.Clashes)
            {
                return plan.Gaps[plan.Gaps.Count - 1];
            }

            if (target is null || !VerifiableSymbolHelpers.IsEntryGuardCode(target) ||
                !SymbolEqualityComparer.Default.Equals(target.ContainingType.ContainingType?.OriginalDefinition, member.ContainingType.OriginalDefinition) ||
                !string.Equals(target.Name, plan.Name, StringComparison.Ordinal))
            {
                return $"it does not call `{EntryGuardEmitter.ClassName}.{plan.Name}` of `{member.ContainingType.Name}`";
            }

            var expected = new List<(string Name, ITypeSymbol Type)>();
            if (plan.WithReceiver)
            {
                expected.Add(("this", member.ContainingType));
            }

            expected.AddRange(EntryGuardEmitter.GuardParameters(member).Select(p => (p.Name, p.Type)));
            var arguments = call.ArgumentList.Arguments;
            if (arguments.Count != expected.Count || target.Parameters.Length != expected.Count)
            {
                return "it is not given the member's receiver and parameters, in order";
            }

            for (var i = 0; i < expected.Count; i++)
            {
                var argument = arguments[i];
                var named = argument.Expression switch
                {
                    ThisExpressionSyntax => "this",
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    _ => null,
                };
                if (argument.NameColon is not null || !argument.RefKindKeyword.IsKind(SyntaxKind.None) || !string.Equals(named, expected[i].Name, StringComparison.Ordinal) ||
                    !SymbolEqualityComparer.Default.Equals(target.Parameters[i].Type, expected[i].Type))
                {
                    return "it is not given the member's receiver and parameters, in order";
                }
            }

            return null;
        }

        private static void ReportMissing(SyntaxNodeAnalysisContext ctx, IMethodSymbol member, bool expressionBodied, Location location)
        {
            var holderProblem = EntryGuardEmitter.HolderProblem(member.ContainingType);
            string fix;
            if (holderProblem is not null)
            {
                fix = $"Make the type and every type it is nested in `partial`, then start the member with `{GuardCall(member)}`.";
            }
            else
            {
                fix = expressionBodied ? $"Give it a block body that starts with `{GuardCall(member)}`." : $"Add `{GuardCall(member)}` as its first statement.";
            }

            ctx.ReportDiagnostic(Create(
                location,
                $"`{member.ToDisplayString()}` assumes facts about its receiver or parameters where it starts, and with `VerifiableRuntimeBoundaryChecks` they must be checked there, but it does not start with its entry guard" +
                (holderProblem is null ? "." : $": {holderProblem}."),
                Spirit,
                fix));
        }

        private static void ReportGaps(SyntaxNodeAnalysisContext ctx, IMethodSymbol member, EntryGuardEmitter.GuardPlan plan, Location location) =>
            ctx.ReportDiagnostic(Create(
                location,
                $"The entry guard of `{member.ToDisplayString()}` cannot check every fact its proof assumes where it starts: {string.Join("; ", plan.Gaps)}.",
                Spirit,
                "Change the member or the types it takes so the guard can reach every part the proof relies on (a type the guard can name, a field or property it can read, a framework collection it can enumerate), or leave the member out of proof."));

        private const string Spirit =
            "A proof assumes the facts of the cage entry contract (non-null references, declared enum members, non-default arrays, type rules and `[Invariant]` rules of every part) about what a member is given. With `VerifiableRuntimeBoundaryChecks`, the build promises they are checked where a proved member starts, so a caller that is not proved cannot break them unseen.";

        private static Diagnostic Create(Location location, string intro, string spirit, string fix) =>
            Diagnostic.Create(
                VerifiableDescriptors.EntryNotGuarded,
                location,
                ElmDiagnosticFormatter.Format(VerifiableDescriptors.EntryNotGuarded.Title.ToString(System.Globalization.CultureInfo.InvariantCulture), location, intro, spirit: spirit, fixHint: fix));

        /// <summary>The declaration's header: its name, not the whole body.</summary>
        private static Location Header(SyntaxNode node) => node switch
        {
            MethodDeclarationSyntax m => m.Identifier.GetLocation(),
            ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
            DestructorDeclarationSyntax d => d.Identifier.GetLocation(),
            OperatorDeclarationSyntax o => o.OperatorToken.GetLocation(),
            ConversionOperatorDeclarationSyntax c => c.Type.GetLocation(),
            AccessorDeclarationSyntax a => a.Keyword.GetLocation(),
            _ => node.GetLocation(),
        };

        private static string FirstDifference(string written, string expected)
        {
            var a = written.Split('\n');
            var b = expected.Split('\n');
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                var x = i < a.Length ? a[i].TrimEnd('\r') : string.Empty;
                var y = i < b.Length ? b[i].TrimEnd('\r') : string.Empty;
                if (!string.Equals(x, y, StringComparison.Ordinal))
                {
                    return "line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " differs";
                }
            }

            return "the line ends differ";
        }
    }
}
