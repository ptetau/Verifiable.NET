using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>A contract call, type alias, refinement or invariant, with the clause ID it names (if any).</summary>
internal sealed class ClauseConstruct
{
    public ClauseConstruct(
        string kind,
        ISymbol symbol,
        string? clause,
        string? problem,
        string? because,
        Location location,
        bool needsClause,
        bool isTechnical = false,
        bool isChecked = true)
    {
        IsChecked = isChecked;
        Kind = kind;
        Symbol = symbol;
        Clause = clause;
        Problem = problem;
        Because = because;
        Location = location;
        NeedsClause = needsClause;
        IsTechnical = isTechnical;
    }

    /// <summary><c>requires</c>, <c>ensures</c>, <c>loopInvariant</c>, <c>decreases</c>, <c>hole</c>, <c>typeAlias</c>, <c>refined</c>, <c>invariant</c> or <c>definition</c> (a <c>[Clause]</c> on a record, property, field or parameter).</summary>
    public string Kind { get; }

    /// <summary>The method, type or property that carries the construct.</summary>
    public ISymbol Symbol { get; }

    /// <summary>The clause ID, or <see langword="null"/> when none was given or it is unusable (see <see cref="Problem"/>).</summary>
    public string? Clause { get; }

    /// <summary>Why the clause given is not usable (VER404), or <see langword="null"/>.</summary>
    public string? Problem { get; }

    /// <summary>The <c>because</c> text or description, when it is a constant.</summary>
    public string? Because { get; }

    /// <summary>Where the construct is written.</summary>
    public Location Location { get; }

    /// <summary>True if, with a manifest present, a missing clause is worth a warning (VER403).</summary>
    public bool NeedsClause { get; }

    /// <summary>
    /// True when the contract is marked <c>clause: "-"</c> (or <c>Clause = "-"</c>): a technical contract that is proved
    /// like any other but is left out of the coverage gate. <see cref="Clause"/> is <see langword="null"/> then.
    /// </summary>
    public bool IsTechnical { get; }

    /// <summary>
    /// True when the build actually proves this construct: it sits in <c>[Verifiable]</c> scope (not
    /// <c>[Unverifiable]</c>, <c>[VerifiableCandidate]</c> or unmarked code). Only checked constructs count as clause
    /// coverage. <c>[TypeAlias]</c> and <c>[Refined]</c> types are always checked, because their generator makes the
    /// type <c>[Verifiable]</c>, and a <c>[Clause]</c> definition is a link to a spec sentence with nothing to prove.
    /// </summary>
    public bool IsChecked { get; }

    /// <summary>Symbol display such as <c>Bookings.Schedule.Book(Schedule, Booking)</c>.</summary>
    public string SymbolDisplay => ClauseCatalog.DisplaySymbol(Symbol);
}

/// <summary>What the manifest and the constructs say about each other.</summary>
internal sealed class ClauseCoverage
{
    public ClauseCoverage(
        IReadOnlyList<ClauseConstruct> unknown,
        IReadOnlyList<ManifestClause> uncovered,
        IReadOnlyList<ClauseConstruct> withoutClause)
    {
        Unknown = unknown;
        Uncovered = uncovered;
        WithoutClause = withoutClause;
    }

    /// <summary>Constructs naming a clause that is not in the manifest (VER401).</summary>
    public IReadOnlyList<ClauseConstruct> Unknown { get; }

    /// <summary>Manifest clauses no construct names (VER402).</summary>
    public IReadOnlyList<ManifestClause> Uncovered { get; }

    /// <summary>Constructs that should carry a clause and do not (VER403).</summary>
    public IReadOnlyList<ClauseConstruct> WithoutClause { get; }
}

/// <summary>
/// Finds the clause-carrying constructs of a compilation and compares them with the manifest. The clause
/// coverage analyzer (VER401-VER404) and <c>verifiable-query clauses</c> both use it, so they cannot disagree.
/// </summary>
internal static class ClauseCatalog
{
    private const string TypeAliasDef = "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>";
    private const string ClauseAttr = "Verifiable.Contracts.ClauseAttribute";
    private const string RefinedDef = "Verifiable.Contracts.RefinedAttribute<TUnderlying>";
    private const string ValueTableDef = "Verifiable.Contracts.ValueTableAttribute<T>";
    private const string ValueTableAttr = "Verifiable.Contracts.ValueTableAttribute";
    private const string EffectiveFromAttr = "Verifiable.Contracts.EffectiveFromAttribute";
    private const string MigrationAttr = "Verifiable.Contracts.MigrationAttribute";

    /// <summary>Reads the construct a <c>Spec.*</c> call is, or <see langword="null"/> if it is not a contract call.</summary>
    public static ClauseConstruct? FromInvocation(IInvocationOperation inv, ISymbol? owner)
    {
        var method = inv.TargetMethod;
        if (!string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(method.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
        {
            return null;
        }

        var kind = method.Name switch
        {
            "Requires" or "RequiresWhen" => "requires",
            "Ensures" or "EnsuresWhen" => "ensures",
            "LoopInvariant" => "loopInvariant",
            "Decreases" => "decreases",
            "Hole" => "hole",
            _ => null,
        };
        if (kind is null)
        {
            return null;
        }

        owner = Normalize(owner);
        if (owner is null)
        {
            return null;
        }

        var isHole = kind == "hole";
        var becauseOrdinal = SpecCallArguments.BecauseOrdinal(method.Name);
        var because = isHole ? null : ConstantString(FindArg(inv, becauseOrdinal));
        string? clause = null;
        string? problem = null;
        var technical = false;
        var clauseArg = FindArg(inv, SpecCallArguments.ClauseOrdinal(method.Name));
        if (clauseArg is not null && !clauseArg.IsImplicit)
        {
            var value = clauseArg.Value;
            while (value is IConversionOperation { Operand: { } inner })
            {
                value = inner;
            }

            var cv = value.ConstantValue;
            if (!cv.HasValue)
            {
                problem = "The `clause` argument must be a constant string, such as \"C1\" or a `const` field, so the build can read it.";
            }
            else if (cv.Value is null)
            {
                // clause: null means no clause.
            }
            else if (cv.Value is string s)
            {
                if (s == ClauseManifest.Technical)
                {
                    if (isHole)
                    {
                        problem = "A `Spec.Hole` is spec work still to do, so it must name a real clause (or none). `Spec.Technical` is reserved for technical contracts.";
                    }
                    else
                    {
                        technical = true;
                    }
                }
                else if (ClauseManifest.IsValidId(s))
                {
                    clause = s;
                }
                else
                {
                    problem = "The `clause` argument must not be empty or contain whitespace.";
                }
            }
            else
            {
                problem = "The `clause` argument must be a constant string.";
            }
        }

        return new ClauseConstruct(kind, owner, clause, problem, because, inv.Syntax.GetLocation(), NeedsClause(owner, inv.Syntax.GetLocation()), technical, IsCheckedScope(kind, owner));
    }

    /// <summary>Reads the construct a <c>[TypeAlias]</c>, <c>[Refined]</c> or <c>[Invariant]</c> attribute is, or <see langword="null"/>.</summary>
    public static ClauseConstruct? FromAttribute(AttributeData attr, ISymbol target)
    {
        string? kind = null;
        var cls = attr.AttributeClass;
        if (cls is { IsGenericType: true })
        {
            var def = Verifiable.Shared.CheckedCodeRules.ContractsName(cls.ConstructedFrom);
            kind = def == TypeAliasDef ? "typeAlias" : def == RefinedDef ? "refined" : def == ValueTableDef ? "valueTable" : null;
        }
        else if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(cls), ValueTableAttr, StringComparison.Ordinal))
        {
            kind = "valueTable";
        }
        else if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(cls), EffectiveFromAttr, StringComparison.Ordinal))
        {
            kind = "effectiveFrom";
        }
        else if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(cls), MigrationAttr, StringComparison.Ordinal))
        {
            kind = "migration";
        }
        else if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(cls), VerifiableSymbolHelpers.InvariantAttr, StringComparison.Ordinal))
        {
            kind = "invariant";
        }
        else if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(cls), ClauseAttr, StringComparison.Ordinal))
        {
            return FromClauseAttribute(attr, target);
        }

        if (kind is null)
        {
            return null;
        }

        string? clause = null;
        string? problem = null;
        var technical = false;
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key != "Clause")
            {
                continue;
            }

            if (named.Value.Value is string s)
            {
                if (s == ClauseManifest.Technical)
                {
                    technical = true;
                }
                else if (ClauseManifest.IsValidId(s))
                {
                    clause = s;
                }
                else
                {
                    problem = "The `Clause` property must not be empty or contain whitespace.";
                }
            }
        }

        // The first constructor argument is a description only for the type-level attributes; a table row's first argument is its date.
        var hasDescription = kind is "typeAlias" or "refined" or "invariant";
        var because = hasDescription && attr.ConstructorArguments.Length >= 1 ? attr.ConstructorArguments[0].Value as string : null;
        var location = attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? target.Locations.FirstOrDefault() ?? Location.None;
        // A dated-rule attribute that names no clause is not a VER403 case: a table row or a version is one of several parts of a rule.
        var needsClause = kind is not ("valueTable" or "effectiveFrom" or "migration") && NeedsClause(target, location);
        return new ClauseConstruct(kind, target, clause, problem, because, location, needsClause, technical, IsCheckedScope(kind, target));
    }

    /// <summary>
    /// Reads a <c>[Clause("L1")]</c> on a type, property, field or parameter: it links a record's fields to a spec
    /// sentence, so it counts as coverage. <c>"-"</c> is an error, since there is nothing technical about it to mark.
    /// </summary>
    private static ClauseConstruct FromClauseAttribute(AttributeData attr, ISymbol target)
    {
        var location = attr.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? target.Locations.FirstOrDefault() ?? Location.None;
        string? clause = null;
        string? problem = null;
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string s)
        {
            if (s == ClauseManifest.Technical)
            {
                problem = "`[Clause(Spec.Technical)]` is meaningless: `Spec.Technical` marks a technical contract and takes no clause, while `[Clause]` links a record to a spec sentence. Name the clause ID, or remove the attribute.";
            }
            else if (ClauseManifest.IsValidId(s))
            {
                clause = s;
            }
            else
            {
                problem = "The `[Clause]` ID must not be empty or contain whitespace.";
            }
        }
        else
        {
            problem = "The `[Clause]` argument must be a constant string, such as \"L1\".";
        }

        return new ClauseConstruct("definition", target, clause, problem, null, location, false, false, IsCheckedScope("definition", target));
    }

    /// <summary>The constructs on a declared symbol's own attributes.</summary>
    public static IEnumerable<ClauseConstruct> FromSymbol(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (FromAttribute(attr, symbol) is { } c)
            {
                yield return c;
            }
        }

        // [Clause] on a parameter: a record's primary-constructor parameters belong to its type, other parameters to their method.
        IEnumerable<IParameterSymbol> parameters = symbol switch
        {
            INamedTypeSymbol t => t.InstanceConstructors
                .Where(ctor => ctor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax))
                .SelectMany(ctor => ctor.Parameters),
            IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor } m when !m.IsImplicitlyDeclared => m.Parameters,
            _ => Array.Empty<IParameterSymbol>(),
        };
        foreach (var parameter in parameters)
        {
            foreach (var attr in parameter.GetAttributes().Where(a =>
                         string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), ClauseAttr, StringComparison.Ordinal)))
            {
                yield return FromClauseAttribute(attr, parameter);
            }
        }
    }

    /// <summary>Drops a <c>[Clause]</c> construct seen twice (a record parameter is also a property and a constructor parameter).</summary>
    public static List<ClauseConstruct> Distinct(IEnumerable<ClauseConstruct> constructs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ClauseConstruct>();
        foreach (var c in constructs)
        {
            if (c.Kind == "definition")
            {
                var span = c.Location.GetLineSpan();
                if (!seen.Add($"{span.Path}|{c.Location.SourceSpan.Start}|{c.Clause}"))
                {
                    continue;
                }
            }
            result.Add(c);
        }
        return result;
    }

    /// <summary>
    /// Every clause-carrying construct written in the source of <paramref name="compilation"/>, skipping only the
    /// Verifiable generators' own output, the way the analyzers do (a hand-written file that looks generated counts).
    /// </summary>
    public static List<ClauseConstruct> CollectAll(Compilation compilation)
    {
        var result = new List<ClauseConstruct>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var node in root.DescendantNodes())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax call:
                        if (model.GetOperation(call) is IInvocationOperation inv)
                        {
                            var c = FromInvocation(inv, model.GetEnclosingSymbol(call.SpanStart));
                            if (c is not null)
                            {
                                result.Add(c);
                            }
                        }
                        break;

                    case TypeDeclarationSyntax or EnumDeclarationSyntax or BaseMethodDeclarationSyntax or PropertyDeclarationSyntax:
                        if (model.GetDeclaredSymbol(node) is { } sym && sym.Locations.Length > 0 && sym.Locations[0].SourceTree == tree)
                        {
                            result.AddRange(FromSymbol(sym));
                        }
                        break;

                    case VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } declarator:
                        if (model.GetDeclaredSymbol(declarator) is { } field)
                        {
                            result.AddRange(FromSymbol(field));
                        }
                        break;
                }
            }
        }

        return Distinct(result);
    }

    /// <summary>Compares the constructs with a manifest. Results are sorted so output is stable.</summary>
    public static ClauseCoverage Compare(ClauseManifest manifest, IEnumerable<ClauseConstruct> constructs)
    {
        var ids = new HashSet<string>(manifest.Clauses.Select(c => c.Id), StringComparer.Ordinal);
        var all = constructs.ToList();
        // A hole is a mention, not coverage: the clause has no real code behind it yet. A contract that is never proved
        // (outside [Verifiable] scope) is not coverage either.
        var used = new HashSet<string>(all.Where(c => c.Clause is not null && c.Kind != "hole" && c.IsChecked).Select(c => c.Clause!), StringComparer.Ordinal);
        var unknown = all.Where(c => c.Clause is not null && !ids.Contains(c.Clause)).OrderBy(SortKey, StringComparer.Ordinal).ToList();
        var uncovered = manifest.Clauses.Where(c => !used.Contains(c.Id)).ToList();
        // Loop invariants and termination measures are proof structure, and a technical contract ("-") is excluded on purpose.
        var without = all.Where(c => c.Clause is null && c.Problem is null && c.NeedsClause && !c.IsTechnical && c.Kind is not ("loopInvariant" or "decreases")).OrderBy(SortKey, StringComparer.Ordinal).ToList();
        return new ClauseCoverage(unknown, uncovered, without);
    }

    private static bool IsCheckedScope(string kind, ISymbol symbol) =>
        kind is "typeAlias" or "refined" or "definition" or "valueTable" ||
        VerifiableSymbolHelpers.GetScope(symbol) == VerificationScope.Verifiable;

    private static string SortKey(ClauseConstruct c)
    {
        var span = c.Location.GetLineSpan();
        return $"{c.Clause}\u0001{c.SymbolDisplay}\u0001{span.Path}\u0001{span.StartLinePosition.Line:D8}";
    }

    /// <summary>Display such as <c>Bookings.Schedule.Book(Schedule, Booking)</c>.</summary>
    public static string DisplaySymbol(ISymbol symbol)
    {
        switch (symbol)
        {
            case IMethodSymbol m:
                var sb = new StringBuilder();
                if (m.ContainingType is { } t)
                {
                    sb.Append(t.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithGenericsOptions(SymbolDisplayGenericsOptions.None))).Append('.');
                }
                sb.Append(m.MethodKind == MethodKind.Constructor ? m.ContainingType?.Name ?? ".ctor" : m.Name);
                sb.Append('(')
                  .Append(string.Join(", ", m.Parameters.Select(p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))))
                  .Append(')');
                return sb.ToString();
            case INamedTypeSymbol nt:
                return nt.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithGenericsOptions(SymbolDisplayGenericsOptions.None));
            default:
                return (symbol.ContainingType is { } ct
                    ? ct.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithGenericsOptions(SymbolDisplayGenericsOptions.None)) + "."
                    : "") + symbol.Name;
        }
    }

    private static ISymbol? Normalize(ISymbol? owner)
    {
        while (owner is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            owner = owner.ContainingSymbol;
        }
        return owner;
    }

    // Judged by where the construct is written, not by where the symbol is declared: a partial type that the
    // generators extend still has its own attributes in the author's file.
    private static bool NeedsClause(ISymbol symbol, Location where)
    {
        if (VerifiableSymbolHelpers.GetScope(symbol) != VerificationScope.Verifiable ||
            VerifiableSymbolHelpers.IsSynthesizedRecordMember(symbol))
        {
            return false;
        }

        return !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(where.SourceTree);
    }

    private static IArgumentOperation? FindArg(IInvocationOperation inv, int ordinal)
    {
        foreach (var arg in inv.Arguments)
        {
            if (arg.Parameter?.Ordinal == ordinal)
            {
                return arg;
            }
        }
        return null;
    }

    private static string? ConstantString(IArgumentOperation? arg) =>
        arg is not null && arg.Value.ConstantValue is { HasValue: true, Value: string s } ? s : null;
}
