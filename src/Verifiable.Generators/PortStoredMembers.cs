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
/// Where each value a type stores comes from, when a gate builds it. A stored member is carried when the raw form sets it
/// (SET), when the constructor the gate calls puts a parameter in it (STORED), or when nothing can give it a value of its
/// own (FIXED). Members are told apart by their declaration, never by their name.
/// </summary>
internal sealed class PortStoredMembers
{
    private readonly Compilation _compilation;
    private readonly HashSet<ISymbol> _chain = NoSymbols();
    private readonly HashSet<ISymbol> _inputs = NoSymbols();
    private readonly HashSet<ISymbol> _stored = NoSymbols();
    private readonly HashSet<ISymbol> _overwritten = NoSymbols();

    private PortStoredMembers(Compilation compilation) => _compilation = compilation;

    private static HashSet<ISymbol> NoSymbols()
    {
        var symbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        return symbols;
    }

    /// <summary>What to write for the first stored member of <paramref name="type"/> that is not carried, or null.</summary>
    public static string? WhyLeftOut(INamedTypeSymbol type, IMethodSymbol chosen, Compilation compilation)
    {
        var values = new PortStoredMembers(compilation);
        values.Follow(chosen, chosen.Parameters);
        var parameters = new HashSet<string>(chosen.Parameters.Select(static p => p.Name), StringComparer.OrdinalIgnoreCase);
        var set = new HashSet<ISymbol>(
            PortTypeRules.PublicProperties(type).Where(p => IsPublic(p.SetMethod) && !IsGhost(p) && !TypeRefHelper.HasInvariantAttribute(p) && !parameters.Contains(p.Name)),
            SymbolEqualityComparer.Default);
        var types = PortTypeRules.SelfAndBases(type).ToList();
        var elsewhere = values.WrittenOutsideTheChain(types);
        foreach (var declaring in types)
        {
            var inSource = declaring.Locations.Any(static l => l.IsInSource);
            foreach (var (member, memberType, field) in StoredIn(declaring, inSource).Where(s => !set.Contains(s.Member)))
            {
                var carried = inSource
                    ? values.IsStored(member) || IsFixed(member, field, elsewhere)
                    : IsPassedByName(chosen, member, memberType);
                if (!carried)
                {
                    return inSource
                        ? Advice(type, member, memberType, compilation)
                        : $"`{declaring.Name}.{member.Name}` of a referenced assembly cannot be seen to be filled: declare a record of your own with the parts you need, and take that";
                }
            }
        }

        return null;
    }

    /// <summary>The fields of a type in source; of a referenced one, what it shows: public fields and auto-properties.</summary>
    private static IEnumerable<(ISymbol Member, ITypeSymbol Type, IFieldSymbol? Field)> StoredIn(INamedTypeSymbol type, bool inSource)
    {
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(static f => !f.IsStatic && !f.IsConst))
        {
            var member = field.AssociatedSymbol as IPropertySymbol ?? (ISymbol)field;
            if (!IsGhost(member))
            {
                yield return (member, field.Type, field);
            }
        }

        foreach (var property in type.GetMembers().OfType<IPropertySymbol>().Where(p => !inSource && !p.IsStatic && IsAuto(p) && !IsGhost(p)))
        {
            yield return (property, property.Type, null);
        }
    }

    private bool IsStored(ISymbol member)
    {
        if (_stored.Contains(member.OriginalDefinition))
        {
            return !_overwritten.Contains(member.OriginalDefinition);
        }

        // A positional record property, and the field behind a captured primary-constructor parameter `<name>P`.
        return member is IPropertySymbol
            ? member.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ParameterSyntax p && _inputs.Contains(Model(p).GetDeclaredSymbol(p)!))
            : CapturedName(member) is { } captured && _inputs.Any(p => string.Equals(p.Name, captured, StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(p.ContainingType, member.ContainingType.OriginalDefinition));
    }

    private static string? CapturedName(ISymbol member) =>
        member.Name.StartsWith("<", StringComparison.Ordinal) && member.Name.EndsWith(">P", StringComparison.Ordinal)
            ? member.Name.Substring(1, member.Name.Length - 3)
            : null;

    // A referenced assembly has no constructor bodies to read: a parameter of the same name and type stands for the value.
    private static bool IsPassedByName(IMethodSymbol chosen, ISymbol member, ITypeSymbol type) =>
        chosen.Parameters.Any(p => string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase) && SymbolEqualityComparer.Default.Equals(p.Type, type));

    private static bool IsFixed(ISymbol member, IFieldSymbol? field, HashSet<ISymbol> elsewhere) =>
        field is { IsReadOnly: true } && !elsewhere.Contains(member.OriginalDefinition) && !CanBeReached(member, field) && IsListed(field.Type);

    // A public field, or a property with a set or init that the raw form cannot call, is state the outside may give a value.
    private static bool CanBeReached(ISymbol member, IFieldSymbol field) => member is IPropertySymbol property
        ? property.SetMethod is { } setter && !IsPublic(setter)
        : field.DeclaredAccessibility == Accessibility.Public;

    // The closed list of types that hold nothing to change.
    private static bool IsListed(ITypeSymbol type) =>
        type is INamedTypeSymbol named && (IsSingleValue(named) || (IsContainer(named) && named.TypeArguments.All(IsListed)));

    private static bool IsSingleValue(INamedTypeSymbol type) =>
        TypeRefHelper.IsScalarOrKnownBclType(type) || TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _);

    private static bool IsContainer(INamedTypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T || TypeRefHelper.WireKindOf(type) is not null;

    /// <summary>Walks the constructor and the ones it calls, noting where each parameter of the first one goes.</summary>
    private void Follow(IMethodSymbol constructor, IEnumerable<IParameterSymbol> inputs)
    {
        _inputs.UnionWith(inputs.Select(static p => (ISymbol)p.OriginalDefinition));
        if (!_chain.Add(constructor.OriginalDefinition))
        {
            return;
        }

        var syntax = constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        ArgumentListSyntax? passed = null;
        SyntaxNode? call = null;
        if (syntax is ConstructorDeclarationSyntax declared)
        {
            call = declared.Initializer;
            passed = declared.Initializer?.ArgumentList;
            foreach (var assignment in declared.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                Note(assignment.Left, assignment.Right);
            }
        }
        else if (syntax is TypeDeclarationSyntax primary)
        {
            NoteInitializers(constructor.ContainingType);
            var basis = primary.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault();
            call = basis;
            passed = basis?.ArgumentList;
        }

        var next = call is null
            ? constructor.ContainingType.BaseType?.InstanceConstructors.FirstOrDefault(static c => c.Parameters.IsEmpty)
            : Model(call).GetSymbolInfo(call).Symbol as IMethodSymbol;
        if (next is not null)
        {
            var arguments = passed?.Arguments.ToList() ?? [];
            Follow(next, next.Parameters.Where((p, i) => arguments.Where((a, j) => a.NameColon is { } n ? string.Equals(n.Name.Identifier.ValueText, p.Name, StringComparison.Ordinal) : i == j).Any(a => IsInput(a.Expression))).ToList());
        }
    }

    private void NoteInitializers(INamedTypeSymbol type)
    {
        foreach (var node in type.DeclaringSyntaxReferences.SelectMany(static r => ((TypeDeclarationSyntax)r.GetSyntax()).Members))
        {
            var values = node is PropertyDeclarationSyntax { Initializer: { } initial }
                ? [((SyntaxNode)node, initial.Value)]
                : (node as FieldDeclarationSyntax)?.Declaration.Variables.Where(static v => v.Initializer is not null)
                    .Select(static v => ((SyntaxNode)v, v.Initializer!.Value)).ToArray() ?? [];
            foreach (var (target, value) in values)
            {
                Add(Model(target).GetDeclaredSymbol(target), value);
            }
        }
    }

    private void Note(ExpressionSyntax target, ExpressionSyntax value)
    {
        if (target is TupleExpressionSyntax left && value is TupleExpressionSyntax right)
        {
            foreach (var (one, other) in left.Arguments.Zip(right.Arguments, static (l, r) => (l.Expression, r.Expression)))
            {
                Note(one, other);
            }
        }
        else if (target is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax })
        {
            Add(Model(target).GetSymbolInfo(target).Symbol, value);
        }
    }

    private void Add(ISymbol? member, ExpressionSyntax value)
    {
        if (member is IFieldSymbol or IPropertySymbol)
        {
            (IsInput(value) ? _stored : _overwritten).Add(member.OriginalDefinition);
        }
    }

    /// <summary>Whether the value is a parameter as it came, up to brackets, casts, <c>!</c> and <c>??</c>.</summary>
    private bool IsInput(ExpressionSyntax value) => value switch
    {
        ParenthesizedExpressionSyntax inner => IsInput(inner.Expression),
        CastExpressionSyntax cast => IsInput(cast.Expression),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } sure => IsInput(sure.Operand),
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } or => IsInput(or.Left),
        _ => Model(value).GetSymbolInfo(value).Symbol is IParameterSymbol parameter && _inputs.Contains(parameter),
    };

    private HashSet<ISymbol> WrittenOutsideTheChain(IEnumerable<INamedTypeSymbol> types)
    {
        var bodies = types.SelectMany(static t => t.InstanceConstructors)
            .Where(c => !_chain.Contains(c.OriginalDefinition))
            .SelectMany(static c => c.DeclaringSyntaxReferences)
            .Select(static r => r.GetSyntax())
            .OfType<ConstructorDeclarationSyntax>();
        var targets = bodies.SelectMany(static b => b.DescendantNodes()).SelectMany(static n => n switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left.DescendantNodesAndSelf(),
            ArgumentSyntax { RefKindKeyword.RawKind: not 0 } passed => passed.Expression.DescendantNodesAndSelf(),
            _ => [],
        });
        return new HashSet<ISymbol>(
            targets.OfType<SimpleNameSyntax>().Select(n => Model(n).GetSymbolInfo(n).Symbol?.OriginalDefinition!).Where(static s => s is not null),
            SymbolEqualityComparer.Default);
    }

    /// <summary>The code to write instead, which a port carries (decision 0003).</summary>
    private static string Advice(INamedTypeSymbol type, ISymbol member, ITypeSymbol memberType, Compilation compilation)
    {
        if (CapturedName(member) is { } captured)
        {
            return $"pass `{captured}` on unchanged from the constructor of `{type.Name}` with the most parameters";
        }

        var written = PortTypeRules.Writable(memberType, compilation);
        var owner = $"`{member.ContainingType.Name}.{member.Name}`";
        var bare = member.Name.StartsWith("m_", StringComparison.Ordinal) ? member.Name.Substring(2) : member.Name.TrimStart('_');
        var property = char.ToUpperInvariant(bare[0]) + bare.Substring(1);
        if (member is IFieldSymbol && PortTypeRules.SelfAndBases(type).SelectMany(t => t.GetMembers(property)).Any(other => !SymbolEqualityComparer.Default.Equals(other, member)))
        {
            return $"give the constructor a parameter of type `{written}` and store it in {owner}";
        }

        return member is IPropertySymbol { SetMethod: null }
            ? $"make {owner} computed when read, `public {written} {property} => ...;`, or take it in the constructor"
            : $"make {owner} the property `public {written} {property} {{ get; init; }}`, or take it in the constructor";
    }

    private static bool IsAuto(IPropertySymbol property) =>
        property.DeclaredAccessibility == Accessibility.Public &&
        property.GetMethod is { } getter &&
        getter.GetAttributes().Any(static a => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(a.AttributeClass), "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal));

    private static bool IsPublic(IMethodSymbol? method) => method is { DeclaredAccessibility: Accessibility.Public };

    private static bool IsGhost(ISymbol member) => TypeRefHelper.HasGhostAttribute(member);

    // Not GetSemanticModel where it is used: the analyzers compile this file too (RS1030).
    private SemanticModel Model(SyntaxNode node) => ModelFor(_compilation, node.SyntaxTree);

    private static SemanticModel ModelFor(Compilation compilation, SyntaxTree tree) => compilation.GetSemanticModel(tree);
}
