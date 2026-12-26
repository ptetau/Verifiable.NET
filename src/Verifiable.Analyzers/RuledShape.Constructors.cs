using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>Every constructor ends with the check, and lets no one see the value before it.</summary>
internal static partial class RuledShape
{
    private const string EndWithCheck = "end every constructor with `VerifiableEntry.Built(this);`";

    private static void AddConstructorReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        var declared = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (declared.Count == 0 && !IsAlias(type))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.NoConstructor,
                $"it declares no constructor: write one and {EndWithCheck}", Refuses: true));
        }

        foreach (var constructor in declared)
        {
            AddDeclarationsReasons(compilation, type, constructor, reasons, cancellationToken);
        }
    }

    private static void AddDeclarationsReasons(Compilation compilation, INamedTypeSymbol type, IMethodSymbol constructor, List<ShapeReason> reasons,
        CancellationToken cancellationToken)
    {
        // Both parts of a partial constructor. An alias's generated constructor runs `IsValid`.
        var written = StorageAnalysis.Declarations(constructor, cancellationToken).Where(s => !IsGenerated(s.SyntaxTree, cancellationToken)).ToList();
        var bodies = written.Where(s => s is not ConstructorDeclarationSyntax { Body: null, ExpressionBody: null }).ToList();
        if (written.Count > 0 && bodies.Count == 0)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.UnreadableConstructor,
                "the body of a constructor cannot be read (`extern`, or a partial one with no implementation): write it in C#", Refuses: true));
        }

        foreach (var syntax in bodies)
        {
            AddConstructorReason(compilation, type, constructor, syntax, reasons, cancellationToken);
        }
    }

    private static readonly ConditionalWeakTable<SyntaxTree, object> Generated = new();

    /// <summary>Whether a Verifiable generator wrote the file. Asked of every declaration, so remembered for each file.</summary>
    private static bool IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) =>
        (bool)Generated.GetValue(tree, t => GeneratorOutputMarker.HasValidStamp(t.GetText(cancellationToken).ToString()));

    private static void AddConstructorReason(Compilation compilation, INamedTypeSymbol type, IMethodSymbol constructor, SyntaxNode syntax,
        List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        if (syntax is not ConstructorDeclarationSyntax declaration)
        {
            var form = type.IsRecord ? "it is a positional record" : "it has a primary constructor";
            reasons.Add(new ShapeReason(ShapeReasonKind.PositionalConstructor,
                $"{form}: declare get-only properties and an explicit constructor, and {EndWithCheck}", Refuses: true));
            return;
        }

        var onlyChains = declaration.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) == true &&
            declaration.Body is { Statements.Count: 0 };
        if (IsAlias(type))
        {
            if (!onlyChains)
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.AliasConstructor,
                "a constructor of your own in a type alias can set `Value` past `IsValid`: remove it, or chain `: this(value)` with an empty body", Refuses: false));
            }

            return;
        }

        var last = declaration.Body?.Statements.LastOrDefault();
        if (last is null || !LeadingContractBlock.IsTrailingConstructionCheck(last))
        {
            if (!(onlyChains && ConstructionChecks.Of(compilation, constructor, cancellationToken) == ConstructionCheckRun.Chained))
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.NoTrailingCheck,
                $"a constructor does not end with the check: {EndWithCheck}, or chain `: this(...)` to one with an empty body", Refuses: true));
            }

            return;
        }

        AddBodyReasons(compilation, declaration, reasons, cancellationToken);
    }

    private static void AddBodyReasons(Compilation compilation, ConstructorDeclarationSyntax declaration, List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        var body = declaration.Body!;
        if (body.DescendantNodes(n => n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)).OfType<ReturnStatementSyntax>().Any())
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.ReturnBeforeCheck,
                "a constructor can `return` before the check: remove the `return`", Refuses: true));
        }

        if (LetsThisOutIn(compilation, body.Statements.Where(s => !LeadingContractBlock.IsTrailingConstructionCheck(s)), cancellationToken))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.ThisLetOut,
                "a constructor lets `this` out before the check (passed on, captured, or a method or property of its own run): " +
                "until then, use `this` only for fields and auto-properties", Refuses: true));
        }
    }

    /// <summary>
    /// Whether a constructor, copy constructor or <c>init</c> or <c>set</c> accessor of <paramref name="type"/>, which an
    /// initializer or a <see langword="with"/> runs before the value is finished, lets <see langword="this"/> out: whoever
    /// gets it sees the value still change. A body that cannot be read may do so.
    /// </summary>
    private static bool LetsItselfOut(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.GetMembers().OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.MethodKind is MethodKind.Constructor or MethodKind.PropertySet)
            .Any(m => MayLetThisOut(compilation, m, cancellationToken));

    private static bool MayLetThisOut(Compilation compilation, IMethodSymbol method, CancellationToken cancellationToken)
    {
        // A primary constructor, and a positional record's accessor, have no body and nothing to say of `this`.
        var written = StorageAnalysis.Declarations(method, cancellationToken)
            .Where(s => s is ConstructorDeclarationSyntax or AccessorDeclarationSyntax or ArrowExpressionClauseSyntax).ToList();
        var bodies = written.SelectMany(BodyOf).ToList();
        if (written.Count > 0 && bodies.Count == 0 && (method.IsExtern || written.Any(IsPartialWithNoBody)))
        {
            return true;
        }

        return LetsThisOutIn(compilation, bodies, cancellationToken) || GoesOnAfterACheck(compilation, method, bodies, cancellationToken);
    }

    /// <summary>A constructor that chains into a check hands the value to the rules before its own body has run.</summary>
    private static bool GoesOnAfterACheck(Compilation compilation, IMethodSymbol method, List<SyntaxNode> bodies, CancellationToken cancellationToken) =>
        method.MethodKind == MethodKind.Constructor && bodies.Count > 0 &&
        ConstructionChecks.Of(compilation, method, cancellationToken) == ConstructionCheckRun.Chained;

    private static IEnumerable<SyntaxNode> BodyOf(SyntaxNode declaration)
    {
        var (block, arrow) = declaration switch
        {
            ConstructorDeclarationSyntax c => (c.Body, c.ExpressionBody),
            AccessorDeclarationSyntax a => (a.Body, a.ExpressionBody),
            _ => (null, declaration as ArrowExpressionClauseSyntax),
        };
        if (block is not null)
        {
            return LeadingContractBlock.StatementsAfterEntryGuard(block);
        }

        return arrow is null ? [] : [arrow.Expression];
    }

    private static bool IsPartialWithNoBody(SyntaxNode declaration) =>
        declaration.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault()?.Modifiers.Any(SyntaxKind.PartialKeyword) == true;

    private static bool LetsThisOutIn(Compilation compilation, IEnumerable<SyntaxNode> code, CancellationToken cancellationToken) =>
        code.Select(node => compilation.GetSemanticModel(node.SyntaxTree).GetOperation(node, cancellationToken))
            .OfType<IOperation>()
            .SelectMany(o => o.DescendantsAndSelf())
            .OfType<IInstanceReferenceOperation>()
            .Any(LetsThisOut);

    private static bool LetsThisOut(IInstanceReferenceOperation self)
    {
        if (self.ReferenceKind != InstanceReferenceKind.ContainingTypeInstance)
        {
            return false; // The object an initializer or a pattern builds, not `this`.
        }

        for (var parent = self.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return true;
            }
        }

        return self.Parent switch
        {
            IFieldReferenceOperation field => field.Instance != self,
            IPropertyReferenceOperation property => property.Instance != self || !IsAutoProperty(property.Property),
            _ => true,
        };
    }

    /// <summary>A property whose accessors only store and read a value: none has a body, in either part of a partial one.</summary>
    private static bool IsAutoProperty(IPropertySymbol property) =>
        property is { IsVirtual: false, IsOverride: false, IsAbstract: false, IsExtern: false, DeclaringSyntaxReferences.IsEmpty: false } &&
        !CheckedCodeRules.IsPartialMember(property) &&
        property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is PropertyDeclarationSyntax declaration && CheckedCodeRules.IsAutoPropertyDeclaration(declaration));
}
