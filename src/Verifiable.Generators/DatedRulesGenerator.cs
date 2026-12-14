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
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;

using Verifiable.Generators;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Requirement R6: rules and values that change on a date.
/// <list type="bullet">
/// <item>A value table — <c>[ValueTable("2026-01-01", 100)]</c> rows on a static partial class, each from a
/// date (inclusive) until the next row or its <c>To</c> — becomes <c>Name.For(DateOnly date)</c>, whose
/// contracts give the value for each range. A gap or overlap between ranges is VER204 / VER205, naming the
/// dates.</item>
/// <item>Methods marked <c>[EffectiveFrom("yyyy-MM-dd", Rule = "Fee")]</c> in a static partial class are
/// versions of one rule, each proved on its own; a dispatcher <c>Fee(DateOnly asOf, ...)</c> calls the one
/// in force. Its contract requires a date some version covers and repeats each version's contracts, guarded by
/// that version's dates, so callers prove against the version in force. Duplicate dates or differing signatures
/// are VER207.</item>
/// </list>
/// </summary>
#if VERIFIABLE_ANALYZERS
// The analyzers compile this file too, to replay the generator on the whole compilation (#354, #355): there it is no
// generator the compiler loads, only one ContractMetadataAuthorAnalyzer runs.
internal sealed class DatedRulesGenerator : IIncrementalGenerator
#else
[Generator(LanguageNames.CSharp)]
public sealed class DatedRulesGenerator : IIncrementalGenerator
#endif
{
    private static readonly string[] SupportedTypes = ["int", "long", "decimal", "double", "bool", "string"];

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var tables = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && c.AttributeLists.SelectMany(l => l.Attributes).Any(IsValueTableName),
                static (ctx, _) => (Symbol: ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node) as INamedTypeSymbol, Syntax: (ClassDeclarationSyntax)ctx.Node))
            .Where(static t => t.Symbol is not null);
        // Each output also exports the contracts of the members it generates, for callers in other assemblies (#99):
        // the contract-metadata generator does not see other generators' output.
        context.RegisterSourceOutput(tables.Combine(context.CompilationProvider), static (spc, t) => EmitTable(spc, t.Left.Symbol!, t.Left.Syntax, t.Right));

        var versions = context.SyntaxProvider.ForAttributeWithMetadataName(
                "Verifiable.Contracts.EffectiveFromAttribute",
                static (node, _) => node is MethodDeclarationSyntax,
                // Only the Verifiable.Contracts assembly's attribute: a look-alike declared elsewhere generates nothing (#250).
                static (ctx, _) => ctx.Attributes.Any(a => Verifiable.Shared.CheckedCodeRules.IsContracts(a.AttributeClass))
                    ? new Version((IMethodSymbol)ctx.TargetSymbol, (MethodDeclarationSyntax)ctx.TargetNode, ctx.SemanticModel)
                    : null)
            .Where(static v => v is not null)
            .Select(static (v, _) => v!)
            .Collect();
        context.RegisterSourceOutput(versions.Combine(context.CompilationProvider), static (spc, t) => EmitDispatchers(spc, t.Left, t.Right));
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

    /// <summary>Adds <paramref name="source"/>, and the contract metadata of the members it declares (#99).</summary>
    private static void AddWithContracts(SourceProductionContext spc, Compilation compilation, string hintName, string source)
    {
        spc.AddSource(hintName + ".g.cs", GeneratorOutputMarker.Stamp(source));
        if (ContractMetadataGenerator.ForGeneratedSource(compilation, source, hintName + ".g.cs", cancellationToken: spc.CancellationToken) is { } metadata)
        {
            spc.AddSource(hintName + ".ContractMetadata.g.cs", GeneratorOutputMarker.Stamp(metadata));
        }
    }

    private static void EmitTable(SourceProductionContext spc, INamedTypeSymbol type, ClassDeclarationSyntax syntax, Compilation compilation)
    {
        var name = type.Name;
        var loc = syntax.Identifier.GetLocation();
        void Fail(Location at, string message) => spc.ReportDiagnostic(Diagnostic.Create(GeneratorDescriptors.InvalidValueTable, at, $"Value table `{name}`: {message}"));

        var attrs = type.GetAttributes()
            .Where(a => a.AttributeClass is { } c && Verifiable.Shared.CheckedCodeRules.IsContracts(c) && string.Equals(c.ContainingNamespace?.ToDisplayString(), "Verifiable.Contracts", StringComparison.Ordinal) && string.Equals(c.Name, "ValueTableAttribute", StringComparison.Ordinal))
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
        var hasVerifiable = type.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), "Verifiable.Contracts.VerifiableAttribute", StringComparison.Ordinal));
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
        AddWithContracts(spc, compilation, $"{name}.ValueTable", sb.ToString());
    }

    private static int DayNumber(DateTime d) => (int)(d.Date - DateTime.MinValue.Date).TotalDays;

    /// <summary>One <c>[EffectiveFrom]</c> method, with the model of its file so its contracts can be copied.</summary>
    internal sealed record Version(IMethodSymbol Method, MethodDeclarationSyntax Syntax, SemanticModel Model);

    private static void EmitDispatchers(SourceProductionContext spc, ImmutableArray<Version> all, Compilation compilation)
    {
        var groups = all
            .Select(v => (Version: v, Attr: v.Method.GetAttributes().First(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), "Verifiable.Contracts.EffectiveFromAttribute", StringComparison.Ordinal))))
            .GroupBy(v => (Type: v.Version.Method.ContainingType, Rule: v.Attr.NamedArguments.FirstOrDefault(n => n.Key == "Rule").Value.Value as string ?? string.Empty), new GroupComparer());

        foreach (var g in groups)
        {
            var type = g.Key.Type;
            var rule = g.Key.Rule;
            var loc = g.First().Version.Syntax.Identifier.GetLocation();
            void Fail(string message, Location? at = null) => spc.ReportDiagnostic(Diagnostic.Create(GeneratorDescriptors.InvalidDatedRule, at ?? loc, message));

            if (rule.Length == 0 || !SyntaxFacts.IsValidIdentifier(rule)) { Fail($"[EffectiveFrom] on `{type.Name}.{g.First().Version.Method.Name}` needs `Rule = \"Name\"`: the rule it is a version of."); continue; }
            var typeSyntax = g.First().Version.Syntax.Parent as TypeDeclarationSyntax;
            if (!type.IsStatic || typeSyntax is null || !typeSyntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                Fail($"Versions of rule `{rule}` must be in a static partial class, so the dispatcher can be generated beside them.");
                continue;
            }

            var dated = new List<(DateTime Date, Version Version)>();
            var ok = true;
            foreach (var v in g)
            {
                var raw = v.Attr.ConstructorArguments.FirstOrDefault().Value as string;
                if (!DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    Fail($"`{type.Name}.{v.Version.Method.Name}`: `{raw}` is not a yyyy-MM-dd date."); ok = false; continue;
                }
                dated.Add((date, v.Version));
            }
            if (!ok) continue;
            dated = dated.OrderBy(d => d.Date).ToList();

            var dup = dated.GroupBy(d => d.Date).FirstOrDefault(x => x.Count() > 1);
            if (dup is not null) { Fail($"Two versions of rule `{rule}` take effect on {D(dup.Key)}: {string.Join(" and ", dup.Select(d => d.Version.Method.Name))}."); continue; }

            var sig = Signature(dated[0].Version.Method);
            var odd = dated.FirstOrDefault(d => Signature(d.Version.Method) != sig);
            if (odd.Version is not null) { Fail($"Versions of rule `{rule}` must share one signature: `{odd.Version.Method.Name}` differs from `{dated[0].Version.Method.Name}`."); continue; }

            var m0 = dated[0].Version.Method;
            if (m0.IsGenericMethod || m0.Parameters.Any(p => p.RefKind != RefKind.None))
            {
                Fail($"Versions of rule `{rule}` must not be generic or take `ref`, `in` or `out` parameters.");
                continue;
            }

            // The dispatcher takes the first version's parameter names, after its date (`asOf`, unless a version
            // parameter already has that name).
            var names = m0.Parameters.Select(p => p.Name).ToList();
            var dateName = "asOf";
            for (var k = 1; dated.Any(d => d.Version.Method.Parameters.Any(p => p.Name == dateName)); k++) dateName = "asOf" + k;
            var reserved = new HashSet<string>(names) { dateName };

            // The dispatcher's contract: the date is covered, and each version's Requires and Ensures, guarded by
            // its date range. Callers prove against it; its body calls exactly the version whose range holds, and the
            // analyzers prove that it does, like the value-table lookup: generated code is checked, not trusted (#332).
            var contract = new List<string>();
            var usings = new List<string>();
            var nsUsings = new List<string>();
            contract.Add($"global::Verifiable.Contracts.Spec.Requires({dateName}.DayNumber >= {DayNumber(dated[0].Date)}, \"Rule {rule} applies from {D(dated[0].Date)}.\");");
            for (var i = 0; i < dated.Count && ok; i++)
            {
                var (from, version) = dated[i];
                var guard = $"{dateName}.DayNumber >= {DayNumber(from)}" + (i + 1 < dated.Count ? $" && {dateName}.DayNumber < {DayNumber(dated[i + 1].Date)}" : string.Empty);
                var range = i + 1 < dated.Count ? $"{D(from)} to {D(dated[i + 1].Date.AddDays(-1))}" : $"from {D(from)}";
                var copied = CopyContracts(version, names, reserved, guard, $"{version.Method.Name} ({range})", out var problem);
                if (copied is null)
                {
                    Fail($"The dispatcher of rule `{rule}` must repeat the contracts of `{version.Method.Name}`, but {problem}", version.Syntax.Identifier.GetLocation());
                    ok = false;
                    break;
                }
                contract.AddRange(copied);
                CollectUsings(version.Syntax, usings, nsUsings);
            }
            if (!ok) continue;

            var ret = m0.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var parameters = string.Join(", ", m0.Parameters.Select(p => $"{p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} {p.Name}"));
            var args = string.Join(", ", names);
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable enable");
            foreach (var u in usings) sb.AppendLine(u);
            if (!type.ContainingNamespace.IsGlobalNamespace) sb.AppendLine($"namespace {type.ContainingNamespace.ToDisplayString()};");
            foreach (var u in nsUsings) sb.AppendLine(u);
            sb.AppendLine();
            sb.AppendLine($"static partial class {type.Name}");
            sb.AppendLine("{");
            sb.AppendLine($"    /// <summary>Rule {rule} as in force on <paramref name=\"{dateName}\"/>: {string.Join("; ", dated.Select(d => $"{d.Version.Method.Name} from {D(d.Date)}"))}.</summary>");
            sb.AppendLine($"    public static {ret} {rule}(global::System.DateOnly {dateName}{(parameters.Length > 0 ? ", " + parameters : string.Empty)})");
            sb.AppendLine("    {");
            // The contracts are the versions' own text; their nullable warnings were reported where they were written.
            sb.AppendLine("#nullable disable warnings");
            foreach (var c in contract) sb.AppendLine("        " + c);
            sb.AppendLine("#nullable enable warnings");
            for (var i = dated.Count - 1; i >= 1; i--)
            {
                sb.AppendLine($"        if ({dateName}.DayNumber >= {DayNumber(dated[i].Date)}) return {dated[i].Version.Method.Name}({args}); // from {D(dated[i].Date)}");
            }
            sb.AppendLine($"        return {dated[0].Version.Method.Name}({args}); // from {D(dated[0].Date)}");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            AddWithContracts(spc, compilation, $"{type.Name}.{rule}.Dated", sb.ToString());
        }
    }

    /// <summary>
    /// The version's preconditions (its leading <c>Spec.Requires</c> / <c>Spec.RequiresWhen</c>, the ones the prover
    /// counts) and postconditions, as dispatcher statements guarded by <paramref name="guard"/>, with the version's
    /// parameters renamed to the dispatcher's. Null, with <paramref name="problem"/>, when a contract cannot be repeated.
    /// </summary>
    private static List<string>? CopyContracts(Version version, IReadOnlyList<string> names, HashSet<string> reserved, string guard, string label, out string problem)
    {
        problem = string.Empty;
        var result = new List<string>();
        if (version.Syntax.Body is not { } body) return result;
        var model = version.Model;
        var ret = version.Method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        string? SpecName(InvocationExpressionSyntax c) =>
            model.GetSymbolInfo(c).Symbol is IMethodSymbol m && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(m.ContainingType), "Verifiable.Contracts.Spec", StringComparison.Ordinal) ? m.Name : null;

        var leading = new HashSet<InvocationExpressionSyntax>(LeadingContractBlock.GetLeadingSpecCalls(version.Syntax, c => SpecName(c) is not null));
        // Every Ensures outside lambdas and local functions counts, as in the prover.
        var calls = body.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<InvocationExpressionSyntax>();
        foreach (var call in calls)
        {
            var name = SpecName(call);
            var isRequires = name is "Requires" or "RequiresWhen";
            if (!(isRequires && leading.Contains(call)) && name is not ("Ensures" or "EnsuresWhen")) continue;
            var isWhen = name is "RequiresWhen" or "EnsuresWhen";
            var cond = SpecCallArguments.Get(call, name!, isWhen ? 1 : 0);
            var when = isWhen ? SpecCallArguments.Get(call, name!, 0) : null;
            if (cond is null || (isWhen && when is null)) continue;

            var condText = Rewrite(cond, version, names, reserved, out problem);
            if (condText is null) return null;
            string? whenText = null;
            if (when is not null && (whenText = Rewrite(when, version, names, reserved, out problem)) is null) return null;

            var becauseExpr = SpecCallArguments.Get(call, name!, SpecCallArguments.BecauseOrdinal(name!));
            var given = becauseExpr is null ? null : model.GetConstantValue(becauseExpr).Value as string;
            var because = string.IsNullOrWhiteSpace(given)
                ? $"{label}: {(isRequires ? "precondition" : "postcondition")} `{cond.ToString().Replace("`", "'")}`."
                : $"{label}: {given}";
            var fullGuard = whenText is null ? guard : $"{guard} && ({whenText})";
            var lambda = model.GetSymbolInfo(call).Symbol is IMethodSymbol { IsGenericMethod: true };
            var method = isRequires ? "RequiresWhen" : lambda ? $"EnsuresWhen<{ret}>" : "EnsuresWhen";
            result.Add($"global::Verifiable.Contracts.Spec.{method}({fullGuard}, {condText}, {SymbolDisplay.FormatLiteral(because, quote: true)});");
        }
        return result;
    }

    /// <summary>
    /// <paramref name="expr"/> as dispatcher text: the version's parameters become the dispatcher's, names it
    /// declares itself (lambda parameters, pattern variables) are renamed away from the dispatcher's parameters, and
    /// members or types a dispatcher parameter would hide are fully qualified. Null when it reads a local.
    /// </summary>
    private static string? Rewrite(ExpressionSyntax expr, Version version, IReadOnlyList<string> names, HashSet<string> reserved, out string problem)
    {
        var rewriter = new ContractRewriter(version.Model, version.Method, names, reserved, expr);
        var text = rewriter.Visit(expr)!.ToFullString().Trim();
        problem = rewriter.Problem ?? string.Empty;
        return rewriter.Problem is null ? text : null;
    }

    private sealed class ContractRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _model;
        private readonly IMethodSymbol _version;
        private readonly IReadOnlyList<string> _names;
        private readonly HashSet<string> _reserved;
        private readonly SyntaxNode _root;
        private readonly Dictionary<ISymbol, string> _renames = new(SymbolEqualityComparer.Default);

        public string? Problem { get; private set; }

        public ContractRewriter(SemanticModel model, IMethodSymbol version, IReadOnlyList<string> names, HashSet<string> reserved, SyntaxNode root)
        {
            _model = model;
            _version = version;
            _names = names;
            _reserved = reserved;
            _root = root;
            var used = new HashSet<string>(root.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
            foreach (var node in root.DescendantNodesAndSelf())
            {
                var declared = node switch
                {
                    ParameterSyntax or SingleVariableDesignationSyntax or VariableDeclaratorSyntax or QueryClauseSyntax or QueryContinuationSyntax or ForEachStatementSyntax => model.GetDeclaredSymbol(node),
                    _ => null,
                };
                if (declared is null || !reserved.Contains(declared.Name)) continue;
                if (node is not (ParameterSyntax or SingleVariableDesignationSyntax))
                {
                    Problem ??= $"its contract declares `{declared.Name}`, a name of a dispatcher parameter; rename it.";
                    continue;
                }
                var fresh = declared.Name + "_";
                while (reserved.Contains(fresh) || used.Contains(fresh)) fresh += "_";
                used.Add(fresh);
                _renames[declared] = fresh;
            }
        }

        public override SyntaxNode? VisitParameter(ParameterSyntax node) =>
            _model.GetDeclaredSymbol(node) is { } s && _renames.TryGetValue(s, out var fresh)
                ? ((ParameterSyntax)base.VisitParameter(node)!).WithIdentifier(SyntaxFactory.Identifier(fresh).WithTriviaFrom(node.Identifier))
                : base.VisitParameter(node);

        public override SyntaxNode? VisitSingleVariableDesignation(SingleVariableDesignationSyntax node) =>
            _model.GetDeclaredSymbol(node) is { } s && _renames.TryGetValue(s, out var fresh)
                ? node.WithIdentifier(SyntaxFactory.Identifier(fresh).WithTriviaFrom(node.Identifier))
                : base.VisitSingleVariableDesignation(node);

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            // Only simple names are looked up in scope; `x.Name`, `x?.Name` and `name:` are not.
            if (node.Parent is MemberAccessExpressionSyntax ma && ma.Name == node) return node;
            if (node.Parent is QualifiedNameSyntax qn && qn.Right == node) return node;
            if (node.Parent is MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax) return node;
            if (node.IsVar) return node;

            var symbol = _model.GetSymbolInfo(node).Symbol;
            if (symbol is null) return node;
            if (symbol is IParameterSymbol p && SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, _version))
            {
                return SyntaxFactory.IdentifierName(_names[p.Ordinal]).WithTriviaFrom(node);
            }
            if (_renames.TryGetValue(symbol, out var fresh)) return SyntaxFactory.IdentifierName(fresh).WithTriviaFrom(node);

            var declaredInside = symbol.Locations.Any(l => l.SourceTree == _root.SyntaxTree && _root.Span.Contains(l.SourceSpan));
            if (declaredInside) return node;
            if (symbol is ILocalSymbol or IRangeVariableSymbol or IParameterSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction })
            {
                Problem ??= $"its contract reads `{node.Identifier.ValueText}`, which is not a parameter or a member.";
                return node;
            }
            if (!_reserved.Contains(node.Identifier.ValueText)) return node;

            // A dispatcher parameter of this name would hide the member or type: qualify it.
            var qualified = symbol switch
            {
                ITypeSymbol or INamespaceSymbol => symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                { IsStatic: true, ContainingType: { } t } => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + symbol.Name,
                _ => null,
            };
            if (qualified is null)
            {
                Problem ??= $"its contract reads `{node.Identifier.ValueText}`, which a dispatcher parameter of that name would hide; rename it.";
                return node;
            }
            return SyntaxFactory.ParseExpression(qualified).WithTriviaFrom(node);
        }
    }

    /// <summary>Adds the <c>using</c> directives in force at the version (file and namespace level), once each.</summary>
    private static void CollectUsings(MethodDeclarationSyntax method, List<string> fileLevel, List<string> namespaceLevel)
    {
        if (method.SyntaxTree.GetRoot() is CompilationUnitSyntax unit)
        {
            foreach (var u in unit.Usings.Where(u => !u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)))
            {
                var text = u.WithoutTrivia().ToString();
                if (!fileLevel.Contains(text)) fileLevel.Add(text);
            }
        }
        foreach (var ns in method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse())
        {
            foreach (var u in ns.Usings)
            {
                var text = u.WithoutTrivia().ToString();
                if (!namespaceLevel.Contains(text)) namespaceLevel.Add(text);
            }
        }
    }

    private static string Signature(IMethodSymbol m) =>
        m.ReturnType.ToDisplayString() + "(" + string.Join(",", m.Parameters.Select(p => p.RefKind + " " + p.Type.ToDisplayString())) + ")";

    private sealed class GroupComparer : IEqualityComparer<(INamedTypeSymbol Type, string Rule)>
    {
        public bool Equals((INamedTypeSymbol Type, string Rule) x, (INamedTypeSymbol Type, string Rule) y) =>
            SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && x.Rule == y.Rule;

        public int GetHashCode((INamedTypeSymbol Type, string Rule) obj) =>
            SymbolEqualityComparer.Default.GetHashCode(obj.Type) ^ obj.Rule.GetHashCode();
    }
}
