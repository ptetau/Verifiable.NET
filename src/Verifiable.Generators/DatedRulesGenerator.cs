using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Verifiable.Generators;

/// <summary>
/// Requirement R6: rules and values that change on a date.
/// <list type="bullet">
/// <item>A value table — <c>[ValueTable("2026-01-01", 100)]</c> rows on a static partial class, each from a
/// date (inclusive) until the next row or its <c>To</c> — becomes <c>Name.For(DateOnly date)</c>, whose
/// contracts give the value for each range. A gap or overlap between ranges is VER204 / VER205, naming the
/// dates.</item>
/// <item>Methods marked <c>[EffectiveFrom("yyyy-MM-dd", Rule = "Fee")]</c> in a static partial class are
/// versions of one rule, each proved on its own; a dispatcher <c>Fee(DateOnly asOf, ...)</c> calls the one
/// in force. Duplicate dates or differing signatures are VER207.</item>
/// </list>
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class DatedRulesGenerator : IIncrementalGenerator
{
    private static readonly string[] SupportedTypes = ["int", "long", "decimal", "double", "bool", "string"];

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var tables = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && c.AttributeLists.SelectMany(l => l.Attributes).Any(IsValueTableName),
                static (ctx, _) => (Symbol: ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node) as INamedTypeSymbol, Syntax: (ClassDeclarationSyntax)ctx.Node))
            .Where(static t => t.Symbol is not null);
        context.RegisterSourceOutput(tables, static (spc, t) => EmitTable(spc, t.Symbol!, t.Syntax));

        var versions = context.SyntaxProvider.ForAttributeWithMetadataName(
                "Verifiable.Contracts.EffectiveFromAttribute",
                static (node, _) => node is MethodDeclarationSyntax,
                static (ctx, _) => (Method: (IMethodSymbol)ctx.TargetSymbol, Syntax: (MethodDeclarationSyntax)ctx.TargetNode))
            .Collect();
        context.RegisterSourceOutput(versions, static (spc, all) => EmitDispatchers(spc, all));
    }

    private static bool IsValueTableName(AttributeSyntax a)
    {
        var name = a.Name switch
        {
            GenericNameSyntax g => g.Identifier.ValueText,
            IdentifierNameSyntax i => i.Identifier.ValueText,
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            _ => a.Name.ToString(),
        };
        return name is "ValueTable" or "ValueTableAttribute";
    }

    /// <summary>One row: its range, its value as a C# literal and as text, and where it was declared.</summary>
    internal sealed record Row(DateTime From, DateTime? To, string Literal, string Text, Location Location, int Number);

    /// <summary>Gaps and overlaps between consecutive ranges, as (isGap, message, row the problem is reported on).</summary>
    internal static List<(bool Gap, string Message, Row At)> Problems(IReadOnlyList<Row> rows)
    {
        var problems = new List<(bool, string, Row)>();
        for (var i = 0; i + 1 < rows.Count; i++)
        {
            var a = rows[i];
            var b = rows[i + 1];
            if (a.From == b.From) { problems.Add((false, $"Two rows start on {D(a.From)}.", b)); continue; }
            if (a.To is not { } end) continue; // a row with no `To` runs until the next row starts
            if (end >= b.From) problems.Add((false, $"The range {D(a.From)}..{D(end)} overlaps the range starting {D(b.From)}.", b));
            else if (end.AddDays(1) < b.From) problems.Add((true, $"No value applies from {D(end.AddDays(1))} to {D(b.From.AddDays(-1))}.", b));
        }
        return problems;
    }

    private static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string InferType(TypedConstant value) => value.Value switch
    {
        int => "int",
        long => "long",
        double or float => "double",
        bool => "bool",
        string => "string",
        _ => "?",
    };

    /// <summary>The value as a literal of <paramref name="type"/>, or null if it does not fit.</summary>
    private static string? ToLiteral(string type, object? value)
    {
        string Num(IFormattable f) => f.ToString(null, CultureInfo.InvariantCulture);
        return (type, value) switch
        {
            ("int", int i) => Num(i),
            ("long", int i) => Num(i) + "L",
            ("long", long l) => Num(l) + "L",
            ("decimal", int i) => Num(i) + "m",
            ("decimal", long l) => Num(l) + "m",
            ("decimal", double d) => d.ToString("R", CultureInfo.InvariantCulture) + "m",
            ("decimal", string t) when decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var m) => Num(m) + "m",
            ("double", int i) => Num(i) + "d",
            ("double", double d) => d.ToString("R", CultureInfo.InvariantCulture) + "d",
            ("bool", bool b) => b ? "true" : "false",
            ("string", string t) => SymbolDisplay.FormatLiteral(t, quote: true),
            _ => null,
        };
    }

    private static void EmitTable(SourceProductionContext spc, INamedTypeSymbol type, ClassDeclarationSyntax syntax)
    {
        var name = type.Name;
        var loc = syntax.Identifier.GetLocation();
        void Fail(Location at, string message) => spc.ReportDiagnostic(Diagnostic.Create(GeneratorDescriptors.InvalidValueTable, at, $"Value table `{name}`: {message}"));

        var attrs = type.GetAttributes()
            .Where(a => a.AttributeClass is { } c && c.ContainingNamespace?.ToDisplayString() == "Verifiable.Contracts" && c.Name == "ValueTableAttribute")
            .ToList();
        if (attrs.Count == 0) return;
        if (!type.IsStatic || !syntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
        {
            Fail(loc, "put the rows on a `static partial class`, so the lookup can be generated beside them.");
            return;
        }
        if (type.ContainingType is not null) { Fail(loc, "the class must not be nested."); return; }

        var generic = attrs.Select(a => a.AttributeClass!).Where(c => c.IsGenericType).Select(c => c.TypeArguments[0].ToDisplayString()).Distinct().ToList();
        if (generic.Count > 1 || (generic.Count == 1 && attrs.Any(a => !a.AttributeClass!.IsGenericType)))
        {
            Fail(loc, "every row must give the same value type.");
            return;
        }

        var valueType = generic.Count == 1 ? generic[0] : InferType(attrs[0].ConstructorArguments[1]);
        if (!SupportedTypes.Contains(valueType))
        {
            Fail(loc, $"values of type `{valueType}` are not supported; use {string.Join(", ", SupportedTypes)}.");
            return;
        }

        var rows = new List<Row>();
        foreach (var attr in attrs)
        {
            var at = attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? loc;
            var fromText = attr.ConstructorArguments[0].Value as string;
            if (!DateTime.TryParseExact(fromText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from))
            {
                Fail(at, $"`{fromText}` is not a yyyy-MM-dd date.");
                return;
            }

            DateTime? to = null;
            var toArg = attr.NamedArguments.FirstOrDefault(n => n.Key == "To").Value;
            if (toArg.Value is string toText)
            {
                if (!DateTime.TryParseExact(toText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                {
                    Fail(at, $"`{toText}` is not a yyyy-MM-dd date.");
                    return;
                }
                if (t < from) { Fail(at, $"`To` {toText} is before `from` {fromText}."); return; }
                to = t;
            }

            var raw = attr.ConstructorArguments[1];
            var literal = ToLiteral(valueType, raw.Value);
            if (literal is null)
            {
                Fail(at, $"the value `{raw.ToCSharpString()}` is not a {valueType}.");
                return;
            }
            rows.Add(new Row(from, to, literal, raw.Value is string sv ? sv : Convert.ToString(raw.Value, CultureInfo.InvariantCulture) ?? string.Empty, at, 0));
        }

        rows = rows.OrderBy(r => r.From).Select((r, i) => r with { Number = i + 1 }).ToList();
        foreach (var (gap, message, at) in Problems(rows))
        {
            spc.ReportDiagnostic(Diagnostic.Create(gap ? GeneratorDescriptors.ValueTableGap : GeneratorDescriptors.ValueTableOverlap, at.Location, $"Value table `{name}`: {message}"));
        }
        // The lookup is still generated, so code that uses it compiles and the gap or overlap above is
        // what fails the build.

        var first = rows[0];
        var last = rows[rows.Count - 1];
        var hasVerifiable = type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Verifiable.Contracts.VerifiableAttribute");
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        if (!type.ContainingNamespace.IsGlobalNamespace) sb.AppendLine($"namespace {type.ContainingNamespace.ToDisplayString()};");
        sb.AppendLine();
        if (!hasVerifiable) sb.AppendLine("[global::Verifiable.Contracts.Verifiable]");
        sb.AppendLine($"static partial class {name}");
        sb.AppendLine("{");
        sb.AppendLine($"    /// <summary>The <see cref=\"global::System.DateOnly.DayNumber\"/> of the first day the table covers ({D(first.From)}).</summary>");
        sb.AppendLine($"    public const int FirstDayNumber = {DayNumber(first.From)};");
        if (last.To is { } lastTo)
        {
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>The <see cref=\"global::System.DateOnly.DayNumber\"/> of the last day the table covers ({D(lastTo)}).</summary>");
            sb.AppendLine($"    public const int LastDayNumber = {DayNumber(lastTo)};");
        }
        sb.AppendLine();
        sb.AppendLine($"    /// <summary>The value of {name} in force on <paramref name=\"date\"/>.</summary>");
        sb.AppendLine($"    public static {valueType} For(global::System.DateOnly date)");
        sb.AppendLine("    {");
        var cover = last.To is null
            ? "date.DayNumber >= FirstDayNumber"
            : "date.DayNumber >= FirstDayNumber && date.DayNumber <= LastDayNumber";
        var coverText = last.To is null ? $"on or after {D(first.From)}" : $"from {D(first.From)} to {D(last.To.Value)}";
        sb.AppendLine($"        global::Verifiable.Contracts.Spec.Requires({cover}, \"The table covers dates {coverText}.\");");
        // One postcondition per row, so callers know the value for each range (proofs are modular).
        for (var i = 0; i < rows.Count; i++)
        {
            var lo = $"date.DayNumber >= {DayNumber(rows[i].From)}";
            var hi = i + 1 < rows.Count ? $" && date.DayNumber < {DayNumber(rows[i + 1].From)}" : string.Empty;
            var range = i + 1 < rows.Count ? $"{D(rows[i].From)} to {D(rows[i + 1].From.AddDays(-1))}" : $"from {D(rows[i].From)}";
            sb.AppendLine($"        global::Verifiable.Contracts.Spec.EnsuresWhen<{valueType}>({lo}{hi}, r => r == {rows[i].Literal}, \"{name} is {rows[i].Text.Replace("\"", "'")} {range}.\");");
        }
        for (var i = rows.Count - 1; i >= 1; i--)
        {
            sb.AppendLine($"        if (date.DayNumber >= {DayNumber(rows[i].From)}) return {rows[i].Literal}; // from {D(rows[i].From)}");
        }
        sb.AppendLine($"        return {first.Literal}; // from {D(first.From)}");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        spc.AddSource($"{name}.ValueTable.g.cs", sb.ToString());
    }

    private static int DayNumber(DateTime d) => (int)(d.Date - DateTime.MinValue.Date).TotalDays;

    private static void EmitDispatchers(SourceProductionContext spc, ImmutableArray<(IMethodSymbol Method, MethodDeclarationSyntax Syntax)> all)
    {
        var groups = all
            .Select(v => (v.Method, v.Syntax, Attr: v.Method.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == "Verifiable.Contracts.EffectiveFromAttribute")))
            .GroupBy(v => (Type: v.Method.ContainingType, Rule: v.Attr.NamedArguments.FirstOrDefault(n => n.Key == "Rule").Value.Value as string ?? string.Empty), new GroupComparer());

        foreach (var g in groups)
        {
            var type = g.Key.Type;
            var rule = g.Key.Rule;
            var loc = g.First().Syntax.Identifier.GetLocation();
            void Fail(string message) => spc.ReportDiagnostic(Diagnostic.Create(GeneratorDescriptors.InvalidDatedRule, loc, message));

            if (rule.Length == 0 || !SyntaxFacts.IsValidIdentifier(rule)) { Fail($"[EffectiveFrom] on `{type.Name}.{g.First().Method.Name}` needs `Rule = \"Name\"`: the rule it is a version of."); continue; }
            var typeSyntax = g.First().Syntax.Parent as TypeDeclarationSyntax;
            if (!type.IsStatic || typeSyntax is null || !typeSyntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                Fail($"Versions of rule `{rule}` must be in a static partial class, so the dispatcher can be generated beside them.");
                continue;
            }

            var dated = new List<(DateTime Date, IMethodSymbol Method)>();
            var ok = true;
            foreach (var v in g)
            {
                var raw = v.Attr.ConstructorArguments.FirstOrDefault().Value as string;
                if (!DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    Fail($"`{type.Name}.{v.Method.Name}`: `{raw}` is not a yyyy-MM-dd date."); ok = false; continue;
                }
                dated.Add((date, v.Method));
            }
            if (!ok) continue;
            dated = dated.OrderBy(d => d.Date).ToList();

            var dup = dated.GroupBy(d => d.Date).FirstOrDefault(x => x.Count() > 1);
            if (dup is not null) { Fail($"Two versions of rule `{rule}` take effect on {D(dup.Key)}: {string.Join(" and ", dup.Select(d => d.Method.Name))}."); continue; }

            var sig = Signature(dated[0].Method);
            var odd = dated.FirstOrDefault(d => Signature(d.Method) != sig);
            if (odd.Method is not null) { Fail($"Versions of rule `{rule}` must share one signature: `{odd.Method.Name}` differs from `{dated[0].Method.Name}`."); continue; }

            var m0 = dated[0].Method;
            var ret = m0.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var parameters = string.Join(", ", m0.Parameters.Select(p => $"{p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} {p.Name}"));
            var args = string.Join(", ", m0.Parameters.Select(p => p.Name));
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable enable");
            if (!type.ContainingNamespace.IsGlobalNamespace) sb.AppendLine($"namespace {type.ContainingNamespace.ToDisplayString()};");
            sb.AppendLine();
            sb.AppendLine($"static partial class {type.Name}");
            sb.AppendLine("{");
            sb.AppendLine($"    /// <summary>Rule {rule} as in force on <paramref name=\"asOf\"/>: {string.Join("; ", dated.Select(d => $"{d.Method.Name} from {D(d.Date)}"))}.</summary>");
            sb.AppendLine($"    public static {ret} {rule}(global::System.DateOnly asOf{(parameters.Length > 0 ? ", " + parameters : string.Empty)})");
            sb.AppendLine("    {");
            for (var i = dated.Count - 1; i >= 1; i--)
            {
                sb.AppendLine($"        if (asOf.DayNumber >= {DayNumber(dated[i].Date)}) return {dated[i].Method.Name}({args}); // from {D(dated[i].Date)}");
            }
            sb.AppendLine($"        return {dated[0].Method.Name}({args}); // from {D(dated[0].Date)}");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            spc.AddSource($"{type.Name}.{rule}.Dated.g.cs", sb.ToString());
        }
    }

    private static string Signature(IMethodSymbol m) =>
        m.ReturnType.ToDisplayString() + "(" + string.Join(",", m.Parameters.Select(p => p.Type.ToDisplayString())) + ")";

    private sealed class GroupComparer : IEqualityComparer<(INamedTypeSymbol Type, string Rule)>
    {
        public bool Equals((INamedTypeSymbol Type, string Rule) x, (INamedTypeSymbol Type, string Rule) y) =>
            SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && x.Rule == y.Rule;

        public int GetHashCode((INamedTypeSymbol Type, string Rule) obj) =>
            SymbolEqualityComparer.Default.GetHashCode(obj.Type) ^ obj.Rule.GetHashCode();
    }
}
