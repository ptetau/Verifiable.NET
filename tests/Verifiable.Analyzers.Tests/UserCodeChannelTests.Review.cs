using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#330, review of #437: code that never runs, the operator that does, and the recursion edges.</summary>
public partial class UserCodeChannelTests
{
    private static string Digits(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private const string Money = "public sealed record Money(int Cents) { public int Dollars => Cents / 100; public Money Self => this; ";

    /// <summary>An operand the program never evaluates runs nothing: nameof; sizeof and default, which can name no member.</summary>
    [Theory]
    [InlineData(Money + "public static string F() => nameof(Dollars); }", "_ = Money.F();")]
    [InlineData(Money + "public static string F(Money m) => nameof(m.Self.Dollars); }", "_ = Money.F(new Money(1));")]
    [InlineData(Money + "public static int F() => nameof(Dollars).Length; }", "_ = Money.F();")]
    [InlineData(Money + "public static int F() => sizeof(int) + default(int); }", "_ = Money.F();")]
    public async Task AnOperandThatNeverRuns_CallsNothing(string declarations, string use)
    {
        var errors = await Errors(Program(declarations, use));
        Assert.True(errors.Count == 0, Show(errors));
    }

    private const string Both = """
        public readonly record struct W(int V)
        {
            public static explicit operator W(int v) { Spec.Ensures<W>(w => w.V == 1, "unchecked"); return new W(1); }
            public static explicit operator checked W(int v) { Spec.Ensures<W>(w => w.V == 2, "checked"); return new W(2); }
        }
        """;

    /// <summary>Of an operator and its checked form, the one the compiled program runs is the one checked (the other may be broken).</summary>
    [Theory]
    [InlineData("var u = ((W, int))(1, 2); var r = u.Item1.V;", 1)]
    [InlineData("var u = checked(((W, int))(1, 2)); var r = u.Item1.V;", 2)]
    [InlineData("(W, int) u; checked { u = ((W, int))(1, 2); } var r = u.Item1.V;", 2)]
    [InlineData("var u = checked(unchecked(((W, int))(1, 2))); var r = u.Item1.V;", 1)]
    [InlineData("var p = (1, 2); var u = ((W, int))p; var r = u.Item1.V;", 1)]
    [InlineData("var p = (1, 2); var u = checked(((W, int))p); var r = u.Item1.V;", 2)]
    [InlineData("var p = (1, 2); (W, int) u; checked { u = ((W, int))p; } var r = u.Item1.V;", 2)]
    [InlineData("var p = (1, 2); var u = checked(unchecked(((W, int))p)); var r = u.Item1.V;", 1)]
    public async Task AnElementConversion_RunsTheOperatorOfItsContext(string body, int ran)
    {
        var source = Program(Both + "public static class Q { public static int F() { Spec.Ensures<int>(r => r == " + Digits(ran) + ", \"ran\"); " + body + " return r; } }", "_ = Q.F();");
        var errors = await Errors(source);
        Assert.True(errors.Count == 0, Show(errors));
        object? result = null;
        Run(source, a => result = a.GetType("N.Q")!.GetMethod("F", BindingFlags.Public | BindingFlags.Static)!.Invoke(obj: null, parameters: null));
        Assert.Equal(ran, result);
    }

    [Theory]
    [InlineData("foreach", 1)]
    [InlineData("checked { foreach", 2)]
    public async Task AForeachItemConversion_RunsTheOperatorOfItsContext(string loop, int ran)
    {
        var close = loop.Contains('{', System.StringComparison.Ordinal) ? "}" : "";
        var body = "var r = 0; " + loop + " (W w in System.Collections.Immutable.ImmutableArray.Create(5)) { Spec.LoopInvariant(r == 0 || r == " + Digits(ran) + ", \"ran\"); r = w.V; } " + close;
        var errors = await Errors(Program(Both + "public static class Q { public static int F() { Spec.Ensures<int>(r => r == 0 || r == " + Digits(ran) + ", \"ran\"); " + body + " return r; } }", "_ = Q.F();"));
        Assert.True(errors.Count == 0, Show(errors));
    }

    private static string Countdown(string next) =>
        "public sealed record C { public int V { get => 0; init { Spec.Decreases(value, \"d\"); if (value > 0) _ = new C { V = " + next + " }; } } }";

    [Fact]
    public async Task AnAccessorThatBuildsItsOwnType_IsProvedWithADecreasingMeasure()
    {
        var errors = await Errors(Program(Countdown("value - 1"), "_ = new C { V = 3 };"));
        Assert.True(errors.Count == 0, Show(errors));
    }

    [Fact]
    public async Task AnAccessorThatBuildsItsOwnType_IsRefusedWhenItsMeasureStays()
    {
        var errors = await Errors(Program(Countdown("value"), "_ = new C { V = 3 };"));
        Assert.True(errors.Exists(d => string.Equals(d.Id, "VER102", System.StringComparison.Ordinal) && Names(d, "decreases at the call to C.set_V")), Show(errors));
    }

    /// <summary>The way back from <c>B</c> to <c>A</c> goes through a field or property initializer that the constructor runs.</summary>
    [Theory]
    [InlineData("public sealed record C { public int X { get; } = Q.A(); public C() { X = 1; } }")]
    public async Task ARecursionThroughAnInitializer_IsFoundByEveryCaller(string type)
    {
        var errors = await Errors(Program(type + "public static class Q { public static int A() => B(); public static int B() { _ = new C(); return 1; } }", "_ = Q.A();"));
        Assert.True(errors.Exists(d => Names(d, "`Q.A` calls `Q.B`, which can call it back")), Show(errors));
    }

    private const string Pairs = "System.Collections.Immutable.ImmutableArray.Create(0).Select(z => (z, 2))";

    private const string ThrowsWhenChecked = """
        using Verifiable.Contracts;
        [assembly: Verifiable]
        namespace L {
        public readonly record struct W(int V)
        {
            public static explicit operator W(int v) => new W(1);
            [Unverifiable] public static explicit operator checked W(int v) => throw new System.InvalidOperationException();
        }
        }
        """;

    private const string Converted = Pairs + ".Select(p => ((L.W, int))p).First().Item1.V";

    /// <summary><see langword="checked"/> and <see langword="unchecked"/> around a lambda apply inside it: the operator that throws is not passed over.</summary>
    [Theory]
    [InlineData("return checked(" + Converted + ");", true, false)]
    [InlineData("checked { return " + Converted + "; }", true, false)]
    [InlineData("return unchecked(" + Pairs + ".Select(p => checked(((L.W, int))p)).First().Item1.V);", true, false)]
    [InlineData("return " + Converted + ";", true, true)]
    [InlineData("return unchecked(" + Converted + ");", false, true)]
    [InlineData("unchecked { return " + Converted + "; }", false, true)]
    [InlineData("return checked(" + Pairs + ".Select(p => unchecked(((L.W, int))p)).First().Item1.V);", false, false)]
    public async Task AConversionInALambda_RunsTheOperatorOfTheContextAroundIt(string body, bool throws, bool checkedProject)
    {
        var source = Program("public static class Q { public static int F() { Spec.Ensures<int>(r => r == 1, \"ran\"); " + body + " } }", "_ = Q.F();");
        var library = AnalyzerTestHarness.CompileLibraryReference(ThrowsWhenChecked, "CheckedOperatorLibrary");
        var errors = checkedProject ? await CheckedProjectErrors(source, library) : await Errors(source, library);
        Assert.True(throws ? errors.Exists(d => Names(d, "op_CheckedExplicit")) : errors.Count == 0, Show(errors));
    }

    private const string Increment = "System.Collections.Immutable.ImmutableArray.Create(a).Select(x => x + 1).First()";

    /// <summary>Arithmetic in a lambda takes the <see langword="checked"/> or <see langword="unchecked"/> around it.</summary>
    [Theory]
    [InlineData("", "return unchecked(" + Increment + ");", false, false)]
    [InlineData("", "unchecked { return " + Increment + "; }", false, false)]
    [InlineData("", "return unchecked(" + Increment + ");", true, false)]
    [InlineData("", "return checked(" + Increment + ");", false, true)]
    [InlineData("[UncheckedArithmetic] ", "return checked(" + Increment + ");", false, true)]
    [InlineData("[UncheckedArithmetic] ", "checked { return " + Increment + "; }", false, true)]
    public async Task ArithmeticInALambda_TakesTheContextAroundIt(string mark, string body, bool checkedProject, bool mustNotOverflow)
    {
        var source = Program("public static class Q { " + mark + "public static int F(int a) { " + body + " } }", "_ = Q.F(1);");
        var errors = checkedProject ? await CheckedProjectErrors(source) : await Errors(source);
        Assert.True(mustNotOverflow ? errors.Exists(d => string.Equals(d.Id, "VER102", System.StringComparison.Ordinal)) : errors.Count == 0, Show(errors));
    }

    /// <summary>A local function is refused in verified code, so no context around one decides a proof.</summary>
    [Fact]
    public async Task ALocalFunction_IsRefused()
    {
        var errors = await Errors(Program("public static class Q { public static int F(int a) { checked { int L(int x) => x + 1; return L(a); } } }", "_ = Q.F(1);"));
        Assert.True(errors.Exists(d => string.Equals(d.Id, "VER005", System.StringComparison.Ordinal)), Show(errors));
    }

    private static string IndexedCountdown(string next) =>
        "public sealed record C { public int this[int i] { get => 0; init { Spec.Decreases(value, \"d\"); if (value > 0) _ = new C { [i] = " + next + " }; } } }";

    [Fact]
    public async Task AnIndexerThatBuildsItsOwnType_IsProvedWithADecreasingMeasure()
    {
        var errors = await Errors(Program(IndexedCountdown("value - 1"), "_ = new C { [0] = 3 };"));
        Assert.True(errors.Count == 0, Show(errors));
    }

    [Fact]
    public async Task AnIndexerThatBuildsItsOwnType_IsRefusedWhenItsMeasureStays()
    {
        var errors = await Errors(Program(IndexedCountdown("value"), "_ = new C { [0] = 3 };"));
        Assert.True(errors.Exists(d => string.Equals(d.Id, "VER102", System.StringComparison.Ordinal) && Names(d, "decreases at the call to C.")), Show(errors));
    }

    private const string NeedsPositive = """
        using Verifiable.Contracts;
        [assembly: Verifiable]
        namespace L
        {
            public sealed record K(int V)
            {
                public override int GetHashCode() { Spec.Requires(V > 0, "positive"); return V; }
            }
        }
        """;

    /// <summary>
    /// A record whose compiler-written <c>GetHashCode</c> calls past a precondition of another library is not recorded as
    /// checked, whether that library's record is believed or not (#330, #394).
    /// </summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("", "[assembly: VerifiableContractMetadata(\"Needs\", \"CheckedBuild\", \"1\")]")]
    [InlineData("[PureAxiom] ", "[assembly: VerifiableContractMetadata(\"Needs\", \"CheckedBuild\", \"1\")]")]
    public async Task APreconditionOfALibrary_IsNotCalledPastByARecord(string mark, string otherBuild)
    {
        var needs = NeedsPositive.Replace("public override", mark + "public override", System.StringComparison.Ordinal)
            .Replace("namespace L", otherBuild + " namespace L", System.StringComparison.Ordinal);
        var needed = AnalyzerTestHarness.CompileLibraryReference(needs, "Needs");
        var outer = AnalyzerTestHarness.CompileLibraryReference(
            "using Verifiable.Contracts; [assembly: Verifiable] namespace O { public sealed record Outer(L.K Inner); }", "Outers", [needed]);
        var errors = await Errors(Program("", "_ = new O.Outer(new L.K(0)).GetHashCode();"), needed, outer);
        Assert.True(errors.Count > 0, Show(errors));
    }
}
