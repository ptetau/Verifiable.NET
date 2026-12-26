using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// A port builds a fresh object through the public constructor and setters, so private state is not input. Input is lost
/// only when the type shows a stored value that the raw form has no place for: an auto-property, a public field, or a
/// property that hands out a field. A referenced type has no bodies to read, so there the last is not seen.
/// </summary>
internal static class PortShownMembers
{
    /// <summary>What to write for the first shown value of <paramref name="type"/> the raw form has no place for, or null.</summary>
    public static string? WhyLeftOut(INamedTypeSymbol type, IMethodSymbol chosen, Compilation compilation)
    {
        var places = new HashSet<string>(chosen.Parameters.Select(static p => p.Name), StringComparer.OrdinalIgnoreCase);
        places.UnionWith(PortTypeRules.PublicProperties(type).Where(static p => IsPublic(p.SetMethod)).Select(static p => p.Name));
        return PortTypeRules.SelfAndBases(type)
            .SelectMany(static t => t.GetMembers())
            .Where(static m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m is IPropertySymbol { IsIndexer: false } or IFieldSymbol { IsConst: false })
            .GroupBy(static m => m.Name, StringComparer.Ordinal)
            .Select(static g => g.First())
            .Where(m => !places.Contains(m.Name) && !string.Equals(m.Name, "EqualityContract", StringComparison.Ordinal) &&
                        !TypeRefHelper.HasGhostAttribute(m) && !TypeRefHelper.HasInvariantAttribute(m))
            .Select(m => WhyShown(m, chosen, compilation))
            .FirstOrDefault(static why => why is not null);
    }

    private static string? WhyShown(ISymbol member, IMethodSymbol chosen, Compilation compilation)
    {
        var isAuto = member is IPropertySymbol property && IsAuto(property);
        var held = member is IPropertySymbol computed && !isAuto ? HandedOut(computed, compilation) : null;
        var stored = member is IFieldSymbol || isAuto ? member : held;
        if (stored is null || IsFromAParameter(stored, chosen, compilation))
        {
            return null;
        }

        if (member.Locations.All(static l => !l.IsInSource) || !compilation.ContainsSyntaxTree(member.Locations[0].SourceTree!))
        {
            return $"`{member.ContainingType.Name}.{member.Name}` of a referenced assembly has no place in the raw form: declare a record of your own with the parts you need, and take that";
        }

        return Advice(member, held, compilation);
    }

    /// <summary>The code to write instead, which a port carries (decision 0003).</summary>
    private static string Advice(ISymbol member, IFieldSymbol? held, Compilation compilation)
    {
        var owner = member.ContainingType.Name;
        var parameter = char.ToLowerInvariant(member.Name[0]) + member.Name.Substring(1);
        if (held is not null)
        {
            return $"give the constructor a parameter `{parameter}` that it stores in `{owner}.{held.Name}`";
        }

        var type = PortTypeRules.Writable(member is IFieldSymbol field ? field.Type : ((IPropertySymbol)member).Type, compilation);
        var later = IsWrittenLater(member, compilation);
        if (member is IFieldSymbol)
        {
            return $"make `{owner}.{member.Name}` the property `public {type} {member.Name} {{ get; {(later ? "set" : "init")}; }}`";
        }

        if (later)
        {
            return $"give the constructor a parameter `{parameter}` that it stores in `{owner}.{member.Name}`";
        }

        var computed = ((IPropertySymbol)member).SetMethod is null ? $", or, if it is computed from others, `public {type} {member.Name} => ...;`" : string.Empty;
        return $"make `{owner}.{member.Name}` `public {type} {member.Name} {{ get; init; }}`, or give the constructor a parameter `{parameter}`{computed}";
    }

    // A referenced assembly shows no backing field, only that the compiler wrote the getter.
    private static bool IsAuto(IPropertySymbol property) =>
        property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property)) ||
        (property.GetMethod?.GetAttributes().Any(static a => string.Equals(
            Verifiable.Shared.CheckedCodeRules.FrameworkName(a.AttributeClass), "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal)) ?? false);

    /// <summary>The field a getter returns, itself or as a copy or view of the collection it holds, unless the getter fills it.</summary>
    private static IFieldSymbol? HandedOut(IPropertySymbol property, Compilation compilation)
    {
        foreach (var declaration in Declarations(property, compilation).OfType<PropertyDeclarationSyntax>())
        {
            var getter = declaration.AccessorList?.Accessors.FirstOrDefault(static a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
            SyntaxNode? body = declaration.ExpressionBody ?? (SyntaxNode?)getter;
            var returned = body?.DescendantNodes().OfType<ReturnStatementSyntax>().Select(static r => r.Expression).ToList() ?? [];
            returned.Add(declaration.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression);
            var field = returned.Select(e => e is null ? null : Held(e, compilation)).FirstOrDefault(static f => f is not null);
            if (field is not null && !Writes(body!, field, compilation))
            {
                return field;
            }
        }

        return null;
    }

    private static IFieldSymbol? Held(ExpressionSyntax value, Compilation compilation) => value switch
    {
        ParenthesizedExpressionSyntax inner => Held(inner.Expression, compilation),
        CastExpressionSyntax cast => Held(cast.Expression, compilation),
        PostfixUnaryExpressionSyntax sure => Held(sure.Operand, compilation),
        IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } =>
            Symbol(value, compilation) as IFieldSymbol is { IsConst: false, IsStatic: false } field ? field : null,
        _ => CopiedFrom(value).Select(source => Held(source, compilation)).FirstOrDefault(static f => f is { Type.SpecialType: not SpecialType.System_String } &&
            f.Type.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable)),
    };

    /// <summary>What a collection copy or view is made from: <c>x.ToList()</c>, <c>x.AsReadOnly()</c>, <c>new(x)</c>, <c>[.. x]</c>.</summary>
    private static IEnumerable<ExpressionSyntax> CopiedFrom(ExpressionSyntax value) => value switch
    {
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } invocation when IsCopyName(call.Name.Identifier.ValueText) =>
            invocation.ArgumentList.Arguments.Select(static a => a.Expression).Prepend(call.Expression),
        BaseObjectCreationExpressionSyntax { ArgumentList: { } passed } => passed.Arguments.Select(static a => a.Expression),
        CollectionExpressionSyntax collection => collection.Elements.OfType<SpreadElementSyntax>().Select(static s => s.Expression),
        _ => [],
    };

    private static bool IsCopyName(string name) =>
        (name.StartsWith("To", StringComparison.Ordinal) && !string.Equals(name, "ToString", StringComparison.Ordinal)) || name.StartsWith("As", StringComparison.Ordinal) || string.Equals(name, "CreateRange", StringComparison.Ordinal);

    /// <summary>Whether the chosen constructor or an initializer gives what is stored a value made from a constructor parameter.</summary>
    private static bool IsFromAParameter(ISymbol stored, IMethodSymbol chosen, Compilation compilation)
    {
        var assigned = Declarations(chosen, compilation).SelectMany(static d => d is ConstructorDeclarationSyntax c ? c.DescendantNodes().OfType<AssignmentExpressionSyntax>() : [])
            .Where(a => Writes(a, stored, compilation))
            .Select(static a => a.Right);
        var initial = Declarations(stored, compilation).Select(static d => d switch
        {
            VariableDeclaratorSyntax variable => variable.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value,
            _ => null,
        });
        return assigned.Concat(initial).Any(value => value is not null && value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(n => Symbol(n, compilation) is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } }));
    }

    private static bool IsWrittenLater(ISymbol member, Compilation compilation) =>
        member.ContainingType.DeclaringSyntaxReferences.Select(static r => r.GetSyntax())
            .SelectMany(static t => t.DescendantNodes(static n => n is not ConstructorDeclarationSyntax))
            .Any(n => Writes(n, member, compilation, deep: false));

    private static bool Writes(SyntaxNode node, ISymbol member, Compilation compilation, bool deep = true) =>
        (deep ? node.DescendantNodesAndSelf() : [node]).Select(static n => n switch
            {
                AssignmentExpressionSyntax { Parent: not InitializerExpressionSyntax } assignment => assignment.Left,
                PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } before => before.Operand,
                PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } after => after.Operand,
                ArgumentSyntax { RefKindKeyword.RawKind: not 0 } passed => passed.Expression,
                _ => null,
            })
            .Any(target => target is not null && target.DescendantNodesAndSelf().OfType<SimpleNameSyntax>()
                .Any(n => SymbolEqualityComparer.Default.Equals(Symbol(n, compilation)?.OriginalDefinition, member.OriginalDefinition)));

    // A referenced project has syntax too, in trees this compilation does not hold: it is never read.
    private static IEnumerable<SyntaxNode> Declarations(ISymbol symbol, Compilation compilation) =>
        symbol.DeclaringSyntaxReferences.Where(r => compilation.ContainsSyntaxTree(r.SyntaxTree)).Select(static r => r.GetSyntax());

    private static ISymbol? Symbol(SyntaxNode node, Compilation compilation) => ModelFor(compilation, node.SyntaxTree).GetSymbolInfo(node).Symbol;

    // Not GetSemanticModel where it is used: the analyzers compile this file too (RS1030).
    private static SemanticModel ModelFor(Compilation compilation, SyntaxTree tree) => compilation.GetSemanticModel(tree);

    private static bool IsPublic(IMethodSymbol? method) => method is { DeclaredAccessibility: Accessibility.Public };
}
