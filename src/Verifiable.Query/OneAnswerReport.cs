using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Query;

/// <summary>
/// Builds the <c>verifiable-query one-answer</c> JSON report (requirement R5): for each procedure, whether its
/// contract fixes one answer. It runs the same check as the <c>VER410</c> build option.
/// </summary>
internal static class OneAnswerReport
{
    internal sealed record Result(string Json, bool HasOpen, bool HasInconclusive);

    public static Result Build(CSharpCompilation compilation, string? symbolPattern, string? z3Path, int timeoutMs)
    {
        var filter = symbolPattern is null ? null : ToRegex(symbolPattern);
        var methods = new List<IMethodSymbol>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree)) continue;
            var model = compilation.GetSemanticModel(tree);
            foreach (var d in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(d) is IMethodSymbol m && OneAnswerCheck.IsCandidate(m))
                {
                    methods.Add(m);
                }
            }
        }

        var outcomes = methods
            .Select(m => (Method: m, Name: $"{m.ContainingType?.Name}.{m.Name}"))
            .Where(x => filter is null || filter.IsMatch(x.Name))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => OneAnswerCheck.Check(compilation, x.Method, z3Path, timeoutMs))
            .ToList();

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            foreach (var o in outcomes)
            {
                w.WriteStartObject();
                w.WriteString("symbol", o.Symbol);
                w.WriteString("status", Word(o.Status));
                if (o.Reason is not null) w.WriteString("reason", o.Reason);
                if (o.Result1 is not null && o.Result2 is not null)
                {
                    w.WriteStartObject("input");
                    foreach (var kv in o.Input) w.WriteString(kv.Key, kv.Value);
                    w.WriteEndObject();
                    w.WriteStartArray("results");
                    w.WriteStringValue(o.Result1);
                    w.WriteStringValue(o.Result2);
                    w.WriteEndArray();
                }
                if (o.Clauses.Count > 0)
                {
                    w.WriteStartArray("clauses");
                    foreach (var c in o.Clauses) w.WriteStringValue(c);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        return new Result(Encoding.UTF8.GetString(ms.ToArray()), outcomes.Any(o => o.Status == OneAnswerStatus.Open), outcomes.Any(o => o.Status == OneAnswerStatus.Inconclusive));
    }

    public static string Word(OneAnswerStatus s) => s switch
    {
        OneAnswerStatus.Fixed => "fixed",
        OneAnswerStatus.Open => "open",
        OneAnswerStatus.OpenAllowed => "openAllowed",
        OneAnswerStatus.Inconclusive => "inconclusive",
        _ => "noContract",
    };

    /// <summary>A pattern is a substring, or a glob with <c>*</c> and <c>?</c>.</summary>
    private static Regex ToRegex(string pattern) =>
        pattern.IndexOfAny(['*', '?']) < 0
            ? new Regex(Regex.Escape(pattern), RegexOptions.CultureInvariant)
            : new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.CultureInvariant);
}
