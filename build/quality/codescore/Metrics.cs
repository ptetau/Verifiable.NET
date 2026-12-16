using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Codescore;

/// <summary>A call as the code writes it (<c>f</c>, <c>this.f</c>, <c>X.f</c>, or <c>.f</c> for another receiver) and its argument count.</summary>
internal readonly record struct CallSite(string Name, int Arguments);

/// <summary>The metrics of one function. build/quality/codescore-metrics.md gives the rule for each.</summary>
internal sealed record Scores(
    int Cognitive, int Cyclomatic, BigInteger NPath, int Nesting, int Exits, int Lines, int Params, int FanOut,
    bool Recursive, IReadOnlyList<CallSite> Calls)
{
    public static readonly string[] Names = ["cognitive", "cyclomatic", "npath", "nesting", "exits", "lines", "params", "fan_out"];

    public BigInteger this[string metric] => metric switch
    {
        "cognitive" => Cognitive,
        "cyclomatic" => Cyclomatic,
        "npath" => NPath,
        "nesting" => Nesting,
        "exits" => Exits,
        "lines" => Lines,
        "params" => Params,
        "fan_out" => FanOut,
        _ => throw new ArgumentException($"unknown metric {metric}", nameof(metric)),
    };
}

internal static class Metrics
{
    /// <summary>Measure one function. siblings: the functions with the same name in the same file.</summary>
    public static Scores Measure(FunctionDecl decl, IReadOnlyList<FunctionDecl> siblings)
    {
        var nodes = decl.Roots.SelectMany(r => Inner(r, lambdas: true)).ToList();
        var calls = nodes.OfType<InvocationExpressionSyntax>().Select(CallOf).OfType<CallSite>().Distinct().ToList();
        var own = RecursiveCalls(decl, calls, siblings);
        var cognitive = new CognitiveWalker();
        foreach (var root in decl.Roots)
        {
            cognitive.Visit(root, 0);
        }
        return new Scores(
            cognitive.Score + (own.Count > 0 ? 1 : 0),
            1 + nodes.Sum(Decisions),
            Paths.Of(decl),
            cognitive.Depth,
            1 + decl.Roots.SelectMany(r => Inner(r, lambdas: false)).Count(n => n is ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax),
            CodeLines(decl),
            decl.Signature.Count,
            calls.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count(n => !own.Contains(n)),
            own.Count > 0,
            calls);
    }

    /// <summary>Each node of one function: never into a local function or a type, and into a lambda only when asked.</summary>
    public static IEnumerable<SyntaxNode> Inner(SyntaxNode root, bool lambdas) =>
        root.DescendantNodesAndSelf(n => n == root || !Stops(n, lambdas)).Where(n => n == root || !Stops(n, lambdas));

    public static bool IsBoolOp(SyntaxNode node) =>
        node.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.AndPattern or SyntaxKind.OrPattern;

    /// <summary>True when node continues the run of its left operand: <c>a &amp;&amp; b &amp;&amp; c</c> is one run, and so is <c>(a &amp;&amp; b) &amp;&amp; c</c>.</summary>
    public static bool ContinuesRun(SyntaxNode node)
    {
        SyntaxNode left = node switch
        {
            BinaryExpressionSyntax b => b.Left,
            BinaryPatternSyntax p => p.Left,
            _ => node,
        };
        while (true)
        {
            if (left is ParenthesizedExpressionSyntax e) { left = e.Expression; }
            else if (left is ParenthesizedPatternSyntax p) { left = p.Pattern; }
            else { break; }
        }
        return left != node && left.IsKind(node.Kind());
    }

    private static bool Stops(SyntaxNode node, bool lambdas) =>
        node is LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax || (!lambdas && node is AnonymousFunctionExpressionSyntax);

    /// <summary>The cyclomatic decision points of one node.</summary>
    private static int Decisions(SyntaxNode node) => node switch
    {
        IfStatementSyntax or CatchClauseSyntax or ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax
            or WhenClauseSyntax or CatchFilterClauseSyntax or ForStatementSyntax or CommonForEachStatementSyntax
            or WhileStatementSyntax or DoStatementSyntax => 1,
        BinaryExpressionSyntax b => b.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression ? 1 : 0,
        BinaryPatternSyntax => 1,
        SwitchStatementSyntax s => Math.Max(0, s.Sections.Sum(x => x.Labels.Count) - 1),
        SwitchExpressionSyntax s => Math.Max(0, s.Arms.Count - 1),
        _ => 0,
    };

    private static CallSite? CallOf(InvocationExpressionSyntax call)
    {
        var count = call.ArgumentList.Arguments.Count;
        return call.Expression switch
        {
            IdentifierNameSyntax { Identifier.ValueText: "nameof" } => null,
            SimpleNameSyntax name => new CallSite(name.Identifier.ValueText, count),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } m => new CallSite($"this.{m.Name.Identifier.ValueText}", count),
            MemberAccessExpressionSyntax { Expression: SimpleNameSyntax receiver } m =>
                new CallSite($"{receiver.Identifier.ValueText}.{m.Name.Identifier.ValueText}", count),
            MemberAccessExpressionSyntax m => new CallSite($".{m.Name.Identifier.ValueText}", count),
            MemberBindingExpressionSyntax m => new CallSite($".{m.Name.Identifier.ValueText}", count),
            _ => null,
        };
    }

    /// <summary>The call names of decl that reach decl itself, when no other overload accepts the same argument count.</summary>
    private static HashSet<string> RecursiveCalls(FunctionDecl decl, List<CallSite> calls, IReadOnlyList<FunctionDecl> siblings)
    {
        var own = new HashSet<string>(StringComparer.Ordinal);
        if (decl.Kind is not (FunctionKind.Method or FunctionKind.LocalFunction))
        {
            return own;
        }
        var simple = decl.SimpleName;
        foreach (var call in calls)
        {
            var named = call.Name == simple || call.Name == $"this.{simple}"
                || (decl.Kind == FunctionKind.Method && decl.TypeName is not null && call.Name == $"{decl.TypeName}.{simple}");
            if (named && Accepts(decl, call.Arguments) && !siblings.Any(s => !ReferenceEquals(s, decl) && Accepts(s, call.Arguments)))
            {
                own.Add(call.Name);
            }
        }
        return own;
    }

    private static bool Accepts(FunctionDecl decl, int arguments) => decl.MinArgs <= arguments && arguments <= decl.MaxArgs;

    /// <summary>The lines of the function that hold code: a line with only a comment, or a blank line, does not count.</summary>
    private static int CodeLines(FunctionDecl decl)
    {
        var lines = new HashSet<int>();
        foreach (var token in decl.SpanNodes.SelectMany(n => n.DescendantTokens()))
        {
            var span = token.SyntaxTree!.GetLineSpan(token.Span);
            for (var line = span.StartLinePosition.Line; line <= span.EndLinePosition.Line; line++)
            {
                lines.Add(line);
            }
        }
        return lines.Count;
    }
}

/// <summary>Cognitive complexity and the deepest nesting of one function, as Sonar S3776 counts them.</summary>
internal sealed class CognitiveWalker
{
    public int Score { get; private set; }

    public int Depth { get; private set; }

    public void Visit(SyntaxNode node, int nest)
    {
        switch (node)
        {
            case LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax:
                return;
            case IfStatementSyntax ifStatement:
                VisitIf(ifStatement, nest, isElseIf: false);
                return;
            case ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                or SwitchStatementSyntax or SwitchExpressionSyntax or ConditionalExpressionSyntax or CatchClauseSyntax:
                Score += 1 + nest;
                VisitNested(node, nest);
                return;
            case AnonymousFunctionExpressionSyntax:
                VisitNested(node, nest);
                return;
        }
        if (Metrics.IsBoolOp(node) && !Metrics.ContinuesRun(node))
        {
            Score++;
        }
        foreach (var child in node.ChildNodes())
        {
            Visit(child, nest);
        }
    }

    /// <summary>All of a structure is one level deeper: its body, and its condition too.</summary>
    private void VisitNested(SyntaxNode node, int nest)
    {
        Depth = Math.Max(Depth, nest + 1);
        foreach (var child in node.ChildNodes())
        {
            Visit(child, nest + 1);
        }
    }

    private void VisitIf(IfStatementSyntax node, int nest, bool isElseIf)
    {
        Score += isElseIf ? 1 : 1 + nest;
        Depth = Math.Max(Depth, nest + 1);
        Visit(node.Condition, nest + 1);
        Visit(node.Statement, nest + 1);
        if (node.Else is null)
        {
            return;
        }
        if (node.Else.Statement is IfStatementSyntax elseIf)
        {
            VisitIf(elseIf, nest, isElseIf: true);
            return;
        }
        Score++;
        Visit(node.Else.Statement, nest + 1);
    }
}

/// <summary>NPath: the number of paths through a function, without loops. It has no upper limit.</summary>
internal static class Paths
{
    public static BigInteger Of(FunctionDecl decl)
    {
        if (decl.Kind == FunctionKind.TopLevel)
        {
            return Product(decl.Roots.OfType<GlobalStatementSyntax>().Select(g => g.Statement));
        }
        return decl.Roots is [BlockSyntax block] ? Product(block.Statements) : InExpressions(decl.Roots);
    }

    private static BigInteger Product(IEnumerable<StatementSyntax> statements) =>
        statements.Aggregate(BigInteger.One, (total, s) => total * OfStatement(s));

    private static BigInteger OfBody(StatementSyntax? body) => body switch
    {
        null => BigInteger.One,
        BlockSyntax block => Product(block.Statements),
        _ => OfStatement(body),
    };

    private static BigInteger OfStatement(StatementSyntax statement) => statement switch
    {
        BlockSyntax block => Product(block.Statements),
        IfStatementSyntax s => (OfBody(s.Statement) + OfBody(s.Else?.Statement) + BoolOps(s.Condition)) * InExpressions([s.Condition]),
        ForStatementSyntax s => (OfBody(s.Statement) + 1 + BoolOps(s.Condition)) * InExpressions(s.ChildNodes().Where(n => n != s.Statement)),
        CommonForEachStatementSyntax s => (OfBody(s.Statement) + 1) * InExpressions(s.ChildNodes().Where(n => n != s.Statement)),
        WhileStatementSyntax s => (OfBody(s.Statement) + 1 + BoolOps(s.Condition)) * InExpressions([s.Condition]),
        DoStatementSyntax s => (OfBody(s.Statement) + 1 + BoolOps(s.Condition)) * InExpressions([s.Condition]),
        TryStatementSyntax s => (Product(s.Block.Statements) + s.Catches.Aggregate(BigInteger.Zero, (sum, c) => sum + Product(c.Block.Statements)))
            * (s.Finally is null ? BigInteger.One : Product(s.Finally.Block.Statements)),
        SwitchStatementSyntax s => OfSwitch(s) * InExpressions([s.Expression]),
        UsingStatementSyntax s => OfBody(s.Statement) * InExpressions(s.ChildNodes().Where(n => n != s.Statement)),
        LockStatementSyntax s => OfBody(s.Statement) * InExpressions([s.Expression]),
        FixedStatementSyntax s => OfBody(s.Statement) * InExpressions([s.Declaration]),
        CheckedStatementSyntax s => Product(s.Block.Statements),
        UnsafeStatementSyntax s => Product(s.Block.Statements),
        LabeledStatementSyntax s => OfBody(s.Statement),
        LocalFunctionStatementSyntax => BigInteger.One,
        _ => InExpressions([statement]),
    };

    /// <summary>The sum of the paths of each case body, plus 1 when there is no <c>default</c>. Labels that share a body are one.</summary>
    private static BigInteger OfSwitch(SwitchStatementSyntax statement)
    {
        var paths = statement.Sections.Aggregate(BigInteger.Zero, (sum, section) => sum + Product(section.Statements));
        var hasDefault = statement.Sections.Any(s => s.Labels.Any(l => l is DefaultSwitchLabelSyntax));
        return paths + (hasDefault ? 0 : 1);
    }

    /// <summary>The boolean operators in an expression. The statements of a lambda are counted by <see cref="InExpressions"/>.</summary>
    private static int BoolOps(SyntaxNode? node) =>
        node is null ? 0 : Walk(node).Count(Metrics.IsBoolOp);

    /// <summary>The paths through expressions: each ternary, switch expression and statement lambda multiplies.</summary>
    private static BigInteger InExpressions(IEnumerable<SyntaxNode> nodes)
    {
        var total = BigInteger.One;
        foreach (var node in nodes.SelectMany(Walk))
        {
            total *= node switch
            {
                AnonymousFunctionExpressionSyntax { Block: { } block } => Product(block.Statements),
                ConditionalExpressionSyntax c => 2 + BoolOps(c.Condition),
                SwitchExpressionSyntax s => s.Arms.Count + (s.Arms.Any(a => a.Pattern is DiscardPatternSyntax && a.WhenClause is null) ? 0 : 1),
                _ => BigInteger.One,
            };
        }
        return total;
    }

    /// <summary>Each node of an expression. A lambda with a block is given, and not entered: its statements are counted apart.</summary>
    private static IEnumerable<SyntaxNode> Walk(SyntaxNode root) =>
        root.DescendantNodesAndSelf(n => !Closed(n)).Where(n => n is not (LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax));

    private static bool Closed(SyntaxNode node) =>
        node is LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax or AnonymousFunctionExpressionSyntax { Block: not null };
}
