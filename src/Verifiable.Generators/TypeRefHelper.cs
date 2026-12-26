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

internal static class TypeRefHelper
{
    public const string ContractsNamespace = "Verifiable.Contracts";
    public const string TypeAliasAttributeMetadataName = "Verifiable.Contracts.TypeAliasAttribute`1";
    public const string RefinedAttributeMetadataName = "Verifiable.Contracts.RefinedAttribute`1";
    public const string InvariantAttributeMetadataName = "Verifiable.Contracts.InvariantAttribute";
    public const string NonDefaultAttributeMetadataName = "Verifiable.Contracts.NonDefaultAttribute";
    public const string InboundPortAttributeMetadataName = "Verifiable.Contracts.InboundPortAttribute";
    public const string GhostAttributeMetadataName = "Verifiable.Contracts.GhostAttribute";
    public const string VerifiableAttributeMetadataName = "Verifiable.Contracts.VerifiableAttribute";
    public const string UnverifiableAttributeMetadataName = "Verifiable.Contracts.UnverifiableAttribute";
    public const string PureAxiomAttributeMetadataName = "Verifiable.Contracts.PureAxiomAttribute";
    public const string CheckedArithmeticAttributeMetadataName = "Verifiable.Contracts.CheckedArithmeticAttribute";
    public const string UncheckedArithmeticAttributeMetadataName = "Verifiable.Contracts.UncheckedArithmeticAttribute";
    public const string MapToAttributeMetadataName = "Verifiable.Contracts.MapToAttribute";
    public const string ContractMetadataAttributeMetadataName = "Verifiable.Contracts.VerifiableContractMetadataAttribute";
    public const string GeneratedRegexAttributeMetadataName = "System.Text.RegularExpressions.GeneratedRegexAttribute";

    public static string ToGlobalTypeName(ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public static string EscapeStringLiteral(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        sb.Append('"');
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                // Other control chars, and U+0085, U+2028 and U+2029, which C# reads as line breaks: a raw one in a literal is
                // "Newline in constant" in the generated source (#201: a contract that pins "true\u0085").
                case var c when c < ' ' || c == '\u007F' || c == '\u0085' || c == '\u2028' || c == '\u2029':
                    sb.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default: sb.Append(ch); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    public static string GetNamespace(ISymbol symbol)
    {
        var ns = symbol.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? string.Empty : ns.ToDisplayString();
    }

    public static string SanitizeHintName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-' ? ch : '_');
        }
        return sb.ToString();
    }

    public static bool TryGetConstrainedUnderlyingType(ITypeSymbol type, out ITypeSymbol? underlyingType) =>
        TryGetConstrainedUnderlyingType(type, out underlyingType, out _);

    public static bool TryGetConstrainedUnderlyingType(ITypeSymbol type, out ITypeSymbol? underlyingType, out string? description)
    {
        if (type is INamedTypeSymbol named)
        {
            foreach (var attr in named.GetAttributes())
            {
                if (attr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } attrClass)
                {
                    var defName = Verifiable.Shared.CheckedCodeRules.ContractsName(attrClass.ConstructedFrom);
                    if (defName is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>")
                    {
                        underlyingType = attrClass.TypeArguments[0];
                        description = attr.ConstructorArguments.Length >= 1
                            ? attr.ConstructorArguments[0].Value as string
                            : null;
                        return true;
                    }
                }
            }
        }

        underlyingType = null;
        description = null;
        return false;
    }

    public static bool TryFindIsValidMethod(
        INamedTypeSymbol type,
        ITypeSymbol underlyingType,
        out IMethodSymbol? method,
        out ExpressionSyntax? bodyExpression,
        out string? parameterName,
        out bool acceptsNullableParam)
    {
        foreach (var m in type.GetMembers("IsValid").OfType<IMethodSymbol>())
        {
            if (m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, underlyingType))
            {
                method = m;
                parameterName = m.Parameters[0].Name;
                acceptsNullableParam = m.Parameters[0].NullableAnnotation == NullableAnnotation.Annotated;
                bodyExpression = TryExtractMethodBodyExpression(m);
                return bodyExpression is not null;
            }
        }

        method = null;
        bodyExpression = null;
        parameterName = null;
        acceptsNullableParam = false;
        return false;
    }

    private static ExpressionSyntax? TryExtractMethodBodyExpression(IMethodSymbol method)
    {
        foreach (var synRef in method.DeclaringSyntaxReferences)
        {
            if (synRef.GetSyntax() is MethodDeclarationSyntax md)
            {
                if (md.ExpressionBody is not null)
                {
                    return md.ExpressionBody.Expression;
                }

                if (md.Body is { Statements.Count: 1 } body &&
                    body.Statements[0] is ReturnStatementSyntax ret &&
                    ret.Expression is not null)
                {
                    return ret.Expression;
                }
            }
        }

        return null;
    }

    public static IReadOnlyList<(string Name, bool IsMethod, string? Description)> GetInvariantMembers(INamedTypeSymbol type)
    {
        var result = new List<(string Name, bool IsMethod, string? Description)>();
        var stack = new Stack<INamedTypeSymbol>();
        for (var cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType; cur = cur.BaseType)
        {
            stack.Push(cur);
        }

        while (stack.Count > 0)
        {
            var t = stack.Pop();
            foreach (var m in t.GetMembers().OfType<IMethodSymbol>())
            {
                if (!m.IsStatic &&
                    m.MethodKind == MethodKind.Ordinary &&
                    m.Parameters.Length == 0 &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    TryGetInvariantDescription(m, out var description))
                {
                    result.Add((m.Name, true, description));
                }
            }

            foreach (var p in t.GetMembers().OfType<IPropertySymbol>())
            {
                if (!p.IsStatic &&
                    !p.IsIndexer &&
                    p.Type.SpecialType == SpecialType.System_Boolean &&
                    TryGetInvariantDescription(p, out var description))
                {
                    result.Add((p.Name, false, description));
                }
            }
        }

        return result;
    }

    public static IReadOnlyList<(ExpressionSyntax Condition, string? Because)> GetLeadingSpecRequiresExpressions(IMethodSymbol method)
    {
        var result = new List<(ExpressionSyntax Condition, string? Because)>();
        foreach (var synRef in method.DeclaringSyntaxReferences)
        {
            if (synRef.GetSyntax() is MethodDeclarationSyntax md)
            {
                foreach (var inv in LeadingContractBlock.GetLeadingSpecCalls(md, c => TryMatchSpecMethodName(c.Expression, out _)))
                {
                    TryMatchSpecMethodName(inv.Expression, out var specMethodName);

                    if (specMethodName is "Requires" or "RequiresWhen")
                    {
                        var isWhen = specMethodName == "RequiresWhen";
                        var first = SpecCallArguments.Get(inv, specMethodName!, 0);
                        var second = isWhen ? SpecCallArguments.Get(inv, specMethodName!, 1) : null;
                        if (first is null || (isWhen && second is null))
                        {
                            continue;
                        }

                        var because = SpecCallArguments.Get(inv, specMethodName!, SpecCallArguments.BecauseOrdinal(specMethodName!))
                            is LiteralExpressionSyntax lit && lit.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression)
                            ? lit.Token.Value as string
                            : null;
                        if (!isWhen)
                        {
                            result.Add((first, because));
                        }
                        else
                        {
                            var combined = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression($"(!({first}) || ({second}))");
                            result.Add((combined, because));
                        }
                    }
                }
            }
        }

        return result;
    }

    private static bool TryGetInvariantDescription(ISymbol symbol, out string? description)
    {
        var attr = symbol.GetAttributes().FirstOrDefault(a =>
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), InvariantAttributeMetadataName, StringComparison.Ordinal));
        description = attr is { ConstructorArguments.Length: >= 1 } ? attr.ConstructorArguments[0].Value as string : null;
        return attr is not null;
    }

    // By syntax (#250): the inbound-port gates this feeds only add run-time checks before the call.
    private static bool TryMatchSpecMethodName(ExpressionSyntax expr, out string methodName)
    {
        methodName = string.Empty;
        if (expr is MemberAccessExpressionSyntax ma)
        {
            var rawName = ma.Name.Identifier.ValueText;
            var isSpecReceiver = ma.Expression is IdentifierNameSyntax { Identifier.ValueText: "Spec" }
                || (ma.Expression is MemberAccessExpressionSyntax recMa && recMa.Name.Identifier.ValueText == "Spec");
            if (isSpecReceiver)
            {
                methodName = rawName;
                return true;
            }
        }
        return false;
    }

    public static bool HasInvariantAttribute(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), InvariantAttributeMetadataName, StringComparison.Ordinal));

    public static bool HasGhostAttribute(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), GhostAttributeMetadataName, StringComparison.Ordinal));

    public static bool HasNonDefaultAttribute(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), NonDefaultAttributeMetadataName, StringComparison.Ordinal));

    /// <summary>How an <c>[InboundPort]</c> port carries a .NET type it knows by name.</summary>
    internal enum WireKind
    {
        Scalar,
        Memory,
        Collection,
        Dictionary,
        Parts,
    }

    /// <summary>A row of <see cref="WireTypes"/>: how the type is carried, and for <see cref="WireKind.Parts"/> the members
    /// that are its raw form, in the order its constructor takes them.</summary>
    internal sealed class Wire(WireKind kind, params string[] parts)
    {
        public WireKind Kind { get; } = kind;

        public ImmutableArray<string> Parts { get; } = ImmutableArray.Create(parts);
    }

    /// <summary>
    /// The .NET types a port carries, besides the primitives, <see langword="string"/> and enums. Any other .NET type is
    /// refused (VER210): a gate built from its constructor would lose what the type holds. That a row keeps all of its
    /// type's value is shown by its round-trip test, not by its name.
    /// </summary>
    internal static readonly ImmutableDictionary<string, Wire> WireTypes = new Dictionary<string, Wire>(StringComparer.Ordinal)
    {
        ["System.Guid"] = new(WireKind.Scalar),
        ["System.DateTimeOffset"] = new(WireKind.Scalar),
        ["System.DateOnly"] = new(WireKind.Scalar),
        ["System.TimeOnly"] = new(WireKind.Scalar),
        ["System.TimeSpan"] = new(WireKind.Scalar),
        ["System.Half"] = new(WireKind.Scalar),
        ["System.Int128"] = new(WireKind.Scalar),
        ["System.UInt128"] = new(WireKind.Scalar),
        ["System.ReadOnlyMemory<T>"] = new(WireKind.Memory),
        ["System.Collections.Immutable.ImmutableList<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableArray<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableHashSet<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableSortedSet<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableStack<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableQueue<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.IImmutableList<T>"] = new(WireKind.Collection),
        ["System.Collections.Generic.IReadOnlyList<T>"] = new(WireKind.Collection),
        ["System.Collections.Immutable.ImmutableDictionary<TKey, TValue>"] = new(WireKind.Dictionary),
        ["System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>"] = new(WireKind.Dictionary),
        ["System.Index"] = new(WireKind.Parts, "Value", "IsFromEnd"),
        ["System.Range"] = new(WireKind.Parts, "Start", "End"),
        ["System.Text.Rune"] = new(WireKind.Parts, "Value"),
        ["System.Numerics.Complex"] = new(WireKind.Parts, "Real", "Imaginary"),
        ["System.Numerics.Vector2"] = new(WireKind.Parts, "X", "Y"),
        ["System.Drawing.Point"] = new(WireKind.Parts, "X", "Y"),
        ["System.Drawing.Size"] = new(WireKind.Parts, "Width", "Height"),
        ["System.Collections.Generic.KeyValuePair<TKey, TValue>"] = new(WireKind.Parts, "Key", "Value"),
        ["System.Tuple<T1>"] = new(WireKind.Parts, "Item1"),
        ["System.Tuple<T1, T2>"] = new(WireKind.Parts, "Item1", "Item2"),
        ["System.Tuple<T1, T2, T3>"] = new(WireKind.Parts, "Item1", "Item2", "Item3"),
        ["System.Tuple<T1, T2, T3, T4>"] = new(WireKind.Parts, "Item1", "Item2", "Item3", "Item4"),
        ["System.Tuple<T1, T2, T3, T4, T5>"] = new(WireKind.Parts, "Item1", "Item2", "Item3", "Item4", "Item5"),
        ["System.Tuple<T1, T2, T3, T4, T5, T6>"] = new(WireKind.Parts, "Item1", "Item2", "Item3", "Item4", "Item5", "Item6"),
        ["System.Tuple<T1, T2, T3, T4, T5, T6, T7>"] = new(WireKind.Parts, "Item1", "Item2", "Item3", "Item4", "Item5", "Item6", "Item7"),
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>The row of <see cref="WireTypes"/> for the .NET type <paramref name="type"/>, or null when it has none.</summary>
    internal static Wire? WireOf(ITypeSymbol type) =>
        // Only .NET's own types (#250): any assembly may declare a type of one of these names.
        WireTypes.TryGetValue(Verifiable.Shared.CheckedCodeRules.FrameworkName(type), out var wire) ? wire : null;

    internal static WireKind? WireKindOf(ITypeSymbol type) => WireOf(type)?.Kind;

    /// <summary>The name of a type as generated code writes it: its type arguments keep their nullable modifiers.</summary>
    public static string ToAnnotatedName(ITypeSymbol type) =>
        type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

    public static bool IsImmutableCollection(
        ITypeSymbol type,
        out string kind,
        out ITypeSymbol? elemOrKeyType,
        out ITypeSymbol? valueType)
    {
        if (type is INamedTypeSymbol named && WireKindOf(named) is WireKind.Collection or WireKind.Dictionary)
        {
            kind = named.Name;
            elemOrKeyType = named.TypeArguments[0];
            valueType = named.TypeArguments.Length == 2 ? named.TypeArguments[1] : null;
            return true;
        }

        kind = string.Empty;
        elemOrKeyType = null;
        valueType = null;
        return false;
    }

    public static bool IsReadOnlyMemory(ITypeSymbol type, out ITypeSymbol? elementType)
    {
        if (type is INamedTypeSymbol named && WireKindOf(named) == WireKind.Memory)
        {
            elementType = named.TypeArguments[0];
            return true;
        }

        elementType = null;
        return false;
    }

    public static bool TryGetClosedUnionCases(
        INamedTypeSymbol type,
        out System.Collections.Immutable.ImmutableArray<INamedTypeSymbol> cases)
    {
        if (type.IsRecord && type.IsAbstract && !type.IsGenericType)
        {
            var builder = System.Collections.Immutable.ImmutableArray.CreateBuilder<INamedTypeSymbol>();
            foreach (var nested in type.GetTypeMembers())
            {
                if (nested.IsRecord &&
                    nested.IsSealed &&
                    !nested.IsAbstract &&
                    !nested.IsGenericType &&
                    SymbolEqualityComparer.Default.Equals(nested.BaseType, type) &&
                    nested.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
                {
                    builder.Add(nested);
                }
            }

            if (builder.Count > 0)
            {
                cases = builder.ToImmutable();
                return true;
            }
        }

        cases = System.Collections.Immutable.ImmutableArray<INamedTypeSymbol>.Empty;
        return false;
    }

    public static bool IsScalarOrKnownBclType(ITypeSymbol type) =>
        type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_UIntPtr or SpecialType.System_DateTime
        || type.TypeKind == TypeKind.Enum
        || WireKindOf(type) == WireKind.Scalar;

    public static IReadOnlyList<string> CollectUsings(SyntaxTree? tree)
    {
        var list = new List<string>();
        if (tree?.GetRoot() is CompilationUnitSyntax cu)
        {
            foreach (var u in cu.Usings)
            {
                if (u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null)
                {
                    var ns = u.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(ns))
                    {
                        list.Add(ns);
                    }
                }
            }
        }
        return list.Distinct(StringComparer.Ordinal).ToList();
    }
}
