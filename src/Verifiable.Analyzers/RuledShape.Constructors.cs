using System.Collections.Generic;
using System.Linq;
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

    private static void AddConstructorReasons(Compilation compilation, INamedTypeSymbol type, List<string> reasons, CancellationToken cancellationToken)
    {
        var declared = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (declared.Count == 0 && !IsAlias(type))
        {
            reasons.Add($"it declares no constructor: write one and {EndWithCheck}");
        }

        foreach (var constructor in declared)
        {
            foreach (var syntax in constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)))
            {
                // An alias's generated constructor runs `IsValid`.
                if (!GeneratorOutputMarker.HasValidStamp(syntax.SyntaxTree.GetText(cancellationToken).ToString()))
                {
                    AddConstructorReason(compilation, type, constructor, syntax, reasons, cancellationToken);
                }
            }
        }
    }

    private static void AddConstructorReason(Compilation compilation, INamedTypeSymbol type, IMethodSymbol constructor, SyntaxNode syntax,
        List<string> reasons, CancellationToken cancellationToken)
    {
        if (syntax is not ConstructorDeclarationSyntax declaration)
        {
            var form = type.IsRecord ? "it is a positional record" : "it has a primary constructor";
            reasons.Add($"{form}: declare get-only properties and an explicit constructor, and {EndWithCheck}");
            return;
        }

        if (declaration.Body is null && declaration.ExpressionBody is null)
        {
            return; // The other part of a partial constructor.
        }

        var onlyChains = declaration.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) == true &&
            declaration.Body is { Statements.Count: 0 };
        if (IsAlias(type))
        {
            if (!onlyChains)
            {
                reasons.Add("a constructor of your own in a type alias can set `Value` past `IsValid`: remove it, or chain `: this(value)` with an empty body");
            }

            return;
        }

        var last = declaration.Body?.Statements.LastOrDefault();
        if (last is null || !LeadingContractBlock.IsTrailingConstructionCheck(last))
        {
            if (!(onlyChains && ConstructionChecks.Of(compilation, constructor, cancellationToken) == ConstructionCheckRun.Chained))
            {
                reasons.Add($"a constructor does not end with the check: {EndWithCheck}, or chain `: this(...)` to one with an empty body");
            }

            return;
        }

        AddBodyReasons(compilation, declaration, reasons, cancellationToken);
    }

    private static void AddBodyReasons(Compilation compilation, ConstructorDeclarationSyntax declaration, List<string> reasons, CancellationToken cancellationToken)
    {
        var body = declaration.Body!;
        if (body.DescendantNodes(n => n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)).OfType<ReturnStatementSyntax>().Any())
        {
            reasons.Add("a constructor can `return` before the check: remove the `return`");
        }

        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        var operations = body.Statements.Where(s => !LeadingContractBlock.IsTrailingConstructionCheck(s))
            .Select(s => model.GetOperation(s, cancellationToken))
            .Where(o => o is not null);
        if (operations.SelectMany(o => o!.DescendantsAndSelf()).OfType<IInstanceReferenceOperation>().Any(LetsThisOut))
        {
            reasons.Add("a constructor lets `this` out before the check (passed on, captured, or a method or property of its own run): " +
                "until then, use `this` only for fields and auto-properties");
        }
    }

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

    /// <summary>A property whose accessors only store and read a value: none has a body.</summary>
    private static bool IsAutoProperty(IPropertySymbol property) =>
        property is { IsVirtual: false, IsOverride: false, IsAbstract: false } && !property.DeclaringSyntaxReferences.IsEmpty &&
        property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is PropertyDeclarationSyntax { ExpressionBody: null, AccessorList: { } list } &&
            list.Accessors.All(a => a.Body is null && a.ExpressionBody is null));
}
