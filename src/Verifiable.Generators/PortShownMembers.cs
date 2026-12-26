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
        var held = member is IPropertySymbol computed && !isAuto ? HandedOut(computed, chosen, compilation) : null;
        var stored = member is IFieldSymbol || isAuto ? member : held;
        if (stored is null || (held is null && IsFromAParameter(stored, chosen, compilation)))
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
        var nodes = member.ContainingType.DeclaringSyntaxReferences.SelectMany(static r => r.GetSyntax().DescendantNodes()).Where(n => Writes(n, member, compilation, deep: false)).ToList();
        var later = nodes.Exists(static n => n.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is null);

        // A constructor that assigns it, or a method that hands it on by reference, needs the member it has.
        if (nodes.Exists(static n => n is ArgumentSyntax || n.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is not null) || (later && member is IPropertySymbol))
        {
            return $"give the constructor a parameter `{parameter}` that it stores in `{owner}.{member.Name}`";
        }

        if (member is IFieldSymbol)
        {
            return $"make `{owner}.{member.Name}` the property `public {type} {member.Name} {{ get; {(later ? "set" : "init")}; }}`";
        }

        var computed = ((IPropertySymbol)member).SetMethod is null ? $", or, if it is computed from others, `public {type} {member.Name} => ...;`" : string.Empty;
        return $"make `{owner}.{member.Name}` `public {type} {member.Name} {{ get; init; }}`, or give the constructor a parameter `{parameter}`{computed}";
    }

    // A referenced assembly shows no backing field, only that the compiler wrote the getter.
    private static bool IsAuto(IPropertySymbol property) =>
        property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property)) ||
        (property.GetMethod?.GetAttributes().Any(static a => string.Equals(
            Verifiable.Shared.CheckedCodeRules.FrameworkName(a.AttributeClass), "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal)) ?? false);

    /// <summary>
    /// A field the getter shows and no constructor parameter makes: one it returns, or, for a collection, any collection
    /// field it reads. A field it fills from another member is a cache.
    /// </summary>
    private static IFieldSymbol? HandedOut(IPropertySymbol property, IMethodSymbol chosen, Compilation compilation)
    {
        foreach (var declaration in Declarations(property, compilation).OfType<PropertyDeclarationSyntax>())
        {
            var getter = declaration.AccessorList?.Accessors.FirstOrDefault(static a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
            SyntaxNode body = declaration.ExpressionBody ?? (SyntaxNode)getter!;
            var returned = body.DescendantNodes().OfType<ReturnStatementSyntax>().Select(static r => r.Expression).ToList();
            returned.Add(declaration.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression);
            var read = IsCollection(property.Type)
                ? body.DescendantNodes().OfType<SimpleNameSyntax>().Select(n => Symbol(n, compilation) as IFieldSymbol).Where(static f => f is not null && IsCollection(f.Type))
                : [];
            var shown = read.Concat(returned.Select(e => e is null ? null : Held(e, compilation))).FirstOrDefault(f =>
                f is { IsStatic: false, IsConst: false } && PortTypeRules.SelfAndBases(property.ContainingType).Contains(f.ContainingType, SymbolEqualityComparer.Default) &&
                !IsCache(body, f, compilation) && !IsFromAParameter(f, chosen, compilation));
            if (shown is not null)
            {
                return shown;
            }
        }

        return null;
    }

    private static IFieldSymbol? Held(ExpressionSyntax value, Compilation compilation) => value switch
    {
        ParenthesizedExpressionSyntax inner => Held(inner.Expression, compilation),
        CastExpressionSyntax cast => Held(cast.Expression, compilation),
        PostfixUnaryExpressionSyntax sure => Held(sure.Operand, compilation),
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } or => Held(or.Left, compilation),
        AssignmentExpressionSyntax filled => Held(filled.Left, compilation),
        IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } => Symbol(value, compilation) as IFieldSymbol,
        _ => null,
    };

    private static bool IsCollection(ITypeSymbol type) =>
        type.SpecialType != SpecialType.System_String &&
        (type.SpecialType == SpecialType.System_Collections_IEnumerable || type.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable));

    /// <summary>Whether what the getter writes into the field is read from another member of the object.</summary>
    private static bool IsCache(SyntaxNode body, IFieldSymbol field, Compilation compilation) =>
        body.DescendantNodesAndSelf().Where(n => Writes(n, field, compilation, deep: false))
            .Select(static n => n is AssignmentExpressionSyntax assignment ? (SyntaxNode)assignment.Right : n.Parent!)
            .SelectMany(static value => value.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            .Any(n => Symbol(n, compilation) is { IsStatic: false, Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Method } other &&
                      !SymbolEqualityComparer.Default.Equals(other, field) &&
                      PortTypeRules.SelfAndBases(field.ContainingType).Contains(other.ContainingType, SymbolEqualityComparer.Default));

    /// <summary>
    /// Whether what is stored is given a value made from a parameter of the chosen constructor: by an initializer, or by
    /// that constructor or one it calls, which the parameter reaches through the arguments.
    /// </summary>
    private static bool IsFromAParameter(ISymbol stored, IMethodSymbol chosen, Compilation compilation)
    {
        var inputs = new List<ISymbol>(chosen.Parameters.Select(static p => p.OriginalDefinition));
        var values = Declarations(stored, compilation).Select(static d => d switch
        {
            VariableDeclaratorSyntax variable => variable.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value,
            _ => null,
        }).ToList();
        var constructor = chosen;
        var called = new List<IMethodSymbol>();
        while (constructor is not null && !called.Contains(constructor, SymbolEqualityComparer.Default))
        {
            called.Add(constructor);
            var (call, passed) = Read(constructor, stored, values, compilation);
            constructor = call is null ? null : Symbol(call, compilation) as IMethodSymbol;
            if (constructor is not null)
            {
                inputs.AddRange(Reached(constructor, passed!, inputs, compilation));
            }
        }

        return values.Exists(value => value is not null && Mentions(value, inputs, compilation));
    }

    /// <summary>Notes what the constructor assigns to what is stored, and gives the constructor it calls.</summary>
    private static (SyntaxNode? Call, ArgumentListSyntax? Passed) Read(IMethodSymbol constructor, ISymbol stored, List<ExpressionSyntax?> values, Compilation compilation)
    {
        foreach (var declaration in Declarations(constructor, compilation))
        {
            if (declaration is ConstructorDeclarationSyntax written)
            {
                values.AddRange(written.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => Writes(a, stored, compilation)).Select(static a => a.Right));
                return (written.Initializer, written.Initializer?.ArgumentList);
            }

            if (declaration is TypeDeclarationSyntax primary)
            {
                var basis = primary.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault();
                return (basis, basis?.ArgumentList);
            }
        }

        return (null, null);
    }

    /// <summary>The parameters of a called constructor whose arguments mention an input.</summary>
    private static List<ISymbol> Reached(IMethodSymbol called, ArgumentListSyntax passed, List<ISymbol> inputs, Compilation compilation) =>
        called.Parameters
            .Where((p, i) => passed.Arguments
                .Where((a, j) => a.NameColon is { } named ? string.Equals(named.Name.Identifier.ValueText, p.Name, StringComparison.Ordinal) : i == j)
                .Any(a => Mentions(a.Expression, inputs, compilation)))
            .Select(static p => (ISymbol)p.OriginalDefinition)
            .ToList();

    private static bool Mentions(ExpressionSyntax value, List<ISymbol> inputs, Compilation compilation) =>
        value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(n => Symbol(n, compilation) is IParameterSymbol parameter && inputs.Contains(parameter.OriginalDefinition, SymbolEqualityComparer.Default));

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
