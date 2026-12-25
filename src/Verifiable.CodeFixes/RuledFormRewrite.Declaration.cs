using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Verifiable.CodeFixes;

/// <summary>A positional record written with an explicit constructor and get-only properties.</summary>
internal sealed partial class RuledFormRewrite
{
    private const string JsonNamespace = "System.Text.Json.Serialization";

    /// <summary>What the record's XML comment says of each parameter, by name.</summary>
    private readonly ImmutableDictionary<string, string>.Builder _docs = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    private bool WriteConstructor(Compilation compilation, Uses uses)
    {
        var record = _positional!;
        var source = record.SyntaxTree.GetText(_cancel);
        var line = NewLine(source);
        var indent = Indent(source, record.Modifiers.Count > 0 ? record.Modifiers[0].SpanStart : record.Keyword.SpanStart);
        foreach (var constructor in _type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared))
        {
            if (constructor.DeclaringSyntaxReferences[0].GetSyntax(_cancel) is ConstructorDeclarationSyntax other &&
                !ChainIsSafe(constructor, other, uses))
            {
                return false;
            }
        }

        if (MoveDocs(record, source) is not { } documented)
        {
            return false;
        }

        var layout = new Layout(indent, line);
        var assignments = new StringBuilder();
        var properties = new StringBuilder();
        if (WriteParts(record, source, documented, layout, assignments, properties) is not { } parameters)
        {
            return false;
        }

        var members = new StringBuilder();
        if (documented)
        {
            WriteConstructorDocs(members, layout);
        }

        MoveMethodAttributes(record, members, layout);
        AddJsonConstructor(compilation, record, members, indent + "    ", line);
        var joined = string.Join(", ", parameters);
        if (joined.Length > 90)
        {
            joined = line + indent + "        " + string.Join("," + line + indent + "        ", parameters);
        }

        members.Append(indent).Append("    public ").Append(record.Identifier.Text).Append('(').Append(joined).Append(')').Append(line)
            .Append(indent).Append("    {").Append(line)
            .Append(assignments)
            .Append(indent).Append("        ").Append(Check).Append(line)
            .Append(indent).Append("    }").Append(line).Append(line)
            .Append(properties);
        Place(record, source, members.ToString(), indent, line);
        return true;
    }

    /// <summary>Writes the assignment and the property of each part; answers the constructor's parameters.</summary>
    private List<string>? WriteParts(
        TypeDeclarationSyntax record, SourceText source, bool documented, Layout layout, StringBuilder assignments, StringBuilder properties)
    {
        var parameters = new List<string>();
        var comments = Comments(record.ParameterList!, source);
        for (var i = 0; i < _parts.Count; i++)
        {
            if (WritePart(Renamed(record.ParameterList!.Parameters[i]), _parts[i], layout, assignments) is not { } part)
            {
                return null;
            }

            parameters.Add(part.Parameter);
            WriteProperty(properties, _parts[i].Symbol, part, comments[i], documented, layout);
        }

        return parameters;
    }

    /// <summary>A <c>[method:]</c> attribute on the record is one on its primary constructor.</summary>
    private void MoveMethodAttributes(TypeDeclarationSyntax record, StringBuilder members, Layout layout)
    {
        foreach (var list in record.AttributeLists.Where(l => string.Equals(l.Target?.Identifier.ValueText, "method", StringComparison.Ordinal)))
        {
            members.Append(layout.Margin).Append("    ").Append(list.WithTarget(null).WithoutTrivia().ToString()).Append(layout.Eol);
            Edit(record.SyntaxTree, list.FullSpan, "");
        }
    }

    /// <summary>The indentation of the type and the line ending of its file.</summary>
    private readonly record struct Layout(string Margin, string Eol);

    /// <summary>
    /// The constructor parameter for one positional parameter, with what goes on its property; adds its assignment. Null
    /// where an attribute has a target that cannot be moved.
    /// </summary>
    private static (string Parameter, string Property, string Type, string Attributes)? WritePart(
        ParameterSyntax syntax, (IParameterSymbol Symbol, string Name) part, Layout layout, StringBuilder assignments)
    {
        var onParameter = new StringBuilder();
        var onProperty = new StringBuilder();
        foreach (var list in syntax.AttributeLists)
        {
            switch (list.Target?.Identifier.ValueText)
            {
                case null or "param":
                    onParameter.Append(list).Append(' ');
                    break;
                case "property":
                    onProperty.Append(layout.Margin).Append("    ").Append(list.WithTarget(null).ToString()).Append(layout.Eol);
                    break;
                case "field":
                    onProperty.Append(layout.Margin).Append("    ").Append(list).Append(layout.Eol);
                    break;
                default:
                    return null;
            }
        }

        var (symbol, name) = part;
        var modifiers = string.Concat(syntax.Modifiers.Select(m => m.Text + " "));
        var property = Escaped(symbol.Name);
        assignments.Append(layout.Margin).Append("        ").Append(string.Equals(property, name, StringComparison.Ordinal) ? "this." : "").Append(property)
            .Append(" = ").Append(name).Append(';').Append(layout.Eol);
        return ($"{onParameter}{modifiers}{syntax.Type} {name}{(syntax.Default is { } d ? " " + d.ToString() : "")}",
            property, syntax.Type!.ToString(), onProperty.ToString());
    }

    private static string Escaped(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private void WriteProperty(
        StringBuilder properties, IParameterSymbol symbol, (string Parameter, string Property, string Type, string Attributes) part,
        List<string> comments, bool documented, Layout layout)
    {
        foreach (var comment in comments)
        {
            properties.Append(layout.Margin).Append("    ").Append(comment).Append(layout.Eol);
        }

        if (documented)
        {
            var text = _docs.TryGetValue(symbol.Name, out var doc) ? Paramref(doc, n => $"<c>{n}</c>") : $"The {symbol.Name}.";
            properties.Append(layout.Margin).Append("    /// <summary>").Append(text).Append("</summary>").Append(layout.Eol);
        }

        properties.Append(part.Attributes).Append(layout.Margin).Append("    public ").Append(part.Type).Append(' ').Append(part.Property)
            .Append(" { get; }").Append(layout.Eol);
    }

    private void WriteConstructorDocs(StringBuilder members, Layout layout)
    {
        members.Append(layout.Margin).Append("    /// <summary>Creates the value.</summary>").Append(layout.Eol);
        foreach (var (symbol, name) in _parts.Where(p => _docs.ContainsKey(p.Symbol.Name)))
        {
            var text = Paramref(_docs[symbol.Name], n => $"<paramref name=\"{CamelCase(n).TrimStart('@')}\"/>");
            members.Append(layout.Margin).Append("    /// <param name=\"").Append(name.TrimStart('@')).Append("\">").Append(text)
                .Append("</param>").Append(layout.Eol);
        }
    }

    private void Place(TypeDeclarationSyntax record, SourceText source, string members, string indent, string line)
    {
        var list = record.ParameterList!;
        Edit(record.SyntaxTree, list.Span, "");
        if (record.OpenBraceToken.IsKind(SyntaxKind.None))
        {
            var head = source.ToString(TextSpan.FromBounds(0, record.SemicolonToken.SpanStart)).TrimEnd().Length;
            Edit(record.SyntaxTree, TextSpan.FromBounds(Math.Max(head, list.Span.End), record.SemicolonToken.Span.End), $"{line}{indent}{{{line}{members}{indent}}}");
            return;
        }

        var brace = record.OpenBraceToken.Span.End;
        var rest = source.Lines.GetLineFromPosition(brace);
        if (source.ToString(TextSpan.FromBounds(brace, rest.End)).Trim().Length == 0)
        {
            Edit(record.SyntaxTree, new TextSpan(rest.EndIncludingLineBreak, 0), record.Members.Count > 0 ? members + line : members);
        }
        else
        {
            Edit(record.SyntaxTree, new TextSpan(brace, 0), line + members + indent);
        }
    }

    /// <summary>
    /// Takes the <c>param</c> elements out of the record's XML comment into <see cref="_docs"/>: they would name no
    /// parameter there. Answers whether there is a comment, or null where one cannot be moved.
    /// </summary>
    private bool? MoveDocs(TypeDeclarationSyntax record, SourceText source)
    {
        var documented = false;
        var start = record.FullSpan.Start;
        SyntaxNodeOrToken first = record.AttributeLists.Count > 0 ? record.AttributeLists[0]
            : record.ChildNodesAndTokens().First(n => !n.IsKind(SyntaxKind.AttributeList));
        var leading = source.ToString(TextSpan.FromBounds(start, first.SpanStart));
        if (!leading.Contains("///"))
        {
            return leading.Contains("/**") ? null : false;
        }

        documented = true;
        var rest = leading;
        foreach (Match match in Regex.Matches(leading, @"^[ \t]*///[ \t]*<param\s+name=""(?<name>\w+)""\s*>(?<text>(?:(?!</param>).)*)</param>[ \t]*\r?\n", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.ExplicitCapture, Patience))
        {
            _docs[match.Groups["name"].Value] = Regex.Replace(match.Groups["text"].Value, @"\r?\n[ \t]*///[ \t]?", " ", RegexOptions.None, Patience).Trim();
            Edit(record.SyntaxTree, new TextSpan(start + match.Index, match.Length), "");
            rest = rest.Replace(match.Value, "");
        }

        return rest.Contains("<param ") || rest.Contains("<paramref ") ? null : documented;
    }

    private static string Paramref(string text, Func<string, string> replacement) =>
        Regex.Replace(
            text, @"<paramref\s+name=""(?<name>\w+)""\s*/>", m => replacement(m.Groups["name"].Value), RegexOptions.ExplicitCapture, Patience);

    /// <summary>The comments of the parameter list outside its parameters, each with the parameter it stands by.</summary>
    private static List<string>[] Comments(ParameterListSyntax list, SourceText source)
    {
        var result = list.Parameters.Select(_ => new List<string>()).ToArray();
        int LineOf(int position) => source.Lines.GetLineFromPosition(position).LineNumber;
        foreach (var trivia in list.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)))
        {
            if (result.Length == 0 || list.Parameters.Any(p => p.Span.Contains(trivia.Span)))
            {
                continue;
            }

            var before = list.Parameters.LastOrDefault(p => p.Span.End <= trivia.SpanStart);
            var index = before is null ? 0 : list.Parameters.IndexOf(before);
            if (before is not null && LineOf(before.Span.End) != LineOf(trivia.SpanStart) && index + 1 < result.Length)
            {
                index++;
            }

            result[index].Add(trivia.ToString());
        }

        return result;
    }

    /// <summary>Whether the JSON namespace's directive is written before <paramref name="directive"/>.</summary>
    private static bool GoesAfterJson(UsingDirectiveSyntax directive)
    {
        if (!directive.StaticKeyword.IsKind(SyntaxKind.None) || directive.Alias is not null)
        {
            return true;
        }

        var name = directive.Name!.ToString();
        return !name.StartsWith("System", StringComparison.Ordinal) || string.CompareOrdinal(name, JsonNamespace) > 0;
    }

    /// <summary>A struct is read back from JSON through its parameterless constructor unless another is marked.</summary>
    private void AddJsonConstructor(Compilation compilation, TypeDeclarationSyntax record, StringBuilder members, string indent, string line)
    {
        if (!_type.IsValueType || members.ToString().Contains("JsonConstructor") ||
            compilation.GetTypeByMetadataName(JsonNamespace + ".JsonConstructorAttribute") is null)
        {
            return;
        }

        var model = compilation.GetSemanticModel(record.SyntaxTree);
        var found = model.LookupNamespacesAndTypes(record.SpanStart, name: "JsonConstructorAttribute");
        var name = "JsonConstructor";
        if (found.Length == 0 && record.SyntaxTree.GetRoot(_cancel) is CompilationUnitSyntax { Usings.Count: > 0 } unit)
        {
            // In order: System namespaces first, then by name, and before static usings and aliases.
            var next = unit.Usings.FirstOrDefault(u => u.GlobalKeyword.IsKind(SyntaxKind.None) && GoesAfterJson(u));
            Edit(record.SyntaxTree, new TextSpan(next?.SpanStart ?? unit.Usings.Last().FullSpan.End, 0), $"using {JsonNamespace};{line}");
        }
        else if (found.Length != 1 || !string.Equals(found[0].ContainingNamespace.ToDisplayString(), JsonNamespace, StringComparison.Ordinal))
        {
            name = JsonNamespace + ".JsonConstructor";
        }

        members.Append(indent).Append('[').Append(name).Append(']').Append(line);
    }
}
