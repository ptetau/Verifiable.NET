using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Subset;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: every call the program makes goes through one list (<see cref="ExecutedCalls.Of"/>), or is refused. Each Roslyn
/// <see cref="OperationKind"/> is classified here: the kinds that run code of the program are either routed through
/// <see cref="ExecutedCalls"/> (shown on a program that makes each such call) or refused by the prover (shown on a program
/// that uses each one), and every other kind says why it runs none of its own. A kind Roslyn adds fails
/// <see cref="Every_operation_kind_is_classified"/> until someone decides which it is, so no new way to run code can skip
/// the checks unnoticed.
/// </summary>
public class OperationKindCoverageTests
{
    private enum Route
    {
        /// <summary>The calls it makes, written or not, are listed by <see cref="ExecutedCalls.Of"/>.</summary>
        Routed,

        /// <summary>Runs no code of its own: what runs is in its child operations, each classified on its own.</summary>
        NoOwnCode,

        /// <summary>Runs only members of .NET, which the manifest and the prover decide.</summary>
        FrameworkOnly,

        /// <summary>The prover refuses it (VER101), or the gatekeeper does.</summary>
        Refused,

        /// <summary>Made only in the control-flow graph the prover lowers, from operations classified here.</summary>
        ControlFlowGraphOnly,

        /// <summary>Visual Basic only, or no operation.</summary>
        NotCSharp,
    }

    // Why a kind is refused is said once, in the table that defines the subset (#368).
    private static (Route Route, string Why) Refused(OperationKind kind)
    {
        var row = SubsetTable.Operations[kind.ToString()];
        // TupleBinary alone is in the subset by itself: the gatekeeper refuses an element's user-defined operator.
        return (Route.Refused, kind == OperationKind.TupleBinary ? "an element's user-defined == or != (" + row.Condition + ")" : row.Reason);
    }

    private static readonly Dictionary<OperationKind, (Route Route, string Why)> Classified = new()
    {
        [OperationKind.None] = (Route.NotCSharp, "no operation"),
        [OperationKind.Invalid] = Refused(OperationKind.Invalid),
        [OperationKind.Block] = (Route.NoOwnCode, "its statements"),
        [OperationKind.VariableDeclarationGroup] = (Route.NoOwnCode, "its declarations"),
        [OperationKind.Switch] = (Route.NoOwnCode, "its value and its cases"),
        [OperationKind.Loop] = (Route.Routed, "foreach: GetEnumerator, MoveNext, Current, Dispose, the conversion of each item (#349); for and while run their children"),
        [OperationKind.Labeled] = (Route.NoOwnCode, "its statement"),
        [OperationKind.Branch] = (Route.NoOwnCode, "a jump"),
        [OperationKind.Empty] = (Route.NoOwnCode, "nothing"),
        [OperationKind.Return] = (Route.NoOwnCode, "its value"),
        [OperationKind.YieldBreak] = (Route.NoOwnCode, "a jump"),
        [OperationKind.YieldReturn] = (Route.NoOwnCode, "its value"),
        [OperationKind.Lock] = (Route.FrameworkOnly, "Monitor.Enter/Exit or System.Threading.Lock.EnterScope"),
        [OperationKind.Try] = (Route.NoOwnCode, "its blocks, catch clauses and finally"),
        [OperationKind.Using] = (Route.Routed, "Dispose on the way out"),
        [OperationKind.ExpressionStatement] = (Route.NoOwnCode, "its expression"),
        [OperationKind.LocalFunction] = (Route.NoOwnCode, "declares a function; a call of it is an Invocation"),
        [OperationKind.Stop] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.End] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.RaiseEvent] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.Literal] = (Route.NoOwnCode, "a constant"),
        [OperationKind.Conversion] = (Route.Routed, "a user-defined conversion, also of an element of a tuple (#349)"),
        [OperationKind.Invocation] = (Route.Routed, "the call"),
        [OperationKind.ArrayElementReference] = (Route.NoOwnCode, "an array element"),
        [OperationKind.LocalReference] = (Route.NoOwnCode, "a local"),
        [OperationKind.ParameterReference] = (Route.NoOwnCode, "a parameter"),
        [OperationKind.FieldReference] = (Route.NoOwnCode, "a field; a static one's type initialization is checked by the static-initialization rule"),
        [OperationKind.MethodReference] = (Route.NoOwnCode, "names a method; a call of the delegate is an Invocation"),
        [OperationKind.PropertyReference] = (Route.Routed, "the get, set or init accessor"),
        [OperationKind.EventReference] = (Route.NoOwnCode, "names an event; its accessors run in an EventAssignment"),
        [OperationKind.Unary] = (Route.Routed, "a user-defined operator"),
        [OperationKind.Binary] = (Route.Routed, "a user-defined operator, operator true/false, a concatenation's ToString"),
        [OperationKind.Conditional] = (Route.NoOwnCode, "its condition and branches"),
        [OperationKind.Coalesce] = (Route.Routed, "a user-defined conversion of its value, also of an element of a tuple (#349)"),
        [OperationKind.AnonymousFunction] = (Route.NoOwnCode, "makes a function; its body runs when it is invoked"),
        [OperationKind.ObjectCreation] = (Route.Routed, "the constructor"),
        [OperationKind.TypeParameterObjectCreation] = Refused(OperationKind.TypeParameterObjectCreation),
        [OperationKind.ArrayCreation] = (Route.NoOwnCode, "a new array"),
        [OperationKind.InstanceReference] = (Route.NoOwnCode, "this"),
        [OperationKind.IsType] = (Route.NoOwnCode, "a type test"),
        [OperationKind.Await] = Refused(OperationKind.Await),
        [OperationKind.SimpleAssignment] = (Route.NoOwnCode, "its target's accessor is routed through the PropertyReference"),
        [OperationKind.CompoundAssignment] = (Route.Routed, "a user-defined operator and conversions"),
        [OperationKind.Parenthesized] = (Route.NoOwnCode, "its operand"),
        [OperationKind.EventAssignment] = Refused(OperationKind.EventAssignment),
        [OperationKind.ConditionalAccess] = (Route.NoOwnCode, "its operation, run when the value is not null"),
        [OperationKind.ConditionalAccessInstance] = (Route.NoOwnCode, "the value tested"),
        [OperationKind.InterpolatedString] = (Route.NoOwnCode, "its parts; each hole is an Interpolation"),
        [OperationKind.AnonymousObjectCreation] = (Route.NoOwnCode, "a constructor the compiler writes, which only stores"),
        [OperationKind.ObjectOrCollectionInitializer] = (Route.NoOwnCode, "its Add calls are Invocations, its member stores PropertyReferences"),
        [OperationKind.MemberInitializer] = (Route.NoOwnCode, "its member is a PropertyReference, its initializer an ObjectOrCollectionInitializer"),
        [Enum.Parse<OperationKind>("CollectionElementInitializer")] = Refused(Enum.Parse<OperationKind>("CollectionElementInitializer")),
        [OperationKind.NameOf] = (Route.NoOwnCode, "a constant"),
        [OperationKind.Tuple] = (Route.FrameworkOnly, "ValueTuple's constructor"),
        [OperationKind.DynamicObjectCreation] = Refused(OperationKind.DynamicObjectCreation),
        [OperationKind.DynamicMemberReference] = Refused(OperationKind.DynamicMemberReference),
        [OperationKind.DynamicInvocation] = Refused(OperationKind.DynamicInvocation),
        [OperationKind.DynamicIndexerAccess] = Refused(OperationKind.DynamicIndexerAccess),
        [OperationKind.TranslatedQuery] = (Route.NoOwnCode, "its Select, Where, ... are Invocations"),
        [OperationKind.DelegateCreation] = (Route.NoOwnCode, "makes a delegate; a call of it is an Invocation"),
        [OperationKind.DefaultValue] = (Route.NoOwnCode, "default(T) runs no constructor"),
        [OperationKind.TypeOf] = (Route.NoOwnCode, "a type"),
        [OperationKind.SizeOf] = (Route.NoOwnCode, "a constant"),
        [OperationKind.AddressOf] = Refused(OperationKind.AddressOf),
        [OperationKind.IsPattern] = (Route.NoOwnCode, "its value and pattern"),
        [OperationKind.Increment] = (Route.Routed, "a user-defined operator"),
        [OperationKind.Throw] = (Route.NoOwnCode, "its exception, made by an ObjectCreation"),
        [OperationKind.Decrement] = (Route.Routed, "a user-defined operator"),
        [OperationKind.DeconstructionAssignment] = (Route.Routed, "Deconstruct, and the conversion of each part to its target (#349)"),
        [OperationKind.DeclarationExpression] = (Route.NoOwnCode, "declares a local"),
        [OperationKind.OmittedArgument] = (Route.NoOwnCode, "nothing"),
        [OperationKind.FieldInitializer] = (Route.NoOwnCode, "its value; a static one is checked by the static-initialization rule"),
        [OperationKind.VariableInitializer] = (Route.NoOwnCode, "its value"),
        [OperationKind.PropertyInitializer] = (Route.NoOwnCode, "its value; a static one is checked by the static-initialization rule"),
        [OperationKind.ParameterInitializer] = (Route.NoOwnCode, "a constant default"),
        [OperationKind.ArrayInitializer] = (Route.NoOwnCode, "its elements"),
        [OperationKind.VariableDeclarator] = (Route.NoOwnCode, "its initializer"),
        [OperationKind.VariableDeclaration] = (Route.NoOwnCode, "its declarators"),
        [OperationKind.Argument] = (Route.NoOwnCode, "its value; C# shows a conversion as a Conversion"),
        [OperationKind.CatchClause] = (Route.NoOwnCode, "its filter and handler"),
        [OperationKind.SwitchCase] = (Route.NoOwnCode, "its clauses and body"),
        [OperationKind.CaseClause] = (Route.NoOwnCode, "a constant or pattern"),
        [OperationKind.InterpolatedStringText] = (Route.NoOwnCode, "text"),
        [OperationKind.Interpolation] = (Route.Routed, "the ToString of its value"),
        [OperationKind.ConstantPattern] = (Route.NoOwnCode, "a comparison with a constant, built in"),
        [OperationKind.DeclarationPattern] = (Route.NoOwnCode, "a type test"),
        [OperationKind.TupleBinary] = Refused(OperationKind.TupleBinary),
        [OperationKind.MethodBody] = (Route.NoOwnCode, "its body"),
        [OperationKind.ConstructorBody] = (Route.NoOwnCode, "its body; : base(...) is an Invocation"),
        [OperationKind.Discard] = (Route.NoOwnCode, "nothing"),
        [OperationKind.FlowCapture] = (Route.ControlFlowGraphOnly, "a captured value"),
        [OperationKind.FlowCaptureReference] = (Route.ControlFlowGraphOnly, "a captured value"),
        [OperationKind.IsNull] = (Route.ControlFlowGraphOnly, "a null test"),
        [OperationKind.CaughtException] = (Route.ControlFlowGraphOnly, "the exception a handler caught"),
        [OperationKind.StaticLocalInitializationSemaphore] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.FlowAnonymousFunction] = (Route.ControlFlowGraphOnly, "makes a function"),
        [OperationKind.CoalesceAssignment] = (Route.NoOwnCode, "its target's accessors are routed through the PropertyReference"),
        [OperationKind.Range] = (Route.FrameworkOnly, "System.Range"),
        [OperationKind.ReDim] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.ReDimClause] = (Route.NotCSharp, "Visual Basic"),
        [OperationKind.RecursivePattern] = (Route.Routed, "Deconstruct"),
        [OperationKind.DiscardPattern] = (Route.NoOwnCode, "matches anything"),
        [OperationKind.SwitchExpression] = (Route.NoOwnCode, "its value and arms"),
        [OperationKind.SwitchExpressionArm] = (Route.NoOwnCode, "its pattern, guard and value"),
        [OperationKind.PropertySubpattern] = (Route.NoOwnCode, "its member is a PropertyReference"),
        [OperationKind.UsingDeclaration] = (Route.Routed, "Dispose at the end of the scope"),
        [OperationKind.NegatedPattern] = (Route.NoOwnCode, "its pattern"),
        [OperationKind.BinaryPattern] = (Route.NoOwnCode, "its patterns"),
        [OperationKind.TypePattern] = (Route.NoOwnCode, "a type test"),
        [OperationKind.RelationalPattern] = (Route.NoOwnCode, "a comparison with a constant, built in"),
        [OperationKind.With] = (Route.Routed, "a record class's clone; its initializer's accessors are PropertyReferences"),
        [OperationKind.InterpolatedStringHandlerCreation] = (Route.NoOwnCode, "the handler's constructor is an ObjectCreation"),
        [OperationKind.InterpolatedStringAddition] = (Route.NoOwnCode, "its parts"),
        [OperationKind.InterpolatedStringAppendLiteral] = (Route.NoOwnCode, "its Append call is an Invocation"),
        [OperationKind.InterpolatedStringAppendFormatted] = (Route.NoOwnCode, "its Append call is an Invocation"),
        [OperationKind.InterpolatedStringAppendInvalid] = (Route.NoOwnCode, "its Append call is an Invocation"),
        [OperationKind.InterpolatedStringHandlerArgumentPlaceholder] = (Route.NoOwnCode, "a value already computed"),
        [OperationKind.FunctionPointerInvocation] = Refused(OperationKind.FunctionPointerInvocation),
        [OperationKind.ListPattern] = (Route.Routed, "Length or Count, and the indexer"),
        [OperationKind.SlicePattern] = (Route.Routed, "Slice"),
        [OperationKind.ImplicitIndexerReference] = (Route.Routed, "Length or Count, and the indexer or Slice"),
        [OperationKind.Utf8String] = (Route.NoOwnCode, "a constant"),
        [OperationKind.Attribute] = (Route.NoOwnCode, "metadata, not run by the method"),
        [OperationKind.InlineArrayAccess] = (Route.NoOwnCode, "an element of an inline array"),
        [OperationKind.CollectionExpression] = (Route.Routed, "its [CollectionBuilder] method or constructor (the prover refuses one of the program)"),
        [OperationKind.Spread] = Refused(OperationKind.Spread),
    };

    [Fact]
    public void Every_operation_kind_is_classified()
    {
        var missing = Enum.GetValues<OperationKind>().Distinct().Where(k => !Classified.ContainsKey(k)).ToArray();
        Assert.True(missing.Length == 0,
            "These operation kinds are not classified: " + string.Join(", ", missing) +
            ". Decide whether each can run code of the program: list its calls in ExecutedCalls.Of, or make the prover refuse it, and classify it here (#330).");
    }

    // One call of code of the program through each routed kind.
    private const string RoutedProgram = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        public sealed class R : IDisposable
        {
            public int P { get; set; }
            public void Dispose() { }
            public override string ToString() => "r";
            public void Deconstruct(out int a, out int b) { a = 1; b = 2; }
            public static R operator +(R a, R b) => a;
            public static R operator -(R a) => a;
            public static R operator ++(R a) => a;
            public static R operator --(R a) => a;
            public static explicit operator int(R r) => 1;
        }
        public readonly struct B
        {
            public static bool operator true(B b) => true;
            public static bool operator false(B b) => false;
            public static B operator &(B a, B b) => a;
            public static B operator |(B a, B b) => a;
        }
        public readonly struct A { public static implicit operator C(A a) => default; }
        public readonly struct TW { public static implicit operator TW(int v) => default; }
        public readonly struct C { }
        public sealed record RC(int X);
        public sealed class L
        {
            public int Length => 2;
            public int this[int i] => i;
            public L Slice(int start, int length) => this;
        }
        public sealed class E { public Enumerator GetEnumerator() => default; }
        public struct Enumerator { public int Current => 0; public bool MoveNext() => false; }
        [CollectionBuilder(typeof(BagBuilder), nameof(BagBuilder.Create))]
        public sealed class Bag : IEnumerable<int>
        {
            public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public static class BagBuilder { public static Bag Create(ReadOnlySpan<int> items) => new Bag(); }
        public static class U
        {
            public static int F() => 1;
            public static string M(R r, RC rc, B b, A? a, L l)
            {
                U.F();
                var made = new R();
                var p = r.P;
                var copy = rc with { };
                using (r) { }
                using var d = new R();
                foreach (var x in new E()) { }
                var (one, two) = r;
                var isPair = r is (1, 2);
                var isList = l is [0, ..];
                var isSlice = l is [0, .. var rest];
                var last = l[^1];
                var hole = $"{r}";
                var sum = r + r;
                var both = b && b;
                var neg = -r;
                var n = (int)r;
                var acc = r;
                acc += r;
                acc++;
                acc--;
                C c = a ?? default(C);
                Bag bag = [];
                (int, int) pair = (1, 2);
                (TW, int) converted = pair;
                (TW first, int second) = pair;
                return "x" + r;
            }
        }
        """;

    [Fact]
    public async Task Routed_kinds_are_listed_by_ExecutedCalls()
    {
        var compilation = CSharpCompilation.Create("t",
            [CSharpSyntaxTree.ParseText(RoutedProgram, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var tree = compilation.SyntaxTrees[0];
        var body = (await tree.GetRootAsync()).DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "M");
        var operations = compilation.GetSemanticModel(tree).GetOperation(body)!.DescendantsAndSelf().ToList();

        var notListed = Classified.Where(e => e.Value.Route == Route.Routed).Select(e => e.Key)
            .Where(kind => !operations.Exists(op => op.Kind == kind && ExecutedCalls.Of(op).Any(call =>
                call.Method is { ContainingType: { } type } && !type.DeclaringSyntaxReferences.IsDefaultOrEmpty)))
            .ToArray();
        Assert.True(notListed.Length == 0, "ExecutedCalls.Of lists no call of the program's code for: " + string.Join(", ", notListed));
    }

    // #349: each statement runs TW's conversion, though C# shows no conversion operation that is user-defined for it.
    private const string HiddenConversionProgram = """
        using System.Collections.Immutable;
        public readonly struct TW { public static implicit operator TW(int v) => default; }
        public static class U
        {
            public static void M((int, int) pair, (int, (int, int)) nested, (int, int)? maybe, ImmutableArray<int> items, ImmutableArray<(int, int)> pairs)
            {
                (TW, int) converted = pair;
                var cast = ((TW, int))pair;
                (TW, int)? lifted = pair;
                (TW, int)? liftedBoth = maybe;
                (TW, (TW, int)) inner = nested;
                (TW first, int second) = pair;
                (int a, (TW b, int c)) = nested;
                (int d, (TW, int) e) = nested;
                (TW, int) fallback = maybe ?? default((TW, int));
                foreach (TW item in items) { }
                foreach ((TW, int) p in pairs) { }
                foreach ((TW f, int g) in pairs) { }
            }
        }
        """;

    [Fact]
    public async Task Conversions_inside_tuples_and_deconstructions_are_listed()
    {
        var compilation = CSharpCompilation.Create("t",
            [CSharpSyntaxTree.ParseText(HiddenConversionProgram)],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var tree = compilation.SyntaxTrees[0];
        var model = compilation.GetSemanticModel(tree);
        var body = (await tree.GetRootAsync()).DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "M").Body!;

        var missed = body.Statements
            .Where(statement => !model.GetOperation(statement)!.DescendantsAndSelf().Any(op => ExecutedCalls.Of(op).Any(call =>
                call.Kind == ExecutedCallKind.ImplicitOperator && call.Method is { Name: "op_Implicit", ContainingType.Name: "TW" })))
            .Select(statement => statement.ToString())
            .ToArray();
        Assert.True(missed.Length == 0, "ExecutedCalls.Of does not list TW's conversion in: " + string.Join(" | ", missed));
    }

    // A [Verifiable] method that uses each refused kind (the kinds that build only as unsafe code or with errors are not run).
    public static TheoryData<string, string> RefusedPrograms() => new()
    {
        { nameof(OperationKind.TypeParameterObjectCreation), "public static int G<T>() where T : new() { var t = new T(); return 1; }" },
        { nameof(OperationKind.EventAssignment), "public static int G(Ev e) { e.Changed += null; return 1; }" },
        { nameof(OperationKind.Await), "public static async System.Threading.Tasks.Task<int> G(System.Threading.Tasks.Task<int> t) => await t;" },
        { nameof(OperationKind.Spread), "public static int G(System.Collections.Immutable.ImmutableArray<int> xs) { System.Collections.Immutable.ImmutableArray<int> ys = [.. xs]; return 1; }" },
        { nameof(OperationKind.TupleBinary), "public static bool G(Op a, Op b) => (a, 1) == (b, 1);" },
    };

    [Theory]
    [MemberData(nameof(RefusedPrograms))]
    public async Task Refused_kinds_are_refused(string kind, string member)
    {
        var source = $$"""
            using System;
            using Verifiable.Contracts;
            public sealed class Ev { public event Action? Changed { add { } remove { } } }
            public readonly struct Op
            {
                public static bool operator ==(Op a, Op b) => true;
                public static bool operator !=(Op a, Op b) => false;
                public override bool Equals(object? o) => true;
                public override int GetHashCode() => 0;
            }
            [Verifiable]
            public static class V
            {
                {{member}}
            }
            """;
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText(source)],
            AnalyzerTestHarness.CollectDefaultReferences(null), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var tree = compilation.SyntaxTrees[0];
        var method = (await tree.GetRootAsync()).DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "G");
        Assert.Contains(compilation.GetSemanticModel(tree).GetOperation(method)!.DescendantsAndSelf(), op => op.Kind == Enum.Parse<OperationKind>(kind));

        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var line = source.Split('\n').ToList().FindIndex(l => l.Contains(" G(", StringComparison.Ordinal) || l.Contains(" G<", StringComparison.Ordinal));
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Location.GetLineSpan().StartLinePosition.Line == line),
            $"{kind} was not refused:\n" + string.Join('\n', diags.Select(d => d.Id + " " + d.Severity.ToString() + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
    }
}
