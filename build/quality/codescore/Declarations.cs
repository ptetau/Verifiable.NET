using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Codescore;

/// <summary>What a row of the report is.</summary>
internal enum FunctionKind { Method, LocalFunction, Other, TopLevel }

/// <summary>One function of a file: a method, a local function, an accessor, an initializer with a lambda, or the top-level statements.</summary>
/// <param name="Name">The qualified name, for example <c>Type.Method.Local</c>.</param>
/// <param name="Signature">The parameter types, to tell overloads apart.</param>
/// <param name="MinArgs">The least number of arguments that a call can give.</param>
/// <param name="MaxArgs">The most, or <see cref="int.MaxValue"/> with a <c>params</c> array.</param>
/// <param name="TypeName">The name of the type that holds the function, if any.</param>
/// <param name="Roots">The nodes that hold its code: a block, an expression, or the top-level statements.</param>
/// <param name="SpanNodes">The nodes from the first line of the function to its last.</param>
internal sealed record FunctionDecl(
    string Name, IReadOnlyList<string> Signature, int MinArgs, int MaxArgs, FunctionKind Kind, string? TypeName,
    IReadOnlyList<SyntaxNode> Roots, IReadOnlyList<SyntaxNode> SpanNodes, int Line, int EndLine)
{
    public string SignatureText => string.Join(", ", Signature);

    public string SimpleName => Name[(Name.LastIndexOf('.') + 1)..];

    /// <summary>The name to show: with the parameter types when the file has more than one function of that name.</summary>
    public string Label(int sameName) => sameName > 1 ? $"{Name}({SignatureText})" : Name;
}

/// <summary>A file with a syntax error. The scorer gives no numbers for it.</summary>
internal sealed class UnparsedException(string message) : Exception(message);

internal static class Declarations
{
    public const string TopLevel = "<top-level>";

    private static readonly CSharpParseOptions Options = new(LanguageVersion.Preview);

    public static SyntaxNode Parse(string text, string path)
    {
        var tree = CSharpSyntaxTree.ParseText(SourceText.From(text), Options, path);
        var error = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
        {
            var line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
            throw new UnparsedException($"{path}:{line}: syntax error ({error.Id}); no method of this file is scored");
        }
        return tree.GetRoot();
    }

    /// <summary>Each function of a file that is not a local function. <see cref="WithLocals"/> adds those.</summary>
    public static List<FunctionDecl> Members(SyntaxNode root)
    {
        var found = new List<FunctionDecl>();
        var top = new List<SyntaxNode>();
        Visit(root, string.Empty, null, found, top);
        if (top.Count > 0)
        {
            found.Add(Make(top[0], TopLevel, null, top, FunctionKind.TopLevel, top));
        }
        return found;
    }

    /// <summary>A function and each local function in it, at any depth.</summary>
    public static List<FunctionDecl> WithLocals(FunctionDecl decl)
    {
        var all = new List<FunctionDecl> { decl };
        foreach (var root in decl.Roots)
        {
            foreach (var local in root.DescendantNodes(n => n is not (LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax))
                         .OfType<LocalFunctionStatementSyntax>())
            {
                all.AddRange(WithLocals(Make(local, $"{decl.Name}.{local.Identifier.ValueText}", decl.TypeName)));
            }
        }
        return all;
    }

    private static void Visit(SyntaxNode node, string prefix, string? typeName, List<FunctionDecl> found, List<SyntaxNode> top)
    {
        foreach (var child in node.ChildNodes())
        {
            switch (child)
            {
                case BaseTypeDeclarationSyntax type:
                    Visit(type, $"{prefix}{type.Identifier.ValueText}.", type.Identifier.ValueText, found, top);
                    break;
                case BaseNamespaceDeclarationSyntax:
                    Visit(child, prefix, typeName, found, top);
                    break;
                case BaseMethodDeclarationSyntax method:
                    found.Add(Make(method, prefix + NameOf(method), typeName));
                    break;
                case BasePropertyDeclarationSyntax property:
                    AddProperty(property, prefix, typeName, found);
                    break;
                case BaseFieldDeclarationSyntax field:
                    AddInitializers(field, prefix, typeName, found);
                    break;
                case GlobalStatementSyntax:
                    top.Add(child);
                    break;
            }
        }
    }

    private static void AddProperty(BasePropertyDeclarationSyntax owner, string prefix, string? typeName, List<FunctionDecl> found)
    {
        var name = prefix + owner switch
        {
            PropertyDeclarationSyntax p => p.Identifier.ValueText,
            EventDeclarationSyntax e => e.Identifier.ValueText,
            _ => "this[]",
        };
        var arrow = (owner as PropertyDeclarationSyntax)?.ExpressionBody ?? (owner as IndexerDeclarationSyntax)?.ExpressionBody;
        var initializer = (owner as PropertyDeclarationSyntax)?.Initializer;
        if (arrow is not null)
        {
            found.Add(Make(owner, name, typeName, [arrow]));
        }
        else if (initializer is not null && HasLambda(initializer))
        {
            found.Add(Make(owner, name, typeName, [initializer]));
        }
        foreach (var accessor in owner.AccessorList?.Accessors ?? [])
        {
            if (accessor.Body is not null || accessor.ExpressionBody is not null)
            {
                found.Add(Make(accessor, $"{name}.{accessor.Keyword.ValueText}", typeName));
            }
        }
    }

    private static void AddInitializers(BaseFieldDeclarationSyntax field, string prefix, string? typeName, List<FunctionDecl> found)
    {
        foreach (var variable in field.Declaration.Variables)
        {
            if (variable.Initializer is not null && HasLambda(variable.Initializer))
            {
                found.Add(Make(variable, prefix + variable.Identifier.ValueText, typeName, [variable]));
            }
        }
    }

    private static bool HasLambda(SyntaxNode node) => node.DescendantNodes().Any(n => n is AnonymousFunctionExpressionSyntax);

    private static string NameOf(BaseMethodDeclarationSyntax method) => method switch
    {
        MethodDeclarationSyntax m => m.Identifier.ValueText,
        ConstructorDeclarationSyntax c => c.Identifier.ValueText,
        DestructorDeclarationSyntax d => "~" + d.Identifier.ValueText,
        OperatorDeclarationSyntax o => "operator" + o.OperatorToken.Text,
        ConversionOperatorDeclarationSyntax c => "operator " + c.Type,
        _ => method.Kind().ToString(),
    };

    private static FunctionDecl Make(
        SyntaxNode node, string name, string? typeName, IReadOnlyList<SyntaxNode>? roots = null,
        FunctionKind? kind = null, IReadOnlyList<SyntaxNode>? spanNodes = null)
    {
        var parameters = node switch
        {
            BaseMethodDeclarationSyntax m => m.ParameterList.Parameters,
            LocalFunctionStatementSyntax l => l.ParameterList.Parameters,
            IndexerDeclarationSyntax i => i.ParameterList.Parameters,
            _ => default,
        };
        var span = spanNodes ?? [node];
        var required = parameters.Count(p => p.Default is null && !p.Modifiers.Any(SyntaxKind.ParamsKeyword));
        var open = parameters.Any(p => p.Modifiers.Any(SyntaxKind.ParamsKeyword));
        return new FunctionDecl(
            name,
            [.. parameters.Select(p => string.Concat((p.Type?.ToString() ?? string.Empty).Where(c => !char.IsWhiteSpace(c))))],
            required,
            open ? int.MaxValue : parameters.Count,
            kind ?? node switch
            {
                MethodDeclarationSyntax => FunctionKind.Method,
                LocalFunctionStatementSyntax => FunctionKind.LocalFunction,
                _ => FunctionKind.Other,
            },
            typeName,
            roots ?? BodyOf(node),
            span,
            LineOf(span[0], end: false),
            LineOf(span[^1], end: true));
    }

    private static IReadOnlyList<SyntaxNode> BodyOf(SyntaxNode node)
    {
        SyntaxNode? body = node switch
        {
            BaseMethodDeclarationSyntax m => (SyntaxNode?)m.Body ?? m.ExpressionBody,
            LocalFunctionStatementSyntax l => (SyntaxNode?)l.Body ?? l.ExpressionBody,
            AccessorDeclarationSyntax a => (SyntaxNode?)a.Body ?? a.ExpressionBody,
            _ => null,
        };
        return body is null ? [] : [body];
    }

    private static int LineOf(SyntaxNode node, bool end)
    {
        var span = node.SyntaxTree.GetLineSpan(node.Span);
        return (end ? span.EndLinePosition.Line : span.StartLinePosition.Line) + 1;
    }
}
