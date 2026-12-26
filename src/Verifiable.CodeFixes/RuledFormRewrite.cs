using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace Verifiable.CodeFixes;

/// <summary>
/// The edits that put one ruled type into the form (#366). Every method answers null or false where the result might not do
/// what the code did, and then no fix is offered: <c>docs/reference/diagnostics.md#ver010</c> lists the cases.
/// </summary>
internal sealed partial class RuledFormRewrite
{
    private const string Check = "VerifiableEntry.Built(this);";

    private readonly Dictionary<DocumentId, List<TextChange>> _edits = [];
    private readonly INamedTypeSymbol _type;
    private readonly Project _project;
    private readonly CancellationToken _cancel;

    /// <summary>The primary constructor of a positional record, or null when the type declares its constructors.</summary>
    private readonly TypeDeclarationSyntax? _positional;

    /// <summary>The positional parameters and the names they take.</summary>
    private readonly List<(IParameterSymbol Symbol, string Name)> _parts = [];

    /// <summary>Whether the edits seal the class, which the fix says in its title.</summary>
    private bool _sealed;

    private RuledFormRewrite(Project project, INamedTypeSymbol type, CancellationToken cancel)
    {
        _project = project;
        _type = type;
        _cancel = cancel;
        _positional = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancel)).OfType<RecordDeclarationSyntax>()
            .FirstOrDefault(r => r.ParameterList is not null);
        var primary = type.InstanceConstructors.FirstOrDefault(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancel) == _positional));
        foreach (var parameter in primary?.Parameters ?? [])
        {
            _parts.Add((parameter, CamelCase(parameter.Name)));
        }
    }

    /// <summary>
    /// The solution with <paramref name="type"/> in the form, and whether the class was sealed too, or null when that cannot
    /// be done safely.
    /// </summary>
    internal static async Task<(Solution Changed, bool Sealed)?> RunAsync(Project project, INamedTypeSymbol type, CancellationToken cancel)
    {
        var compilation = await project.GetCompilationAsync(cancel).ConfigureAwait(false);
        if (compilation is null)
        {
            return null;
        }

        var rewrite = new RuledFormRewrite(project, type, cancel);
        if (!rewrite.ShapeIsSafe(compilation) || await rewrite.NamesAnOptionThatMattersAsync().ConfigureAwait(false) || await rewrite.ScanAsync().ConfigureAwait(false) is not { } uses || !rewrite.UsesAreSafe(uses))
        {
            return null;
        }

        rewrite.RewriteUses(uses);
        if (rewrite._positional is null)
        {
            if (!rewrite.AppendChecks(uses))
            {
                return null;
            }
        }
        else if (!rewrite.WriteConstructor(compilation, uses))
        {
            return null;
        }

        rewrite.AddPartial();
        await rewrite.AddSealedAsync().ConfigureAwait(false);
        if (await rewrite.HasNoEditToOfferAsync().ConfigureAwait(false))
        {
            return null;
        }

        var changed = await rewrite.ApplyAsync().ConfigureAwait(false);
        return await rewrite.CompilesAsBeforeAsync(changed).ConfigureAwait(false) ? (changed, rewrite._sealed) : null;
    }

    /// <summary>
    /// Whether there is nothing to write (the type is in the form, and <c>VER010</c> reports something this does not
    /// change), or an edit would land in generated code.
    /// </summary>
    private async Task<bool> HasNoEditToOfferAsync() => _edits.Count == 0 || await EditsGeneratedCodeAsync().ConfigureAwait(false);

    /// <summary>The <c>[Invariant]</c> members: with a base class refused, the type's own.</summary>
    private IEnumerable<ISymbol> Rules() => _type.GetMembers().Where(m => Has(m, "Invariant"));

    private static bool Has(ISymbol symbol, string attribute) =>
        symbol.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, attribute + "Attribute", StringComparison.Ordinal) &&
            string.Equals(a.AttributeClass?.ContainingNamespace.ToDisplayString(), "Verifiable.Contracts", StringComparison.Ordinal));

    /// <summary>Whether <paramref name="symbol"/>, a type that holds it or its assembly has one of <paramref name="attributes"/>.</summary>
    private static bool InChain(ISymbol symbol, params string[] attributes)
    {
        for (var cur = symbol; cur is not null; cur = cur.ContainingSymbol)
        {
            if (attributes.Any(attribute => Has(cur, attribute)))
            {
                return true;
            }
        }

        return false;
    }

    private bool ShapeIsSafe(Compilation compilation)
    {
        // A base class has its own constructors and state, and its check would run before this type is built.
        if (_type.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) } ||
            Rules().Any(rule => InChain(rule, "Unverifiable", "VerifiableCandidate")) ||
            RuleReadsWhatCanBeSetLater(compilation))
        {
            return false;
        }

        if (_positional is null)
        {
            // A constructor of the type's own to add the check to; a primary constructor has no body.
            return _type.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared) &&
                _type.InstanceConstructors.All(c => c.DeclaringSyntaxReferences.All(r => r.GetSyntax(_cancel) is ConstructorDeclarationSyntax));
        }

        return !_positional.ParameterList!.ContainsDirectives && PartsCanBeWritten(compilation) && ReadsAsBefore(compilation);
    }

    /// <summary>Whether each part can have a property and a constructor parameter of its own.</summary>
    private bool PartsCanBeWritten(Compilation compilation)
    {
        var names = new HashSet<string>(_parts.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        return names.Count == _parts.Count &&
            !_parts.Exists(p => _type.GetMembers(p.Symbol.Name).Any(m => m.DeclaringSyntaxReferences.Any(r => r.GetSyntax(_cancel) is not ParameterSyntax))) &&
            !InitializersReadParameters(compilation);
    }

    /// <summary>Whether nothing needs a copy constructor, a setter, an entry guard or an ignored member to stay as it was.</summary>
    private bool NothingAsksForTheOldShape()
    {
        if (_type.InstanceConstructors.Any(IsCopy) || ImplementsASetter() || GuardNeeded())
        {
            return false;
        }

        return !(_type.IsValueType && _type.GetMembers().Concat(_parts.Select(p => (ISymbol)p.Symbol)).Any(HasJsonIgnore));
    }

    private bool IsCopy(IMethodSymbol c) =>
        !c.IsImplicitlyDeclared && c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, _type);

    private bool HasJsonIgnore(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "JsonIgnoreAttribute", StringComparison.Ordinal)) ||
        symbol is IParameterSymbol && _positional!.ParameterList!.ToString().Contains("JsonIgnore");

    /// <summary>With the run-time checks on, the new members would need entry guards for any argument with a fact.</summary>
    private bool GuardNeeded() =>
        _positional!.SyntaxTree.Options.PreprocessorSymbolNames.Contains("VERIFIABLE_RUNTIME_CHECKS", StringComparer.Ordinal) &&
        _parts.Exists(p => p.Symbol.Type is not { TypeKind: TypeKind.Struct, SpecialType: not SpecialType.None });

    private bool ImplementsASetter() =>
        _type.AllInterfaces.SelectMany(i => i.GetMembers().OfType<IPropertySymbol>())
            .Any(p => p.SetMethod is not null && _parts.Exists(part => string.Equals(part.Symbol.Name, p.Name, StringComparison.Ordinal)));

    private bool InitializersReadParameters(Compilation compilation) =>
        Declarations().SelectMany(d => d.Members)
            .SelectMany(m => m switch
            {
                BaseFieldDeclarationSyntax f => f.Declaration.Variables.Select(v => v.Initializer),
                PropertyDeclarationSyntax p => [p.Initializer],
                _ => [],
            })
            .Where(i => i is not null)
            .SelectMany(i => i!.DescendantNodes().OfType<IdentifierNameSyntax>())
            .Any(n => compilation.GetSemanticModel(n.SyntaxTree).GetSymbolInfo(n, _cancel).Symbol is IParameterSymbol);

    private IEnumerable<TypeDeclarationSyntax> Declarations() =>
        _type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(_cancel)).OfType<TypeDeclarationSyntax>();

    /// <summary>
    /// Whether a rule reaches, through the type's own members, one that an initializer or a later assignment can set: the
    /// check would run before it holds its value.
    /// </summary>
    private bool RuleReadsWhatCanBeSetLater(Compilation compilation)
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var open = new Stack<ISymbol>(Rules());
        while (open.Count > 0)
        {
            var member = open.Pop();
            if (!seen.Add(member))
            {
                continue;
            }

            var positional = _parts.Exists(p => string.Equals(p.Symbol.Name, member.Name, StringComparison.Ordinal));
            if (!positional && member is IPropertySymbol { SetMethod: not null } or IFieldSymbol { IsReadOnly: false, IsConst: false, IsStatic: false })
            {
                return true;
            }

            foreach (var name in member.DeclaringSyntaxReferences.SelectMany(r => r.GetSyntax(_cancel).DescendantNodes().OfType<SimpleNameSyntax>()))
            {
                if (compilation.GetSemanticModel(name.SyntaxTree).GetSymbolInfo(name, _cancel).Symbol is { IsStatic: false } used &&
                    SymbolEqualityComparer.Default.Equals(used.ContainingType, _type))
                {
                    open.Push(used);
                }
            }
        }

        return false;
    }

    /// <summary>Adds the check to each constructor that no other constructor of the type runs after.</summary>
    private bool AppendChecks(Uses uses)
    {
        foreach (var constructor in _type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared))
        {
            var syntax = (ConstructorDeclarationSyntax)constructor.DeclaringSyntaxReferences[0].GetSyntax(_cancel);
            if (ChainsToThis(syntax))
            {
                if (!ChainIsSafe(constructor, syntax, uses))
                {
                    return false;
                }

                continue;
            }

            if (string.Equals(syntax.Body?.Statements.LastOrDefault()?.ToString(), Check, StringComparison.Ordinal))
            {
                continue;
            }

            if (syntax.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>().Any())
            {
                return false;
            }

            Append(syntax);
        }

        return true;
    }

    /// <summary><c>this(...)</c> into a constructor written in source, which then has the check.</summary>
    private bool ChainsToThis(ConstructorDeclarationSyntax syntax) =>
        syntax.Initializer is { RawKind: (int)SyntaxKind.ThisConstructorInitializer } initializer &&
        !(initializer.ArgumentList.Arguments.Count == 0 && _type.InstanceConstructors.Any(c => c.IsImplicitlyDeclared && c.Parameters.Length == 0));

    /// <summary>
    /// A constructor that runs after the checked one must do nothing more, and proved code must not call it: the prover
    /// refuses <see langword="new"/> of a constructor that chains into a check.
    /// </summary>
    private static bool ChainIsSafe(IMethodSymbol constructor, ConstructorDeclarationSyntax syntax, Uses uses) =>
        syntax.ExpressionBody is null && syntax.Body?.Statements.Count == 0 && !uses.ProvedCalls.Contains(Key(constructor));

    private void Append(ConstructorDeclarationSyntax syntax)
    {
        var source = syntax.SyntaxTree.GetText(_cancel);
        var indent = Indent(source, syntax.SpanStart);
        var line = NewLine(source);
        if (syntax.ExpressionBody is { } arrow)
        {
            var body = $"{{{line}{indent}    {arrow.Expression};{line}{indent}    {Check}{line}{indent}}}";
            var start = arrow.ArrowToken.SpanStart;
            var head = source.ToString(TextSpan.FromBounds(0, start)).TrimEnd().Length;
            Edit(syntax.SyntaxTree, TextSpan.FromBounds(head, syntax.SemicolonToken.Span.End), line + indent + body);
            return;
        }

        var close = syntax.Body!.CloseBraceToken;
        var closeLine = source.Lines.GetLineFromPosition(close.SpanStart);
        if (source.ToString(TextSpan.FromBounds(closeLine.Start, close.SpanStart)).Trim().Length == 0)
        {
            Edit(syntax.SyntaxTree, new TextSpan(closeLine.Start, 0), $"{indent}    {Check}{line}");
        }
        else
        {
            var before = source.ToString(TextSpan.FromBounds(0, close.SpanStart)).TrimEnd().Length;
            Edit(syntax.SyntaxTree, TextSpan.FromBounds(before, close.SpanStart), $" {Check} ");
        }
    }

    private void AddPartial()
    {
        for (var type = _type; type is not null; type = type.ContainingType)
        {
            foreach (var declaration in type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(_cancel)).OfType<TypeDeclarationSyntax>()
                .Where(d => !d.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                Edit(declaration.SyntaxTree, new TextSpan(declaration.Keyword.SpanStart, 0), "partial ");
            }
        }
    }

    /// <summary>A record class nothing derives from is sealed, as <c>VER010</c> asks (#366).</summary>
    private async Task AddSealedAsync()
    {
        if (_type is not { TypeKind: TypeKind.Class, IsRecord: true, IsSealed: false, IsAbstract: false } ||
            (await SymbolFinder.FindDerivedClassesAsync(_type, _project.Solution, cancellationToken: _cancel).ConfigureAwait(false)).Any())
        {
            return;
        }

        _sealed = true;

        // Before `partial`, which C# wants next to the keyword.
        var declaration = Declarations().First();
        var partial = declaration.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.PartialKeyword));
        var at = partial.IsKind(SyntaxKind.PartialKeyword) ? partial.SpanStart : declaration.Keyword.SpanStart;
        if (!_edits.TryGetValue(_project.Solution.GetDocument(declaration.SyntaxTree)!.Id, out var changes) ||
            changes.FindIndex(c => c.Span.Start == at && c.Span.IsEmpty) is var found && found < 0)
        {
            Edit(declaration.SyntaxTree, new TextSpan(at, 0), "sealed ");
        }
        else
        {
            changes[found] = new TextChange(changes[found].Span, "sealed " + changes[found].NewText);
        }
    }

    private void Edit(SyntaxTree tree, TextSpan span, string text) => Edit(_project.Solution.GetDocument(tree)!.Id, span, text);

    private void Edit(DocumentId document, TextSpan span, string text)
    {
        if (!_edits.TryGetValue(document, out var changes))
        {
            _edits[document] = changes = [];
        }

        changes.Add(new TextChange(span, text));
    }

    private async Task<Solution> ApplyAsync()
    {
        var solution = _project.Solution;
        foreach (var pair in _edits)
        {
            var text = await solution.GetDocument(pair.Key)!.GetTextAsync(_cancel).ConfigureAwait(false);
            solution = solution.WithDocumentText(pair.Key, text.WithChanges(pair.Value.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length)));
        }

        return solution;
    }

    private static string Key(ISymbol symbol) =>
        symbol.OriginalDefinition.ContainingAssembly?.Name + "|" + symbol.OriginalDefinition.GetDocumentationCommentId();

    private static string CamelCase(string name)
    {
        var upper = 0;
        while (upper < name.Length && char.IsUpper(name[upper]))
        {
            upper++;
        }

        if (upper > 1 && upper < name.Length)
        {
            upper--;
        }

        var camel = name.Substring(0, upper).ToLowerInvariant() + name.Substring(upper);
        return SyntaxFacts.GetKeywordKind(camel) != SyntaxKind.None ? "@" + camel : camel;
    }

    private static string Indent(SourceText source, int position)
    {
        var line = source.Lines.GetLineFromPosition(position).ToString();
        return line.Substring(0, line.Length - line.TrimStart().Length);
    }

    private static string NewLine(SourceText source) => source.ToString().Contains("\r\n") ? "\r\n" : "\n";
}
