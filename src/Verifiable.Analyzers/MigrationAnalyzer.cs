using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// Requirement R8: a <c>[Migration]</c> maps old types to a new one. The prover already shows that every
/// valid old value (old invariants are assumed) gives a value that keeps every new invariant, with a
/// counterexample when not (VER102). This analyzer makes sure the mapping is one the prover can judge —
/// static, verified, and total (VER112) — and that a lossy merge names what it drops: an old field the
/// mapping never reads must be listed in <c>Drops</c> (VER113), and <c>Drops</c> may only list fields that
/// exist and are not read (VER114).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MigrationAnalyzer : DiagnosticAnalyzer
{
    private const string MigrationAttr = "Verifiable.Contracts.MigrationAttribute";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        VerifiableDescriptors.InvalidMigration,
        VerifiableDescriptors.MigrationDropsUnnamedField,
        VerifiableDescriptors.MigrationDropsListIsWrong);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): only the Verifiable generators' own output is left out, by
        // VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, so hand-written code cannot skip proof by a file name or header.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationBlockAction(Analyze);
    }

    private static void Analyze(OperationBlockAnalysisContext ctx)
    {
        if (ctx.OwningSymbol is not IMethodSymbol method) return;
        var attr = method.GetAttributes().FirstOrDefault(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), MigrationAttr, StringComparison.Ordinal));
        if (attr is null) return;
        var loc = method.Locations.FirstOrDefault() ?? Location.None;
        var name = $"{method.ContainingType?.Name}.{method.Name}";

        void Invalid(string why) =>
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.InvalidMigration, loc,
                ImmutableDictionary<string, string?>.Empty.Add("Symbol", name),
                $"Migration `{name}` {why}"));

        if (!method.IsStatic) Invalid("must be static: a mapping from old values only.");
        if (method.Parameters.Length == 0) Invalid("must take the old value (or values, for a merge) as parameters.");
        if (method.ReturnsVoid) Invalid("must return the new value.");
        if (VerifiableSymbolHelpers.GetScope(method) != VerificationScope.Verifiable) Invalid("must be in [Verifiable] code, so the prover checks it.");
        var ret = method.ReturnType;
        if (ret.NullableAnnotation == NullableAnnotation.Annotated || ret.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            Invalid("must return a value for every old value, not a nullable one.");
        if (ret is INamedTypeSymbol { Name: "Result" or "MarshalResult" } r && Verifiable.Shared.CheckedCodeRules.IsContracts(r))
            Invalid("must return a value for every old value; a Result lets some old values have no result.");

        var drops = attr.NamedArguments.FirstOrDefault(n => n.Key == "Drops").Value is { Kind: TypedConstantKind.Array } arr
            ? arr.Values.Select(v => v.Value as string).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList()
            : new List<string>();
        var single = method.Parameters.Length == 1;

        // The data fields of each old type: record parameters, fields and auto-properties, not rules.
        var fields = new Dictionary<string, (IParameterSymbol Param, IPropertySymbol Prop)>(StringComparer.Ordinal);
        foreach (var p in method.Parameters)
        {
            if (p.Type is not INamedTypeSymbol t || t.SpecialType != SpecialType.None || !t.Locations.Any(l => l.IsInSource)) continue;
            foreach (var prop in t.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsStatic || prop.IsIndexer || prop.DeclaredAccessibility != Accessibility.Public || !IsData(prop)) continue;
                fields[$"{p.Name}.{prop.Name}"] = (p, prop);
            }
        }

        // A precondition would narrow "every valid old value": the prover would assume it, and old values that break
        // it would have no proved mapping. The old types' own rules are the only assumptions a migration may make.
        foreach (var block in ctx.OperationBlocks)
        {
            foreach (var inv in block.DescendantsAndSelf().OfType<IInvocationOperation>())
            {
                if (VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "Requires") || VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "RequiresWhen"))
                    Invalid($"must not have a precondition (`Spec.{inv.TargetMethod.Name}`): it must map every valid old value, so the old types' rules are its only assumptions. Handle the other old values in the mapping instead.");
            }
        }
        foreach (var p in method.Parameters.Where(p => VerifiableSymbolHelpers.HasAttribute(p, VerifiableSymbolHelpers.NonDefaultAttr)))
            Invalid($"must not mark `{p.Name}` [NonDefault]: that assumes more than the old types' rules, so some old values would have no proved mapping.");

        // What the body reads: `old.Field`, or a field the helper it passes `old` to reads (followed through helpers
        // in this compilation). Reads inside contracts do not count: they move no data to the new value. Any other
        // use of the whole value (a local copy, `with`, an unknown or virtual method) counts as reading none of it.
        var read = new HashSet<string>(StringComparer.Ordinal);
        var opaque = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in method.Parameters)
        {
            var reads = new FieldReads(ctx.Compilation);
            foreach (var f in reads.Of(ctx.OperationBlocks, p, 0)) read.Add($"{p.Name}.{f}");
            if (reads.Opaque) opaque.Add(p.Name);
        }

        string Key(string drop) => drop.Contains('.') ? drop : single ? $"{method.Parameters[0].Name}.{drop}" : drop;
        var dropKeys = drops.Select(d => (Raw: d, Key: Key(d))).ToList();

        foreach (var (raw, key) in dropKeys)
        {
            if (!fields.ContainsKey(key))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.MigrationDropsListIsWrong, loc,
                    $"Migration `{name}` lists `{raw}` in Drops, but there is no such field{(single ? string.Empty : "; name merged fields as `parameter.Field`")}."));
            }
            else if (read.Contains(key))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.MigrationDropsListIsWrong, loc,
                    $"Migration `{name}` lists `{raw}` in Drops, but it reads it. Remove it from Drops."));
            }
        }

        var named = new HashSet<string>(dropKeys.Select(d => d.Key), StringComparer.Ordinal);
        foreach (var key in fields.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (read.Contains(key) || named.Contains(key)) continue;
            var shown = single ? key.Substring(key.IndexOf('.') + 1) : key;
            var param = key.Substring(0, key.IndexOf('.'));
            var why = opaque.Contains(param)
                ? $" (Using `{param}` whole, other than passing it to a helper in this project, does not count as reading its fields.)"
                : string.Empty;
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.MigrationDropsUnnamedField, loc,
                ImmutableDictionary<string, string?>.Empty.Add("Symbol", name).Add("Fix", $"Map `{shown}` to the new type, or add it to Drops: [Migration(Drops = new[] {{ \"{shown}\" }})]."),
                $"Migration `{name}` drops `{shown}` without saying so. A lossy mapping must name every field it drops.{why}"));
        }
    }

    /// <summary>
    /// The properties of a parameter that a body reads, outside contracts. Passing the whole parameter to a helper
    /// counts as what the helper reads, when the helper is a non-virtual method with a body in this compilation
    /// whose parameter has the same type; anything else (and recursion deeper than <see cref="MaxDepth"/>) counts as
    /// reading none, which only asks for more <c>Drops</c> entries.
    /// </summary>
    private sealed class FieldReads(Compilation compilation)
    {
        private const int MaxDepth = 8;
        private readonly List<(IMethodSymbol Method, int Ordinal)> _active = new();

        /// <summary>True if the parameter was used whole in a way that is not followed.</summary>
        public bool Opaque { get; private set; }

        public HashSet<string> Of(IEnumerable<IOperation> blocks, IParameterSymbol param, int depth)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var op in blocks.SelectMany(b => b.DescendantsAndSelf()))
            {
                if (op is not IParameterReferenceOperation pr || !SymbolEqualityComparer.Default.Equals(pr.Parameter, param) || InContract(pr)) continue;
                if (pr.Parent is IPropertyReferenceOperation pref && ReferenceEquals(pref.Instance, pr))
                    names.Add(pref.Property.Name);
                else if (pr.Parent is IArgumentOperation { Parameter: { } target, Parent: IInvocationOperation call } &&
                         SymbolEqualityComparer.Default.Equals(target.Type, param.Type) &&
                         Callee(call.TargetMethod, target.Ordinal, depth + 1) is { } inner)
                    names.UnionWith(inner);
                else
                    Opaque = true;
            }
            return names;
        }

        private HashSet<string>? Callee(IMethodSymbol method, int ordinal, int depth)
        {
            method = method.OriginalDefinition;
            method = method.PartialImplementationPart ?? method;
            if (method.MethodKind != MethodKind.Ordinary || method.IsAbstract || method.IsVirtual || method.IsOverride || method.IsExtern ||
                method.IsGenericMethod || ordinal >= method.Parameters.Length || depth > MaxDepth) return null;
            // Already being followed: its reads are counted where the cycle started.
            if (_active.Any(a => a.Ordinal == ordinal && SymbolEqualityComparer.Default.Equals(a.Method, method))) return new HashSet<string>(StringComparer.Ordinal);
            _active.Add((method, ordinal));
            try
            {
                if (method.DeclaringSyntaxReferences.Length != 1 ||
                    method.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax { } decl ||
                    (decl.Body is null && decl.ExpressionBody is null) ||
                    !compilation.ContainsSyntaxTree(decl.SyntaxTree) ||
                    compilation.GetSemanticModel(decl.SyntaxTree).GetOperation(decl) is not { } body) return null;
                return Of(new[] { body }, method.Parameters[ordinal], depth);
            }
            finally
            {
                _active.RemoveAt(_active.Count - 1);
            }
        }

        private static bool InContract(IOperation op)
        {
            for (var p = op.Parent; p is not null; p = p.Parent)
            {
                if (p is INameOfOperation) return true;
                if (p is IInvocationOperation { TargetMethod: { } m } &&
                    string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(m.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal) &&
                    m.Name is "Requires" or "RequiresWhen" or "Ensures" or "EnsuresWhen" or "LoopInvariant" or "Decreases") return true;
            }
            return false;
        }
    }

    /// <summary>Stored data, not a computed rule: a record parameter, or an auto-property.</summary>
    private static bool IsData(IPropertySymbol prop)
    {
        // By name (#250): this only decides what the migration check reports, and trusts nothing.
        if (prop.GetAttributes().Any(a => a.AttributeClass?.Name == "InvariantAttribute")) return false;
        var syntax = prop.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        return syntax switch
        {
            ParameterSyntax => true,
            PropertyDeclarationSyntax p => p.ExpressionBody is null && (p.AccessorList?.Accessors.All(a => a.Body is null && a.ExpressionBody is null) ?? false),
            _ => false,
        };
    }
}
