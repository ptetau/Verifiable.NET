using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// What a locked contract's meaning depends on beyond its own tokens, for <see cref="ContractFingerprint"/>: the
/// attributes that change how the member is checked, and everything the contract reaches that the prover reads, followed
/// transitively: the bodies of the helpers it expands, the values of constants, and the members of enums.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Attributes: every <c>Verifiable.Contracts</c> attribute (and <c>[GeneratedRegex]</c>) on the member and its
/// return value; <c>[Verifiable]</c>, <c>[Unverifiable]</c>, <c>[VerifiableCandidate]</c>, <c>[CheckedArithmetic]</c>,
/// <c>[UncheckedArithmetic]</c> and <c>[GeneratedCode]</c> (which decide whether and how the member is proved) on the member,
/// each containing type and the assembly. They are read from symbols, so an attribute
/// on another part of a partial declaration counts.</item>
/// <item>A method, operator or constructor declared in this project's source that the contract (or a helper) refers to:
/// its signature, leading <c>Spec.*</c> block and attributes as above, and, when it has the single-return shape the prover
/// expands (an expression body, or one <c>return</c> after the contract block), that body. A property: its type, accessor
/// contracts and attributes, and its getter body when it is a single expression.</item>
/// <item>A <c>const</c> field or enum member declared in source: its value. A <c>static readonly</c> field: its initializer.
/// An enum used by any of these (as a value or a parameter type): its members and values.</item>
/// </list>
/// Members that exist only in generated files are not followed (the CLI and the build may run different generators),
/// except that a generated member's containing type contributes its <c>[ValueTable]</c> rows. Everything is reduced to
/// text with the same normalisation as the contract itself, sorted, so the result does not depend on file order,
/// formatting, comments or platform. The walk stops at <see cref="MaxDepth"/> levels, deeper than the prover inlines.
/// </remarks>
internal static class ContractDependencies
{
    /// <summary>How many helper levels are followed; the prover itself expands at most 8.</summary>
    internal const int MaxDepth = 16;

    private static readonly HashSet<string> ScopeAttributes = new(StringComparer.Ordinal)
    {
        VerifiableSymbolHelpers.VerifiableAttr,
        VerifiableSymbolHelpers.UnverifiableAttr,
        VerifiableSymbolHelpers.VerifiableCandidateAttr,
        VerifiableSymbolHelpers.CheckedArithmeticAttr,
        VerifiableSymbolHelpers.UncheckedArithmeticAttr,
        // `[GeneratedCode]` takes code out of `[assembly: Verifiable]` (VerifiableSymbolHelpers.GetScope).
        VerifiableSymbolHelpers.GeneratedCodeAttr,
    };

    private const string ValueTableAttr = "Verifiable.Contracts.ValueTableAttribute";

    /// <summary>The parts to add to <paramref name="root"/>'s fingerprint. <paramref name="roots"/> are the hashed syntax nodes.</summary>
    public static List<string> Describe(ISymbol root, IEnumerable<SyntaxNode> roots, ContractBinder binder)
    {
        var compilation = binder.Compilation;
        var walker = new Walker(binder, root);
        var parts = new List<string>();

        foreach (var a in CheckingAttributes(root, includeContainers: true).OrderBy(x => x, StringComparer.Ordinal))
        {
            parts.Add("check-attr:" + a);
        }
        foreach (var a in compilation.Assembly.GetAttributes().Where(a => IsScopeAttribute(a) && IsHandWritten(a)).Select(FormatAttribute).OrderBy(x => x, StringComparer.Ordinal))
        {
            parts.Add("assembly-attr:" + a);
        }

        foreach (var node in roots)
        {
            walker.Follow(node, 1);
        }
        walker.FollowSignature(root, 1);
        walker.Run();

        foreach (var dep in walker.Results.OrderBy(d => d, StringComparer.Ordinal))
        {
            parts.Add("dep:" + dep);
        }
        if (walker.Truncated)
        {
            parts.Add("deps:depth-limit");
        }
        return parts;
    }

    private sealed class Walker
    {
        private readonly ContractBinder _binder;
        private readonly ISymbol _root;
        private readonly HashSet<ISymbol> _seen = new(SymbolEqualityComparer.Default);
        private readonly Queue<(ISymbol Symbol, int Depth)> _queue = new();

        public Walker(ContractBinder binder, ISymbol root)
        {
            _binder = binder;
            _root = root.OriginalDefinition;
            _seen.Add(_root);
            if (root is IMethodSymbol { PartialImplementationPart: { } impl })
            {
                _seen.Add(impl);
            }
            if (root is IMethodSymbol { PartialDefinitionPart: { } def })
            {
                _seen.Add(def);
            }
        }

        public List<string> Results { get; } = new();

        public bool Truncated { get; private set; }

        public void Run()
        {
            while (_queue.Count > 0)
            {
                var (symbol, depth) = _queue.Dequeue();
                Results.AddRange(DescribeSymbol(symbol, depth));
            }
        }

        /// <summary>Queues every symbol <paramref name="node"/> refers to.</summary>
        public void Follow(SyntaxNode node, int depth)
        {
            if (_binder.Model(node.SyntaxTree) is not { } model)
            {
                return;
            }
            foreach (var n in node.DescendantNodesAndSelf())
            {
                if (n is not ExpressionSyntax expr)
                {
                    continue;
                }

                var info = model.GetSymbolInfo(expr);
                if (info.Symbol is { } s)
                {
                    Enqueue(s, depth);
                }
                else
                {
                    foreach (var c in info.CandidateSymbols)
                    {
                        Enqueue(c, depth);
                    }
                }

                if (expr is not TypeSyntax && model.GetConversion(expr) is { IsUserDefined: true, MethodSymbol: { } conv })
                {
                    Enqueue(conv, depth);
                }
            }
        }

        /// <summary>
        /// Queues the source types in <paramref name="symbol"/>'s signature, whose rules the prover assumes of the
        /// parameters and the receiver and checks of the result: parameter, return and receiver types (and for a type,
        /// its base type and the types of its fields and properties), with the element types of arrays, tuples and
        /// generic types.
        /// </summary>
        public void FollowSignature(ISymbol symbol, int depth)
        {
            switch (symbol)
            {
                case IMethodSymbol m:
                    EnqueueType(m.ReturnType, depth);
                    foreach (var p in m.Parameters)
                    {
                        EnqueueType(p.Type, depth);
                    }
                    if (!m.IsStatic || m.MethodKind == MethodKind.Constructor)
                    {
                        EnqueueType(m.ContainingType, depth);
                    }
                    break;
                case IPropertySymbol p:
                    EnqueueType(p.Type, depth);
                    foreach (var parameter in p.Parameters)
                    {
                        EnqueueType(parameter.Type, depth);
                    }
                    if (!p.IsStatic)
                    {
                        EnqueueType(p.ContainingType, depth);
                    }
                    break;
                case INamedTypeSymbol t:
                    FollowStructure(t, depth);
                    break;
            }
        }

        /// <summary>
        /// Queues the types whose rules are part of <paramref name="type"/>'s: its base type (its <c>[Invariant]</c> members
        /// hold here too) and the types of its instance fields and properties (the prover assumes their rules of every value).
        /// </summary>
        private void FollowStructure(INamedTypeSymbol type, int depth)
        {
            EnqueueType(type.BaseType, depth);
            // Hand-written members only, like everything else the lock follows: generators differ between the CLI and the build.
            foreach (var member in type.GetMembers().Where(m => SourceDeclarations(m).Count > 0))
            {
                switch (member)
                {
                    case IFieldSymbol { IsStatic: false } f:
                        EnqueueType(f.Type, depth);
                        break;
                    case IPropertySymbol { IsStatic: false, IsIndexer: false } p:
                        EnqueueType(p.Type, depth);
                        break;
                }
            }
        }

        private void EnqueueType(ITypeSymbol? type, int depth)
        {
            switch (type)
            {
                case IArrayTypeSymbol arr:
                    EnqueueType(arr.ElementType, depth);
                    break;
                case INamedTypeSymbol named:
                    Enqueue(named, depth);
                    foreach (var t in Smt.CfgSsaLowerer.AllTypeArguments(named))
                    {
                        EnqueueType(t, depth);
                    }
                    break;
            }
        }

        private void Enqueue(ISymbol symbol, int depth)
        {
            symbol = symbol switch
            {
                IMethodSymbol m => (m.ReducedFrom ?? m).OriginalDefinition,
                _ => symbol.OriginalDefinition,
            };

            var relevant = symbol switch
            {
                IMethodSymbol m => m.MethodKind is MethodKind.Ordinary or MethodKind.UserDefinedOperator or MethodKind.Conversion
                    or MethodKind.Constructor or MethodKind.PropertyGet,
                IPropertySymbol => true,
                IFieldSymbol f => f.HasConstantValue || (f.IsStatic && f.IsReadOnly),
                INamedTypeSymbol { TypeKind: TypeKind.Enum or TypeKind.Class or TypeKind.Struct } => true,
                _ => false,
            };
            if (!relevant || !InSource(symbol) || !_seen.Add(symbol))
            {
                return;
            }

            if (depth > MaxDepth)
            {
                Truncated = true;
                return;
            }
            _queue.Enqueue((symbol, depth));
        }

        private bool InSource(ISymbol symbol) =>
            symbol.DeclaringSyntaxReferences.Any(r => _binder.Contains(r.SyntaxTree)) ||
            symbol is IMethodSymbol { PartialImplementationPart: { } impl } && impl.DeclaringSyntaxReferences.Any(r => _binder.Contains(r.SyntaxTree));

        /// <summary>Hand-written declarations of <paramref name="symbol"/> (generated files left out), in a stable order.</summary>
        private List<SyntaxNode> SourceDeclarations(ISymbol symbol)
        {
            var refs = symbol.DeclaringSyntaxReferences.AsEnumerable();
            if (symbol is IMethodSymbol { PartialImplementationPart: { } impl })
            {
                refs = refs.Concat(impl.DeclaringSyntaxReferences);
            }
            return refs
                .Where(r => _binder.Contains(r.SyntaxTree) && !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(r.SyntaxTree))
                .Select(r => r.GetSyntax())
                .ToList();
        }

        /// <summary>
        /// A class or struct a contract uses: its rules (<c>[TypeAlias]</c>/<c>[Refined]</c> and <c>IsValid</c>, <c>[Invariant]</c>
        /// members, <c>[Clause]</c> links) and its <c>Verifiable.Contracts</c> attributes, as its own lock entry hashes them; and,
        /// followed, the helpers those rules call and the types whose rules are part of its own. A type with none of these adds
        /// nothing, so a plain record can change freely, but gaining a rule changes the hash.
        /// </summary>
        private string? DescribeType(INamedTypeSymbol type, string id, List<SyntaxNode> decls, int depth)
        {
            FollowStructure(type, depth + 1);
            var typeDecls = decls.OfType<BaseTypeDeclarationSyntax>().ToList();
            var own = typeDecls.Count == 0 ? null : ContractFingerprint.FromType(typeDecls, _binder);
            var attrs = CheckingAttributes(type, includeContainers: false).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (own is not { HasContract: true } && attrs.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder("type:").Append(id);
            if (own is not null)
            {
                foreach (var r in own.Roots)
                {
                    Follow(r, depth + 1);
                }
                foreach (var part in own.Parts)
                {
                    sb.Append('\n').Append(part);
                }
            }
            foreach (var a in attrs)
            {
                sb.Append("\ncheck-attr:").Append(a);
            }
            return sb.ToString();
        }

        private IEnumerable<string> DescribeSymbol(ISymbol symbol, int depth)
        {
            var id = symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var decls = SourceDeclarations(symbol);
            if (symbol is INamedTypeSymbol { TypeKind: not TypeKind.Enum } type)
            {
                if (DescribeType(type, id, decls, depth) is { } text)
                {
                    yield return text;
                }
                yield break;
            }
            if (decls.Count == 0)
            {
                // Generated only: not followed, but a generated value-table lookup reads the rows on its type.
                if (symbol.ContainingType is { } ct)
                {
                    var rows = ct.GetAttributes().Where(a => IsHandWritten(a) &&
                        Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(a.AttributeClass).StartsWith(ValueTableAttr, StringComparison.Ordinal)).Select(FormatAttribute).ToList();
                    if (rows.Count > 0)
                    {
                        yield return "generated:" + id + "\n" + string.Join("\n", rows);
                    }
                }
                yield break;
            }

            var sb = new StringBuilder();
            switch (symbol)
            {
                case IFieldSymbol { HasConstantValue: true } f:
                    sb.Append("const:").Append(id).Append('=').Append(FormatConstant(f.ConstantValue));
                    break;

                case IFieldSymbol f:
                    sb.Append("static-readonly:").Append(id);
                    foreach (var init in decls.OfType<VariableDeclaratorSyntax>().Select(v => v.Initializer).Where(i => i is not null))
                    {
                        sb.Append('\n').Append(ContractFingerprint.Normalize(init!.Value));
                        Follow(init.Value, depth + 1);
                    }
                    EnqueueType(f.Type, depth + 1);
                    break;

                case INamedTypeSymbol e:
                    sb.Append("enum:").Append(id).Append(':').Append(e.EnumUnderlyingType?.ToDisplayString() ?? string.Empty);
                    foreach (var a in e.GetAttributes().Where(IsHandWritten).Select(FormatAttribute).OrderBy(x => x, StringComparer.Ordinal))
                    {
                        sb.Append("\nattr:").Append(a);
                    }
                    foreach (var m in e.GetMembers().OfType<IFieldSymbol>().Where(m => m.HasConstantValue))
                    {
                        sb.Append('\n').Append(m.Name).Append('=').Append(FormatConstant(m.ConstantValue));
                    }
                    break;

                case IMethodSymbol m:
                {
                    sb.Append("method:").Append(id);
                    var texts = new List<string>();
                    foreach (var decl in decls.OfType<BaseMethodDeclarationSyntax>())
                    {
                        var own = ContractFingerprint.FromMethod(decl, _binder);
                        var text = new StringBuilder(string.Join("\n", own.Parts));
                        foreach (var r in own.Roots)
                        {
                            Follow(r, depth + 1);
                        }
                        if (ExpandedBody(decl, _binder) is { } body)
                        {
                            text.Append("\nexpanded:").Append(ContractFingerprint.Normalize(body));
                            Follow(body, depth + 1);
                        }
                        texts.Add(text.ToString());
                    }
                    foreach (var t in texts.OrderBy(x => x, StringComparer.Ordinal))
                    {
                        sb.Append('\n').Append(t);
                    }
                    foreach (var a in CheckingAttributes(m, includeContainers: true).OrderBy(x => x, StringComparer.Ordinal))
                    {
                        sb.Append("\ncheck-attr:").Append(a);
                    }
                    FollowSignature(m, depth + 1);
                    break;
                }

                case IPropertySymbol p:
                {
                    sb.Append("property:").Append(id);
                    var texts = new List<string>();
                    foreach (var decl in decls.OfType<BasePropertyDeclarationSyntax>().Where(ContractFingerprint.IsPropertyOrIndexer))
                    {
                        var own = ContractFingerprint.FromProperty(decl, _binder);
                        var text = new StringBuilder(string.Join("\n", own.Parts));
                        foreach (var r in own.Roots)
                        {
                            Follow(r, depth + 1);
                        }
                        if (ExpandedGetter(ContractFingerprint.WithBodies(decl, _binder), _binder) is { } body)
                        {
                            text.Append("\nexpanded:").Append(ContractFingerprint.Normalize(body));
                            Follow(body, depth + 1);
                        }
                        texts.Add(text.ToString());
                    }
                    foreach (var t in texts.OrderBy(x => x, StringComparer.Ordinal))
                    {
                        sb.Append('\n').Append(t);
                    }
                    foreach (var a in CheckingAttributes(p, includeContainers: true).OrderBy(x => x, StringComparer.Ordinal))
                    {
                        sb.Append("\ncheck-attr:").Append(a);
                    }
                    FollowSignature(p, depth + 1);
                    break;
                }
            }

            yield return sb.ToString();
        }
    }

    /// <summary>
    /// The body the prover would expand at a call (mirrors <c>SmtTypeSystem.TryExtractSingleReturnOperation</c> with
    /// leading contracts allowed): an expression body, or a block that is the leading <c>Spec.*</c> block and one <c>return</c>.
    /// </summary>
    private static SyntaxNode? ExpandedBody(BaseMethodDeclarationSyntax decl, ContractBinder binder)
    {
        if (decl.ExpressionBody is { } arrow)
        {
            return arrow.Expression;
        }
        if (decl.Body is { } body && LeadingContractBlock.StatementsAfterEntryGuard(body).ToList() is { Count: > 0 } statements &&
            statements[statements.Count - 1] is ReturnStatementSyntax ret)
        {
            var leading = LeadingContractBlock.GetLeadingSpecCalls(decl, binder.IsSpecCall).Count;
            if (statements.Count == leading + 1)
            {
                return ret;
            }
        }
        return null;
    }

    /// <summary>
    /// A getter the prover expands: an expression-bodied property or getter, or a getter that is one <see langword="return"/>; for an
    /// indexer, also after the getter's leading <c>Spec.*</c> block (mirrors <c>SmtTypeSystem.IndexerGetterReturn</c>).
    /// </summary>
    private static SyntaxNode? ExpandedGetter(BasePropertyDeclarationSyntax decl, ContractBinder binder)
    {
        var arrowBody = decl switch
        {
            PropertyDeclarationSyntax p => p.ExpressionBody,
            IndexerDeclarationSyntax i => i.ExpressionBody,
            _ => null,
        };
        if (arrowBody is { } arrow)
        {
            return arrow.Expression;
        }
        var getter = decl.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword));
        if (getter?.ExpressionBody is { } gArrow)
        {
            return gArrow.Expression;
        }
        if (getter?.Body is { } gBody && LeadingContractBlock.StatementsAfterEntryGuard(gBody).ToList() is { Count: 1 } statements &&
            statements[0] is ReturnStatementSyntax ret)
        {
            return ret;
        }
        return decl is IndexerDeclarationSyntax ? IndexerGetterAfterContracts(getter, binder) : null;
    }

    /// <summary>The <see langword="return"/> of an indexer's <c>get</c> block that is its leading contract block and that one statement.</summary>
    private static ReturnStatementSyntax? IndexerGetterAfterContracts(AccessorDeclarationSyntax? getter, ContractBinder binder)
    {
        if (getter?.Body is not { } body || LeadingContractBlock.StatementsAfterEntryGuard(body).ToList() is not { Count: > 1 } statements)
        {
            return null;
        }

        var contracts = LeadingContractBlock.GetLeadingSpecCalls(getter, binder.IsSpecCall).Count;
        return statements[statements.Count - 1] is ReturnStatementSyntax ret && statements.Count == contracts + 1 ? ret : null;
    }

    /// <summary>The attributes that change how <paramref name="symbol"/> is checked, as text.</summary>
    private static IEnumerable<string> CheckingAttributes(ISymbol symbol, bool includeContainers)
    {
        IEnumerable<AttributeData> own = symbol.GetAttributes();
        if (symbol is IMethodSymbol m)
        {
            own = own.Concat(m.GetReturnTypeAttributes());
        }
        if (symbol is IPropertySymbol p)
        {
            own = own.Concat(p.GetMethod?.GetAttributes() ?? ImmutableArrayEmpty).Concat(p.SetMethod?.GetAttributes() ?? ImmutableArrayEmpty);
        }

        foreach (var a in own.Where(IsHandWritten))
        {
            // By name, not by assembly (#250): a dependency key that covers a look-alike too only invalidates more.
            var name = a.AttributeClass?.OriginalDefinition.ToDisplayString() ?? string.Empty;
            if (name.StartsWith("Verifiable.Contracts.", StringComparison.Ordinal) || name == VerifiableSymbolHelpers.GeneratedRegexAttr ||
                ScopeAttributes.Contains(name))
            {
                yield return "member:" + FormatAttribute(a);
            }
        }

        if (!includeContainers)
        {
            yield break;
        }

        var depth = 0;
        for (var t = symbol is INamedTypeSymbol self ? self.ContainingType : symbol.ContainingType; t is not null; t = t.ContainingType, depth++)
        {
            foreach (var a in t.GetAttributes().Where(a => IsScopeAttribute(a) && IsHandWritten(a)))
            {
                yield return "type" + depth.ToString(CultureInfo.InvariantCulture) + ":" + FormatAttribute(a);
            }
        }

        if (symbol is INamedTypeSymbol type)
        {
            foreach (var a in type.GetAttributes().Where(a => IsScopeAttribute(a) && IsHandWritten(a)))
            {
                yield return "self:" + FormatAttribute(a);
            }
        }
    }

    private static readonly System.Collections.Immutable.ImmutableArray<AttributeData> ImmutableArrayEmpty =
        System.Collections.Immutable.ImmutableArray<AttributeData>.Empty;

    /// <summary>
    /// False for an attribute applied in a generated file. Generators add attributes of their own (the type-alias generator
    /// marks the alias <c>[Verifiable]</c>), and the CLI, the build and a test harness need not run the same generators.
    /// </summary>
    private static bool IsHandWritten(AttributeData a) =>
        a.ApplicationSyntaxReference?.SyntaxTree is not { } tree || !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree);

    private static bool IsScopeAttribute(AttributeData a) =>
        ScopeAttributes.Contains(Verifiable.Shared.CheckedCodeRules.BelievedAttributeName(a.AttributeClass));

    private static string FormatAttribute(AttributeData a)
    {
        var sb = new StringBuilder(a.AttributeClass?.ToDisplayString() ?? "?");
        sb.Append('(');
        sb.Append(string.Join(", ", a.ConstructorArguments.Select(FormatTyped)));
        foreach (var n in a.NamedArguments.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            sb.Append(sb[sb.Length - 1] == '(' ? string.Empty : ", ").Append(n.Key).Append(" = ").Append(FormatTyped(n.Value));
        }
        return sb.Append(')').ToString();
    }

    private static string FormatTyped(TypedConstant c) => c.Kind switch
    {
        TypedConstantKind.Array => c.IsNull ? "null" : "[" + string.Join(", ", c.Values.Select(FormatTyped)) + "]",
        TypedConstantKind.Type => "typeof(" + ((ITypeSymbol?)c.Value)?.ToDisplayString() + ")",
        TypedConstantKind.Enum => "(" + c.Type?.ToDisplayString() + ")" + FormatConstant(c.Value),
        _ => FormatConstant(c.Value),
    };

    /// <summary>A constant as culture-independent text, with its runtime type so <c>1</c> and <c>1L</c> differ.</summary>
    internal static string FormatConstant(object? value) => value switch
    {
        null => "null",
        string s => SymbolDisplay.FormatLiteral(s, quote: true),
        char ch => SymbolDisplay.FormatLiteral(ch, quote: true),
        bool b => b ? "true" : "false",
        float f => "float:" + f.ToString("R", CultureInfo.InvariantCulture),
        double d => "double:" + d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable x => value.GetType().Name + ":" + x.ToString(null, CultureInfo.InvariantCulture),
        _ => value.GetType().Name + ":" + value,
    };
}
