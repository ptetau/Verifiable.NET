using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Query;

/// <summary>One exported contract or rule.</summary>
internal sealed record ExportedContract(
    string Symbol,
    string Kind,
    string? Clause,
    string? Reason,
    string Text,
    string? ResultParameter,
    ExpressionSyntax? Guard,
    ExpressionSyntax? Expression,
    SemanticModel Model,
    string File,
    int Line,
    bool Technical = false);

/// <summary>
/// The contract export (requirement R2): every contract, constrained type and invariant in a stable,
/// documented JSON format (schema <c>verifiable-query/export@1</c>), each with its symbol, its predicate
/// as an expression tree, its reason and its clause. Consumers (the round trip back to ACE, SQL CHECK
/// constraints, UI messages, and change impact) read this instead of C#. The expression trees are built by
/// <c>ContractTreeBuilder</c>, the same code the cross-assembly contract metadata uses.
/// </summary>
internal static class ContractExport
{
    /// <summary>Default and largest page size when the export is printed.</summary>
    public const int DefaultLimit = 50;
    public const int MaxLimit = 1000;

    private static readonly string[] SpecMethods = ["Requires", "Ensures", "LoopInvariant", "Decreases", "RequiresWhen", "EnsuresWhen"];
    private static readonly string[] ClauseAttributes = ["TypeAlias", "Refined", "Invariant"];

    public static List<ExportedContract> Collect(Compilation compilation, string baseDirectory)
    {
        var list = new List<ExportedContract>();
        foreach (var tree in compilation.SyntaxTrees.Where(t => !t.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)))
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();

            foreach (var decl in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
            {
                var key = Key(decl);
                if (key is null) continue;
                foreach (var call in LeadingContractBlock.GetLeadingSpecCalls(decl, c => SpecMethodName(c) is not null))
                {
                    list.Add(FromSpecCall(key, call, model, baseDirectory));
                }
                // Loop invariants and termination measures live inside the body.
                foreach (var call in decl.DescendantNodes().OfType<InvocationExpressionSyntax>()
                             .Where(c => SpecMethodName(c) is "LoopInvariant" or "Decreases" &&
                                         c.Ancestors().Any(a => a is ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ForEachStatementSyntax)))
                {
                    list.Add(FromSpecCall(key, call, model, baseDirectory));
                }
            }

            foreach (var type in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                foreach (var attr in type.AttributeLists.SelectMany(l => l.Attributes).Where(a => IsClauseAttribute(a) && !a.Name.ToString().StartsWith("Invariant", StringComparison.Ordinal)))
                {
                    var isValid = (type as TypeDeclarationSyntax)?.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == "IsValid");
                    var (file, line) = Where(attr, baseDirectory);
                    list.Add(new ExportedContract(
                        type.Identifier.ValueText,
                        attr.Name is GenericNameSyntax g && g.Identifier.ValueText.StartsWith("Refined", StringComparison.Ordinal) ? "refined" : "typeAlias",
                        ClauseOfAttribute(attr, model),
                        FirstStringArg(attr),
                        isValid is null ? attr.ToString() : ContractTreeBuilder.OneLine(isValid.ToString()),
                        null,
                        null,
                        isValid is null ? null : BodyExpression(isValid),
                        model, file, line, IsTechnicalAttribute(attr, model)));
                }

                if (type is not TypeDeclarationSyntax tds) continue;
                foreach (var member in tds.Members)
                {
                    var inv = member.AttributeLists.SelectMany(l => l.Attributes)
                        .FirstOrDefault(a => IsClauseAttribute(a) && a.Name.ToString().StartsWith("Invariant", StringComparison.Ordinal));
                    if (inv is null) continue;
                    var (name, expr) = member switch
                    {
                        PropertyDeclarationSyntax p => (p.Identifier.ValueText, p.ExpressionBody?.Expression ?? GetterExpression(p)),
                        MethodDeclarationSyntax m => (m.Identifier.ValueText, BodyExpression(m)),
                        _ => ("?", (ExpressionSyntax?)null),
                    };
                    var (file, line) = Where(member, baseDirectory);
                    list.Add(new ExportedContract($"{type.Identifier.ValueText}.{name}", "invariant", ClauseOfAttribute(inv, model), FirstStringArg(inv),
                        ContractTreeBuilder.OneLine(member.ToString()), null, null, expr, model, file, line, IsTechnicalAttribute(inv, model)));
                }
            }
        }

        AddRecordClauses(list, compilation, baseDirectory);

        return list
            .OrderBy(c => c.Symbol, StringComparer.Ordinal)
            .ThenBy(c => c.File, StringComparer.Ordinal)
            .ThenBy(c => c.Line)
            .ThenBy(c => c.Kind, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The <c>[Clause("L1")]</c> attributes (requirement R1) on types, properties, fields and primary-constructor
    /// parameters, each as a contract of kind <c>clause</c> with no predicate.
    /// </summary>
    private static void AddRecordClauses(List<ExportedContract> list, Compilation compilation, string baseDirectory)
    {
        foreach (var tree in compilation.SyntaxTrees.Where(t => !t.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var attr in tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>().Where(IsClauseIdAttribute))
            {
                var id = ConstantString(model, attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null)?.Expression);
                if (id is null || id == "-") continue;

                var owner = attr.Parent?.Parent;
                var names = owner switch
                {
                    BaseTypeDeclarationSyntax t => new[] { TypePath(t) },
                    PropertyDeclarationSyntax p when p.Parent is BaseTypeDeclarationSyntax pt => new[] { TypePath(pt) + "." + p.Identifier.ValueText },
                    FieldDeclarationSyntax f when f.Parent is BaseTypeDeclarationSyntax ft => f.Declaration.Variables.Select(v => TypePath(ft) + "." + v.Identifier.ValueText).ToArray(),
                    ParameterSyntax { Parent.Parent: TypeDeclarationSyntax rt } prm => new[] { TypePath(rt) + "." + prm.Identifier.ValueText },
                    _ => Array.Empty<string>(),
                };
                var (file, line) = Where(attr, baseDirectory);
                foreach (var name in names)
                {
                    list.Add(new ExportedContract(name, "definition", id, null, ContractTreeBuilder.OneLine("[" + attr + "]"), null, null, null, model, file, line));
                }
            }
        }
    }

    private static bool IsClauseIdAttribute(AttributeSyntax attr)
    {
        var name = attr.Name switch
        {
            IdentifierNameSyntax i => i.Identifier.ValueText,
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            _ => string.Empty,
        };
        return name is "Clause" or "ClauseAttribute";
    }

    private static string TypePath(BaseTypeDeclarationSyntax type) =>
        string.Join(".", type.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText));

    private static ExportedContract FromSpecCall(string symbol, InvocationExpressionSyntax call, SemanticModel model, string baseDirectory)
    {
        var method = SpecMethodName(call)!;
        var isWhen = method is "RequiresWhen" or "EnsuresWhen";
        var guard = isWhen ? SpecCallArguments.Get(call, method, 0) : null;
        var body = SpecCallArguments.Get(call, method, isWhen ? 1 : 0);
        var because = SpecCallArguments.Get(call, method, SpecCallArguments.BecauseOrdinal(method));
        var reason = ConstantString(model, because);
        var clause = ConstantString(model, SpecCallArguments.Get(call, method, SpecCallArguments.ClauseOrdinal(method)));
        var technical = clause == "-";
        if (technical) clause = null;

        string? resultParam = null;
        if (body is SimpleLambdaExpressionSyntax sl) { resultParam = sl.Parameter.Identifier.ValueText; body = sl.ExpressionBody; }
        else if (body is ParenthesizedLambdaExpressionSyntax pl && pl.ParameterList.Parameters.Count == 1)
        {
            resultParam = pl.ParameterList.Parameters[0].Identifier.ValueText;
            body = pl.ExpressionBody;
        }

        var kind = method switch
        {
            "Requires" => "requires",
            "RequiresWhen" => "requires",
            "Ensures" => "ensures",
            "EnsuresWhen" => "ensures",
            "LoopInvariant" => "loopInvariant",
            _ => "decreases",
        };
        var (file, line) = Where(call, baseDirectory);
        return new ExportedContract(symbol, kind, clause, reason, ContractTreeBuilder.OneLine(call.ToString()), resultParam, guard, body, model, file, line, technical);
    }

    private static string? ConstantString(SemanticModel model, ExpressionSyntax? expr)
    {
        if (expr is null) return null;
        var value = model.GetConstantValue(expr);
        return value.HasValue ? value.Value as string : null;
    }

    private static bool IsTechnicalAttribute(AttributeSyntax attr, SemanticModel model) =>
        ConstantString(model, attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Clause")?.Expression) == "-";

    // "-" is the technical marker, not a clause ID.
    private static string? ClauseOfAttribute(AttributeSyntax attr, SemanticModel model) =>
        ConstantString(model, attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Clause")?.Expression) is { } id && id != "-" ? id : null;

    /// <summary>The <c>Spec</c> method name of a contract call, or null if the call is not one.</summary>
    private static string? SpecMethodName(InvocationExpressionSyntax inv)
    {
        if (inv.Expression is not MemberAccessExpressionSyntax ma ||
            ma.Expression.ToString() is not ("Spec" or "Verifiable.Contracts.Spec" or "global::Verifiable.Contracts.Spec"))
        {
            return null;
        }

        var id = ma.Name switch
        {
            GenericNameSyntax g => g.Identifier.ValueText,
            IdentifierNameSyntax i => i.Identifier.ValueText,
            _ => null,
        };
        return id is not null && SpecMethods.Contains(id) ? id : null;
    }

    private static bool IsClauseAttribute(AttributeSyntax attr)
    {
        var name = attr.Name switch
        {
            GenericNameSyntax g => g.Identifier.ValueText,
            IdentifierNameSyntax i => i.Identifier.ValueText,
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            _ => attr.Name.ToString(),
        };
        if (name.EndsWith("Attribute", StringComparison.Ordinal)) name = name.Substring(0, name.Length - "Attribute".Length);
        return ClauseAttributes.Contains(name);
    }

    /// <summary><c>Type.Method(int, string)</c>, with nested types joined by dots; null outside a type.</summary>
    private static string? Key(BaseMethodDeclarationSyntax member)
    {
        var name = member switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText + (m.TypeParameterList is null ? string.Empty : "`" + m.TypeParameterList.Parameters.Count),
            ConstructorDeclarationSyntax c => c.Identifier.ValueText,
            _ => null,
        };
        if (name is null) return null;
        var types = member.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText).ToList();
        if (types.Count == 0) return null;
        var parameters = string.Join(", ", member.ParameterList.Parameters.Select(p => p.Type?.NormalizeWhitespace().ToFullString() ?? "?"));
        return $"{string.Join(".", types)}.{name}({parameters})";
    }

    private static ExpressionSyntax? GetterExpression(PropertyDeclarationSyntax p)
    {
        var get = p.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        return get is null ? null : get.ExpressionBody?.Expression ?? SingleReturn(get.Body);
    }

    private static ExpressionSyntax? BodyExpression(MethodDeclarationSyntax m) => m.ExpressionBody?.Expression ?? SingleReturn(m.Body);

    private static ExpressionSyntax? SingleReturn(BlockSyntax? body) =>
        body?.Statements.Count == 1 && body.Statements[0] is ReturnStatementSyntax r ? r.Expression : null;

    private static string? FirstStringArg(AttributeSyntax attr) =>
        attr.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null && a.NameColon is null)?.Expression is LiteralExpressionSyntax lit &&
        lit.IsKind(SyntaxKind.StringLiteralExpression) ? lit.Token.ValueText : null;

    private static (string File, int Line) Where(SyntaxNode node, string baseDirectory)
    {
        var span = node.GetLocation().GetLineSpan();
        return (NormalizePath(span.Path, baseDirectory), span.StartLinePosition.Line + 1);
    }

    /// <summary>A path relative to <paramref name="baseDirectory"/> with forward slashes; a file outside it keeps only its name.</summary>
    internal static string NormalizePath(string? path, string baseDirectory)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        if (!Path.IsPathRooted(path)) return path!.Replace('\\', '/');

        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(baseDirectory);
        if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            root += Path.DirectorySeparatorChar;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(root, comparison) ? full.Substring(root.Length).Replace('\\', '/') : Path.GetFileName(full);
    }

    /// <summary>
    /// The export document (schema <c>verifiable-query/export@1</c>): fixed property order, <c>\n</c> line endings.
    /// With <paramref name="limit"/> at <see cref="int.MaxValue"/> it holds everything.
    /// </summary>
    public static string Document(IReadOnlyList<ExportedContract> contracts, int limit, int offset, string? writtenTo, string baseDirectory)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            var start = Math.Min(Math.Max(offset, 0), contracts.Count);
            var count = Math.Min(Math.Max(limit, 0), contracts.Count - start);
            w.WriteStartObject();
            w.WriteString("schema", "verifiable-query/export@1");
            w.WriteString("command", "export");
            w.WriteString("status", "proved");
            w.WriteNumber("exitCode", 0);
            StringOrNull(w, "file", writtenTo is null ? null : NormalizePath(writtenTo, baseDirectory));
            w.WriteStartArray("contracts");
            for (var i = start; i < start + count; i++)
            {
                var c = contracts[i];
                w.WriteStartObject();
                w.WriteString("symbol", c.Symbol);
                w.WriteString("kind", c.Kind);
                StringOrNull(w, "clause", c.Clause);
                StringOrNull(w, "reason", c.Reason);
                w.WriteString("text", c.Text);
                StringOrNull(w, "result", c.ResultParameter);
                w.WritePropertyName("guard");
                WriteNode(w, ContractTreeBuilder.Build(c.Model, c.Guard, c.ResultParameter));
                w.WritePropertyName("expr");
                WriteNode(w, ContractTreeBuilder.Build(c.Model, c.Expression, c.ResultParameter));
                w.WriteString("file", c.File);
                w.WriteNumber("line", c.Line);
                var dependencies = ContractDependencies.Build(c.Model, c.Guard, c.Expression);
                if (dependencies.Count > 0)
                {
                    w.WritePropertyName("dependencies");
                    WriteNode(w, dependencies);
                }
                if (c.Technical) w.WriteBoolean("technical", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("page");
            w.WriteNumber("offset", start);
            w.WriteNumber("limit", Math.Min(limit, MaxLimit));
            w.WriteNumber("returned", count);
            w.WriteNumber("total", contracts.Count);
            StringOrNull(w, "nextCursor", start + count < contracts.Count ? "o" + (start + count).ToString(CultureInfo.InvariantCulture) : null);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan).Replace("\r\n", "\n");
    }

    private static void StringOrNull(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }

    private static void WriteNode(Utf8JsonWriter w, object? value)
    {
        switch (value)
        {
            case null:
                w.WriteNullValue();
                break;
            case string s:
                w.WriteStringValue(s);
                break;
            case ContractJsonObject o:
                w.WriteStartObject();
                foreach (var kv in o.Items)
                {
                    w.WritePropertyName(kv.Key);
                    WriteNode(w, kv.Value);
                }
                w.WriteEndObject();
                break;
            case List<object?> list:
                w.WriteStartArray();
                foreach (var item in list) WriteNode(w, item);
                w.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException("Unsupported JSON value: " + value.GetType().Name);
        }
    }
}
