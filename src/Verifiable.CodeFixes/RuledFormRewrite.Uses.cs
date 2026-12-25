using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Verifiable.CodeFixes;

/// <summary>What the solution does with the type: what must be rewritten, and what rules the rewrite out.</summary>
internal sealed partial class RuledFormRewrite
{
    private sealed class Uses
    {
        public List<(DocumentId Document, SemanticModel Model, WithExpressionSyntax With)> Withs { get; } = [];

        public List<(DocumentId Document, TextSpan Span, string Name)> Names { get; } = [];

        /// <summary>The constructors called in a <c>[Verifiable]</c> scope.</summary>
        public ImmutableHashSet<string>.Builder ProvedCalls { get; } = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);

        public bool Deconstructed { get; set; }

        /// <summary>A property that becomes get-only is set, a type derives from this one, or a mapping targets it.</summary>
        public bool Blocked { get; set; }
    }

    /// <summary>Reads every document of the project and of the projects that reference it.</summary>
    private async Task<Uses?> ScanAsync()
    {
        var uses = new Uses();
        var solution = _project.Solution;
        var projects = solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(_project.Id).Append(_project.Id);
        foreach (var document in projects.SelectMany(id => solution.GetProject(id)!.Documents))
        {
            var model = await document.GetSemanticModelAsync(_cancel).ConfigureAwait(false);
            var root = await document.GetSyntaxRootAsync(_cancel).ConfigureAwait(false);
            if (model is null || root is null)
            {
                return null;
            }

            foreach (var node in root.DescendantNodes())
            {
                Look(uses, document.Id, model, node);
            }
        }

        return uses;
    }

    private void Look(Uses uses, DocumentId document, SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case WithExpressionSyntax with when IsThisType(model.GetTypeInfo(with, _cancel).Type):
                uses.Withs.Add((document, model, with));
                break;
            case ArgumentSyntax { NameColon.Name: var name } when model.GetSymbolInfo(name, _cancel).Symbol is IParameterSymbol parameter:
                if (PartOf(parameter) is { } part)
                {
                    uses.Names.Add((document, name.Span, _parts[part].Name));
                }

                break;
            case IdentifierNameSyntax identifier when _parts.Exists(p => string.Equals(p.Symbol.Name, identifier.Identifier.ValueText, StringComparison.Ordinal)):
                uses.Blocked |= model.GetSymbolInfo(identifier, _cancel).Symbol is IPropertySymbol property &&
                    IsThisType(property.ContainingType) && IsWritten(identifier);
                break;
            case BaseTypeSyntax baseType when !_type.IsValueType:
                uses.Blocked |= IsThisType(model.GetTypeInfo(baseType.Type, _cancel).Type);
                break;
            case AttributeSyntax attribute when _type.IsValueType && attribute.Name.ToString().Contains("MapTo"):
                uses.Blocked |= attribute.Parent?.Parent?.ToString().IndexOf(_type.Name, StringComparison.Ordinal) >= 0;
                break;
            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment:
                uses.Deconstructed |= Deconstructs(model.GetDeconstructionInfo(assignment));
                break;
            case ForEachVariableStatementSyntax loop:
                uses.Deconstructed |= Deconstructs(model.GetDeconstructionInfo(loop));
                break;
            case RecursivePatternSyntax { PositionalPatternClause: not null } pattern:
                uses.Deconstructed |= model.GetOperation(pattern, _cancel) is IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol method } &&
                    IsThisType(method.ContainingType);
                break;
            case InvocationExpressionSyntax call when model.GetSymbolInfo(call, _cancel).Symbol is IMethodSymbol { Name: "Deconstruct" } called:
                uses.Deconstructed |= IsThisType(called.ContainingType);
                break;
        }

        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            NoteVerifiedCall(uses, model, creation);
        }
    }

    private void NoteVerifiedCall(Uses uses, SemanticModel model, BaseObjectCreationExpressionSyntax creation)
    {
        if (model.GetSymbolInfo(creation, _cancel).Symbol is IMethodSymbol constructor && IsThisType(constructor.ContainingType) &&
            model.GetEnclosingSymbol(creation.SpanStart, _cancel) is { } caller && InChain(caller, "Verifiable"))
        {
            uses.ProvedCalls.Add(Key(constructor));
        }
    }

    private bool IsThisType(ITypeSymbol? type) => type is INamedTypeSymbol named && string.Equals(Key(named), Key(_type), StringComparison.Ordinal);

    /// <summary>Which positional part <paramref name="parameter"/> of the primary constructor is, or null.</summary>
    private int? PartOf(IParameterSymbol parameter)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor ||
            !IsThisType(constructor.ContainingType) || constructor.Parameters.Length != _parts.Count)
        {
            return null;
        }

        var index = parameter.Ordinal;
        return string.Equals(_parts[index].Symbol.Name, parameter.Name, StringComparison.Ordinal) && _parts.Select((p, i) => (p, i))
            .All(x => string.Equals(SymbolDisplay.ToDisplayString(constructor.Parameters[x.i].Type), SymbolDisplay.ToDisplayString(x.p.Symbol.Type), StringComparison.Ordinal))
            ? index
            : null;
    }

    private bool Deconstructs(DeconstructionInfo info) =>
        info.Method is { } method && IsThisType(method.ContainingType) || info.Nested.Any(Deconstructs);

    /// <summary>Whether the member named is assigned, but by a <c>with</c>.</summary>
    private static bool IsWritten(ExpressionSyntax name)
    {
        var target = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
        while (target.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax tuple })
        {
            target = tuple;
        }

        return target.Parent switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left == target && assignment.Parent?.Parent is not WithExpressionSyntax,
            PrefixUnaryExpressionSyntax prefix => prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression),
            PostfixUnaryExpressionSyntax postfix => postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression),
            _ => false,
        };
    }

    private bool UsesAreSafe(Uses uses)
    {
        if (_positional is null)
        {
            return !uses.Blocked;
        }

        // A positional record has a Deconstruct the compiler wrote. Verified code cannot declare one (`out` is VER001).
        var ownDeconstruct = _type.GetMembers("Deconstruct").OfType<IMethodSymbol>()
            .Any(m => !m.IsImplicitlyDeclared && m.Parameters.Length == _parts.Count);
        if (uses.Blocked || uses.Deconstructed && !ownDeconstruct)
        {
            return false;
        }

        // Another constructor of the same length could be picked for a call the rewrite writes.
        var ambiguous = uses.Withs.Count > 0 && _type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared && c.Parameters.Length == _parts.Count).Skip(1).Any();
        return !ambiguous && (uses.Withs.Count == 0 || CopiesOnlyTheParts()) && uses.Withs.TrueForAll(w => CanRewrite(w.Model, w.With));
    }

    /// <summary>
    /// Whether a constructor call makes what <c>with</c> made: no state but the parts to carry over, and no derived type
    /// whose run-time type a copy would keep.
    /// </summary>
    private bool CopiesOnlyTheParts()
    {
        var other = _type.GetMembers().OfType<IFieldSymbol>()
            .Any(f => !f.IsStatic && !(f.AssociatedSymbol is IPropertySymbol p && _parts.Exists(part => string.Equals(part.Symbol.Name, p.Name, StringComparison.Ordinal))));
        var derivable = !_type.IsValueType && !_type.IsSealed;
        for (var cur = _type; derivable && cur is not null; cur = cur.ContainingType)
        {
            if (cur.DeclaredAccessibility != Accessibility.Public)
            {
                derivable = false;
                break;
            }
        }

        return !other && !derivable;
    }

    private bool CanRewrite(SemanticModel model, WithExpressionSyntax with)
    {
        var values = with.Initializer.Expressions.OfType<AssignmentExpressionSyntax>().ToList();
        if (with.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)) ||
            values.Exists(v => !_parts.Exists(p => string.Equals(p.Symbol.Name, v.Left.ToString(), StringComparison.Ordinal))))
        {
            return false;
        }

        // A struct's `with { }` is the value itself, whatever gives it.
        if (values.Count == 0 && _type.IsValueType)
        {
            return true;
        }

        // A class's receiver that is not read at all would not throw when it is null.
        return (_type.IsValueType || values.Count < _parts.Count) && ReadsTheSameEachTime(model, with, values);
    }

    /// <summary>Whether the receiver is a local, a parameter or <see langword="this"/> that the new values do not change.</summary>
    private static bool ReadsTheSameEachTime(SemanticModel model, WithExpressionSyntax with, List<AssignmentExpressionSyntax> values)
    {
        var calls = values.Exists(v => v.Right.DescendantNodesAndSelf().Any(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax));
        if (with.Expression is ThisExpressionSyntax)
        {
            return true;
        }

        var symbol = model.GetSymbolInfo(with.Expression).Symbol;
        var byReference = symbol is ILocalSymbol { RefKind: not RefKind.None } or IParameterSymbol { RefKind: not RefKind.None };
        if (with.Expression is not IdentifierNameSyntax || symbol is not (ILocalSymbol or IParameterSymbol) || byReference && calls)
        {
            return false;
        }

        if (values.Exists(v => model.AnalyzeDataFlow(v.Right) is not { Succeeded: true } flow || flow.WrittenInside.Contains(symbol, SymbolEqualityComparer.Default)))
        {
            return false;
        }

        // A lambda or local function that writes the variable may run while a value is computed.
        return !calls || !with.SyntaxTree.GetRoot().DescendantNodes()
            .Where(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            .SelectMany(f => f.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            .Any(a => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(a.Left).Symbol, symbol));
    }

    /// <summary>Renames the named arguments, then writes each <c>with</c> as a constructor call, inner ones first.</summary>
    private void RewriteUses(Uses uses)
    {
        if (_positional is null)
        {
            return;
        }

        foreach (var (document, span, name) in uses.Names)
        {
            Edit(document, span, name);
        }

        foreach (var (document, model, with) in uses.Withs.OrderBy(w => w.With.Span.Length))
        {
            var text = Construction(document, model, with);
            if (_edits.TryGetValue(document, out var changes))
            {
                changes.RemoveAll(c => with.Span.Contains(c.Span));
            }

            Edit(document, with.Span, text);
        }
    }

    private string Construction(DocumentId document, SemanticModel model, WithExpressionSyntax with)
    {
        var receiver = Render(document, with.Expression);
        var values = with.Initializer.Expressions.OfType<AssignmentExpressionSyntax>()
            .Select(a => (Part: _parts.FindIndex(p => string.Equals(p.Symbol.Name, a.Left.ToString(), StringComparison.Ordinal)), Value: Render(document, a.Right)))
            .ToList();
        if (values.Count == 0 && _type.IsValueType)
        {
            return receiver;
        }

        var copies = _parts.Select((p, i) => (Part: i, Value: receiver + "." + p.Symbol.Name)).Where(c => !values.Exists(v => v.Part == c.Part)).ToList();
        List<string> arguments;
        if (values.Zip(values.Skip(1), (a, b) => a.Part < b.Part).All(ordered => ordered))
        {
            arguments = values.Concat(copies).OrderBy(a => a.Part).Select(a => a.Value).ToList();
        }
        else
        {
            // Named, so the new values are still computed in the order they were written in.
            arguments = values.Concat(copies).Select(a => _parts[a.Part].Name + ": " + a.Value).ToList();
        }

        var type = model.GetTypeInfo(with, _cancel).Type!.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        var joined = string.Join(", ", arguments);
        var source = with.SyntaxTree.GetText(_cancel);
        if (joined.Length > 90)
        {
            var next = NewLine(source) + Indent(source, with.SpanStart) + "    ";
            joined = next + string.Join("," + next, arguments);
        }

        return $"new {type.ToMinimalDisplayString(model, with.SpanStart)}({joined})";
    }

    /// <summary>The text of <paramref name="node"/> with the edits inside it made.</summary>
    private string Render(DocumentId document, SyntaxNode node)
    {
        var text = node.ToString();
        if (_edits.TryGetValue(document, out var changes))
        {
            foreach (var change in changes.Where(c => node.Span.Contains(c.Span)).OrderByDescending(c => c.Span.Start))
            {
                text = text.Remove(change.Span.Start - node.SpanStart, change.Span.Length).Insert(change.Span.Start - node.SpanStart, change.NewText);
            }
        }

        return text;
    }
}
