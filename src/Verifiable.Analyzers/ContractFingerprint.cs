using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The contract of one member in canonical form, and its hash. The contract lock (<c>verifiable.lock.json</c>) stores
/// this hash; the <c>ContractLockAnalyzer</c> (VER405-VER407) and <c>verifiable-query lock</c> both compute it here, so a
/// lock the CLI writes is the lock the build accepts.
/// </summary>
/// <remarks>
/// The canonical text is built from syntax only (no semantic model), with every comment and all whitespace removed and
/// the tokens re-spaced by <c>NormalizeWhitespace</c>. Reformatting never changes it; any token change does.
/// <list type="bullet">
/// <item>A method, constructor or operator: its return type, type parameters and constraints, parameter list (names, types, defaults),
/// every <c>Spec.*</c> call in its leading contract block (in source order, including the <c>because</c> and <c>clause</c> arguments),
/// and its <c>[TypeAlias]</c>, <c>[Refined]</c> and <c>[Invariant]</c> attributes. A method marked <c>[Invariant]</c> also contributes its body,
/// because there the body is the predicate.</item>
/// <item>A property: its type, and the leading contract block and kind of each accessor.</item>
/// <item>A type: its <c>[TypeAlias]</c>, <c>[Refined]</c> and <c>[Invariant]</c> attributes, the <c>IsValid</c> methods of an alias or refinement, and
/// the members marked <c>[Invariant]</c>, taken across all parts of a partial type.</item>
/// </list>
/// To this syntax <see cref="ContractDependencies"/> adds what the contract's meaning depends on elsewhere, read through the
/// compilation: the attributes that change how the member is checked (<c>[PureAxiom]</c>, <c>[Unverifiable]</c>,
/// <c>[AnyValidResult]</c>, arithmetic and scope attributes, also on containing types and the assembly), and, followed
/// transitively, the helpers the contract calls (their contracts, and the bodies the prover expands), the constants and
/// enum members it reads, and <c>static readonly</c> initializers.
/// Loop invariants, termination measures and everything else in the body stay free for whoever writes the body.
/// </remarks>
internal sealed class ContractFingerprint
{
    private static readonly string[] ConstraintAttributeNames = ["TypeAlias", "Refined", "Invariant", "Clause"];

    private ContractFingerprint(string canonical, IReadOnlyList<string> clauses, Location location, bool hasContract)
    {
        Canonical = canonical;
        Clauses = clauses;
        Location = location;
        HasContract = hasContract;
        Hash = "sha256:" + Sha256Hex(canonical);
    }

    /// <summary>The canonical text that is hashed.</summary>
    public string Canonical { get; }

    /// <summary><c>sha256:</c> followed by the lowercase hex SHA-256 of the UTF-8 bytes of <see cref="Canonical"/>.</summary>
    public string Hash { get; }

    /// <summary>The distinct constant clause IDs the contracts name, sorted.</summary>
    public IReadOnlyList<string> Clauses { get; }

    /// <summary>The contract block (or the first constraint attribute, or the member's name when it has no contract).</summary>
    public Location Location { get; }

    /// <summary>True if the member has any contract worth locking.</summary>
    public bool HasContract { get; }

    /// <summary>
    /// The documentation comment ID used as the lock key, or <see langword="null"/> for a symbol that cannot be locked
    /// (anything but a method, constructor, operator, property or type).
    /// </summary>
    public static string? SymbolId(ISymbol symbol)
    {
        if (!IsLockable(symbol))
        {
            return null;
        }
        return symbol.GetDocumentationCommentId();
    }

    /// <summary>True for the kinds of symbol the lock covers.</summary>
    public static bool IsLockable(ISymbol symbol) => symbol switch
    {
        IMethodSymbol m => m.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.UserDefinedOperator
            or MethodKind.Conversion or MethodKind.StaticConstructor,
        IPropertySymbol p => !p.IsIndexer,
        INamedTypeSymbol t => t.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum,
        _ => false,
    };

    /// <summary>
    /// Reads the contract of <paramref name="symbol"/>, or <see langword="null"/> if it cannot be locked or has no source.
    /// <paramref name="compilation"/> resolves the helpers, constants and attributes the contract depends on.
    /// </summary>
    public static ContractFingerprint? Compute(ISymbol symbol, Compilation compilation)
    {
        if (!IsLockable(symbol))
        {
            return null;
        }

        Syntactic? own;
        switch (symbol)
        {
            case IMethodSymbol m:
            {
                var impl = m.PartialImplementationPart ?? m;
                var decl = impl.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
                own = decl is null ? null : FromMethod(decl);
                break;
            }
            case IPropertySymbol p:
            {
                var decl = p.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<PropertyDeclarationSyntax>().FirstOrDefault();
                own = decl is null ? null : FromProperty(decl);
                break;
            }
            case INamedTypeSymbol t:
            {
                var decls = t.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<BaseTypeDeclarationSyntax>().ToList();
                own = decls.Count == 0 ? null : FromType(decls);
                break;
            }
            default:
                own = null;
                break;
        }

        if (own is null)
        {
            return null;
        }

        var parts = new List<string>(own.Parts);
        parts.AddRange(ContractDependencies.Describe(symbol, own.Roots, compilation));
        return new ContractFingerprint(Join(parts), own.Clauses, own.Location, own.HasContract);
    }

    /// <summary>The syntax-only part of a member's fingerprint, and the nodes whose references the lock follows.</summary>
    internal sealed class Syntactic
    {
        public Syntactic(List<string> parts, List<string> clauses, Location location, bool hasContract, List<SyntaxNode> roots)
        {
            Parts = parts;
            Clauses = clauses;
            Location = location;
            HasContract = hasContract;
            Roots = roots;
        }

        public List<string> Parts { get; }
        public List<string> Clauses { get; }
        public Location Location { get; }
        public bool HasContract { get; }
        public List<SyntaxNode> Roots { get; }
    }

    internal static Syntactic FromMethod(BaseMethodDeclarationSyntax decl)
    {
        var parts = new List<string> { "member:method" };
        var (returns, typeParams, constraints) = decl switch
        {
            MethodDeclarationSyntax m => (m.ReturnType, (SyntaxNode?)m.TypeParameterList, (IEnumerable<SyntaxNode>)m.ConstraintClauses),
            OperatorDeclarationSyntax o => (o.ReturnType, null, Array.Empty<SyntaxNode>()),
            ConversionOperatorDeclarationSyntax c => (c.Type, null, Array.Empty<SyntaxNode>()),
            _ => ((TypeSyntax?)null, null, Array.Empty<SyntaxNode>()),
        };
        parts.Add("returns:" + (returns is null ? string.Empty : Normalize(returns)));
        parts.Add("typeparams:" + (typeParams is null ? string.Empty : Normalize(typeParams)));
        parts.Add("constraints:" + string.Join(" ", constraints.Select(Normalize)));
        parts.Add("params:" + Normalize(decl.ParameterList));

        var calls = LeadingContractBlock.GetLeadingSpecCalls(decl, IsSpecCall);
        foreach (var call in calls)
        {
            parts.Add("spec:" + Normalize(call));
        }

        var attrs = ConstraintAttributes(decl.AttributeLists).ToList();
        foreach (var a in attrs.Select(Normalize).OrderBy(x => x, StringComparer.Ordinal))
        {
            parts.Add("attr:" + a);
        }

        var roots = new List<SyntaxNode> { decl.ParameterList };
        roots.AddRange(calls);
        roots.AddRange(attrs);
        var hasInvariant = attrs.Any(a => AttributeName(a) == "Invariant");
        if (hasInvariant)
        {
            var body = BodyOnly(decl);
            parts.Add("body:" + Normalize(body));
            roots.Add(decl);
        }

        var clauses = ClausesOf(calls, attrs);
        var location = calls.Count > 0
            ? SpanLocation(calls[0], calls[calls.Count - 1])
            : attrs.Count > 0 ? attrs[0].GetLocation() : NameLocation(decl);
        return new Syntactic(parts, clauses, location, calls.Count > 0 || attrs.Count > 0, roots);
    }

    private static Location NameLocation(BaseMethodDeclarationSyntax decl) => decl switch
    {
        MethodDeclarationSyntax m => m.Identifier.GetLocation(),
        ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
        OperatorDeclarationSyntax o => o.OperatorToken.GetLocation(),
        _ => decl.ParameterList.GetLocation(),
    };

    internal static Syntactic FromProperty(PropertyDeclarationSyntax decl)
    {
        var parts = new List<string> { "member:property", "type:" + Normalize(decl.Type) };
        var allCalls = new List<InvocationExpressionSyntax>();
        if (decl.AccessorList is { } list)
        {
            foreach (var accessor in list.Accessors)
            {
                var calls = LeadingContractBlock.GetLeadingSpecCalls(accessor, IsSpecCall);
                parts.Add("accessor:" + accessor.Keyword.ValueText);
                foreach (var call in calls)
                {
                    parts.Add("spec:" + Normalize(call));
                    allCalls.Add(call);
                }
            }
        }

        var attrs = ConstraintAttributes(decl.AttributeLists).ToList();
        foreach (var a in attrs.Select(Normalize).OrderBy(x => x, StringComparer.Ordinal))
        {
            parts.Add("attr:" + a);
        }

        var roots = new List<SyntaxNode>(allCalls);
        roots.AddRange(attrs);
        if (attrs.Any(a => AttributeName(a) == "Invariant"))
        {
            parts.Add("body:" + Normalize(WithoutAttributes(decl)));
            roots.Add(decl);
        }

        var location = allCalls.Count > 0
            ? SpanLocation(allCalls[0], allCalls[allCalls.Count - 1])
            : attrs.Count > 0 ? attrs[0].GetLocation() : decl.Identifier.GetLocation();
        return new Syntactic(parts, ClausesOf(allCalls, attrs), location, allCalls.Count > 0 || attrs.Count > 0, roots);
    }

    private static Syntactic FromType(List<BaseTypeDeclarationSyntax> decls)
    {
        var attrNodes = new List<AttributeSyntax>();
        var extra = new List<string>();
        var roots = new List<SyntaxNode>();
        var hasAliasOrRefined = false;
        foreach (var decl in decls)
        {
            var attrs = ConstraintAttributes(decl.AttributeLists).ToList();
            attrNodes.AddRange(attrs);
            if (attrs.Any(a => AttributeName(a) is "TypeAlias" or "Refined"))
            {
                hasAliasOrRefined = true;
            }
        }

        foreach (var decl in decls.OfType<TypeDeclarationSyntax>())
        {
            foreach (var member in decl.Members)
            {
                var isInvariant = member switch
                {
                    MethodDeclarationSyntax m => ConstraintAttributes(m.AttributeLists).Any(a => AttributeName(a) == "Invariant"),
                    PropertyDeclarationSyntax p => ConstraintAttributes(p.AttributeLists).Any(a => AttributeName(a) == "Invariant"),
                    _ => false,
                };
                if (isInvariant || (hasAliasOrRefined && member is MethodDeclarationSyntax { Identifier.ValueText: "IsValid" }))
                {
                    extra.Add("member:" + Normalize(member));
                    roots.Add(member);
                }
            }
        }

        // [Clause] on a record's primary-constructor parameters and on fields is part of the type's contract.
        foreach (var decl in decls.OfType<TypeDeclarationSyntax>())
        {
            foreach (var parameter in decl.ParameterList?.Parameters ?? default)
            {
                var clauseAttrs = ClauseAttributes(parameter.AttributeLists).ToList();
                if (clauseAttrs.Count > 0)
                {
                    extra.Add("param:" + Normalize(parameter));
                    attrNodes.AddRange(clauseAttrs);
                }
            }

            foreach (var field in decl.Members.OfType<FieldDeclarationSyntax>())
            {
                var clauseAttrs = ClauseAttributes(field.AttributeLists).ToList();
                if (clauseAttrs.Count > 0)
                {
                    extra.Add("field:" + Normalize(field));
                    attrNodes.AddRange(clauseAttrs);
                }
            }
        }

        var parts = new List<string> { "member:type" };
        parts.AddRange(attrNodes.Select(Normalize).OrderBy(x => x, StringComparer.Ordinal).Select(a => "attr:" + a));
        parts.AddRange(extra.OrderBy(x => x, StringComparer.Ordinal));

        var location = attrNodes.Count > 0 ? attrNodes[0].GetLocation() : decls[0].Identifier.GetLocation();
        var has = attrNodes.Count > 0 || extra.Count > 0;
        roots.AddRange(attrNodes);
        return new Syntactic(parts, ClausesOf(new List<InvocationExpressionSyntax>(), attrNodes), location, has, roots);
    }

    // ---- syntax helpers -------------------------------------------------------------------------------------------

    internal static bool IsSpecCall(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax ma &&
        (ma.Expression is IdentifierNameSyntax { Identifier.ValueText: "Spec" } ||
         ma.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Spec" });

    private static IEnumerable<AttributeSyntax> ConstraintAttributes(SyntaxList<AttributeListSyntax> lists)
    {
        foreach (var list in lists)
        {
            foreach (var attr in list.Attributes)
            {
                if (Array.IndexOf(ConstraintAttributeNames, AttributeName(attr)) >= 0)
                {
                    yield return attr;
                }
            }
        }
    }

    private static IEnumerable<AttributeSyntax> ClauseAttributes(SyntaxList<AttributeListSyntax> lists) =>
        lists.SelectMany(l => l.Attributes).Where(a => AttributeName(a) == "Clause");

    private static string AttributeName(AttributeSyntax attr)
    {
        var name = attr.Name;
        while (name is QualifiedNameSyntax q)
        {
            name = q.Right;
        }
        if (name is AliasQualifiedNameSyntax a)
        {
            name = a.Name;
        }
        var id = name is GenericNameSyntax g ? g.Identifier.ValueText : (name as SimpleNameSyntax)?.Identifier.ValueText ?? string.Empty;
        return id.EndsWith("Attribute", StringComparison.Ordinal) ? id.Substring(0, id.Length - "Attribute".Length) : id;
    }

    private static SyntaxNode BodyOnly(BaseMethodDeclarationSyntax decl) => decl switch
    {
        MethodDeclarationSyntax m => m.WithAttributeLists(default),
        _ => decl.WithAttributeLists(default),
    };

    private static SyntaxNode WithoutAttributes(PropertyDeclarationSyntax p) => p.WithAttributeLists(default);

    private static List<string> ClausesOf(IEnumerable<InvocationExpressionSyntax> calls, IEnumerable<AttributeSyntax> attrs)
    {
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            var name = call.Expression is MemberAccessExpressionSyntax ma ? ma.Name.Identifier.ValueText : string.Empty;
            if (SpecCallArguments.Get(call, name, SpecCallArguments.ClauseOrdinal(name)) is LiteralExpressionSyntax lit &&
                lit.IsKind(SyntaxKind.StringLiteralExpression) && lit.Token.Value is string s && s.Length > 0 && s != ClauseManifest.Technical)
            {
                set.Add(s);
            }
        }

        foreach (var attr in attrs)
        {
            foreach (var arg in attr.ArgumentList?.Arguments ?? default)
            {
                // Clause = "..." on the constraint attributes, or the argument of [Clause("...")] itself.
                var isClauseArg = arg.NameEquals?.Name.Identifier.ValueText == "Clause" ||
                                  (arg.NameEquals is null && arg.NameColon is null && AttributeName(attr) == "Clause");
                if (isClauseArg &&
                    arg.Expression is LiteralExpressionSyntax lit && lit.Token.Value is string s && s.Length > 0 && s != ClauseManifest.Technical)
                {
                    set.Add(s);
                }
            }
        }

        return set.ToList();
    }

    private static Location SpanLocation(SyntaxNode first, SyntaxNode last)
    {
        var start = first.Parent is ExpressionStatementSyntax fs ? fs.SpanStart : first.SpanStart;
        var end = last.Parent is ExpressionStatementSyntax ls ? ls.Span.End : last.Span.End;
        return Location.Create(first.SyntaxTree, TextSpan.FromBounds(start, end));
    }

    // ---- canonical text -------------------------------------------------------------------------------------------

    /// <summary>The syntax with comments and whitespace dropped and re-spaced the same way every time.</summary>
    internal static string Normalize(SyntaxNode node)
    {
        var stripped = new TriviaStripper().Visit(node)!;
        return stripped.NormalizeWhitespace("  ", "\n").ToFullString().Trim();
    }

    // Each part is length-prefixed, so no text can pose as a boundary between two parts.
    private static string Join(List<string> parts)
    {
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            sb.Append(p.Length).Append(':').Append(p).Append('\n');
        }
        return sb.ToString();
    }

    private static string Sha256Hex(string text)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(new UTF8Encoding(false).GetBytes(text));
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private sealed class TriviaStripper : CSharpSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token) =>
            token.WithLeadingTrivia(default(SyntaxTriviaList)).WithTrailingTrivia(default(SyntaxTriviaList));
    }
}
