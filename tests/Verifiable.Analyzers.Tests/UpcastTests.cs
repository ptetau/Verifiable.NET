using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #243: a derived record or class used as its base class (an argument, a local, a returned value). The upcast keeps null
/// and the base class's stored fields; what would need the runtime type (equality, type tests, casts back down) is refused.
/// Before the fix every claim of the caller was VER103, a Z3 sort error.
/// </summary>
public class UpcastTests
{
    private const string Shapes = """
        using Verifiable.Contracts;
        public record Shape(int Size);
        public sealed record Square(int Size) : Shape(Size);
        public record Mid(int Size, int Extra) : Shape(Size);
        public sealed record Leaf(int Size, int Extra, int More) : Mid(Size, Extra);
        public sealed record Pair(int Size, int Other) : Shape(Size);
        """;

    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Msg(Diagnostic d) => d.GetMessage();

    private static string Show(Diagnostic[] diags) =>
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id}: {Msg(d)}"));

    /// <summary>No error, and no sign of a sort error or an unchecked assumption.</summary>
    private static void AssertProved(Diagnostic[] diags) =>
        Assert.False(
            diags.Any(d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "VER106"),
            Show(diags));

    private static void AssertNoSortError(Diagnostic[] diags) =>
        Assert.DoesNotContain(diags, d => d.Id == "VER103" || Msg(d).Contains("incompatible", StringComparison.Ordinal) || Msg(d).Contains("Sort mismatch", StringComparison.Ordinal));

    private static void AssertRefuted(Diagnostic[] diags, string method)
    {
        AssertNoSortError(diags);
        Assert.True(diags.Any(d => d.Id == "VER102" && Msg(d).Contains(method, StringComparison.Ordinal)), Show(diags));
    }

    private static void AssertRefused(Diagnostic[] diags, string method, string reason)
    {
        AssertNoSortError(diags);
        Assert.True(
            diags.Any(d => d.Id == "VER101" && Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));
    }

    [Fact]
    public async Task TheIssueReproIsProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            public record Shape(int Size);
            public sealed record Square(int Size) : Shape(Size);
            [Verifiable] public static class Shapes
            {
                public static int Twice(Shape s)
                {
                    Spec.Requires(s is not null && s.Size >= 0 && s.Size <= 1000, "s");
                    Spec.Ensures<int>(r => r >= 0, "nn");
                    return s.Size * 2;
                }

                public static int Check(Square sq)
                {
                    Spec.Requires(sq is not null && sq.Size >= 0 && sq.Size <= 1000, "sq");
                    Spec.Ensures<int>(r => r >= 0, "nn");
                    return Twice(sq);
                }
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task AnAbstractBaseWithNoMembersIsProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            public abstract record Shape;
            public sealed record Square(int Side) : Shape;
            [Verifiable] public static class Shapes
            {
                public static bool IsSmall(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<bool>(r => r, "t"); return true; }
                public static bool Check(Square sq) { Spec.Requires(sq is not null && sq.Side < 10, "sq"); Spec.Ensures<bool>(r => r, "t"); return IsSmall(sq); }
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task TheCalleeContractHoldsForTheDerivedFields()
    {
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static int SizeOf(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == s.Size, "size"); return s.Size; }
                public static int Exact(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<int>(r => r == sq.Size, "ok"); return SizeOf(sq); }
                public static int TwoLevels(Leaf l) { Spec.Requires(l is not null, "l"); Spec.Ensures<int>(r => r == l.Size, "ok"); return SizeOf(l); }
                public static int ThroughMid(Leaf l) { Spec.Requires(l is not null, "l"); Spec.Ensures<int>(r => r == l.Extra, "ok"); Mid m = l; return m.Extra; }
                public static int InTheContract(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<int>(r => r == SizeOf(sq), "ok"); return sq.Size; }
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task AClaimTheBaseViewDoesNotSupportIsRefuted()
    {
        // A wrong upcast (one that took another field of the derived record, or lost the link to it) would prove these.
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static int SizeOf(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == s.Size, "size"); return s.Size; }
                public static int OtherField(Pair p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == p.Other, "wrong"); return SizeOf(p); }
                public static int DerivedOnly(Leaf l) { Spec.Requires(l is not null, "l"); Spec.Ensures<int>(r => r == l.More, "wrong"); return SizeOf(l); }
            }
            """);
        AssertRefuted(diags, "C.OtherField");
        AssertRefuted(diags, "C.DerivedOnly");
    }

    [Fact]
    public async Task AComputedBaseArgumentIsWhatTheBaseTypeSees()
    {
        // Size is twice Side, so the base view is never Side unless both are zero.
        var diags = await Run("""
            using Verifiable.Contracts;
            public record Shape(int Size);
            public sealed record Scaled(int Side) : Shape(Side * 2);
            [Verifiable] public static class C
            {
                public static int SizeOf(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == s.Size, "size"); return s.Size; }
                public static int Side(Scaled t) { Spec.Requires(t is not null && t.Side >= 0 && t.Side <= 100, "t"); Spec.Ensures<int>(r => r == t.Side, "wrong"); return SizeOf(t); }
            }
            """);
        AssertRefuted(diags, "C.Side");
    }

    [Fact]
    public async Task NullStaysNull()
    {
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static bool IsNull(Shape? s) { Spec.Ensures<bool>(r => r == (s is null), "null"); return s is null; }
                public static bool Same(Square? sq) { Spec.Ensures<bool>(r => r == (sq is null), "ok"); return IsNull(sq); }
                public static bool Wrong(Square? sq) { Spec.Ensures<bool>(r => r, "wrong"); return IsNull(sq); }
                public static bool WrongToo(Square? sq) { Spec.Ensures<bool>(r => !r, "wrong"); return IsNull(sq); }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("C.Same", StringComparison.Ordinal));
        AssertRefuted(diags, "C.Wrong fails");
        AssertRefuted(diags, "C.WrongToo");
    }

    [Fact]
    public async Task LocalsConditionalsAndReturnedValuesAreUpcastToo()
    {
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static int Local(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<int>(r => r == sq.Size, "ok"); Shape s = sq; return s.Size; }
                public static int Either(Square sq, Shape sh, bool b)
                {
                    Spec.Requires(sq is not null && sh is not null, "both");
                    Spec.Ensures<int>(r => r == (b ? sq.Size : sh.Size), "ok");
                    Shape s = b ? sq : sh;
                    return s.Size;
                }
                public static Shape Make(int n) { Spec.Ensures<Shape>(r => r is not null && r.Size == n, "ok"); return new Square(n); }
                public static bool Pattern(Square sq) { Spec.Requires(sq is not null && sq.Size == 3, "sq"); Spec.Ensures<bool>(r => r, "ok"); Shape s = sq; return s is Shape { Size: 3 } && s is Shape(3); }
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task EqualityOnTheUpcastValueIsRefusedNotProved()
    {
        // At run time a Square never equals a plain Shape (EqualityContract differs), though the base fields agree.
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static bool Same(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<bool>(r => r, "wrong"); Shape s = sq; return s == new Shape(sq.Size); }
            }
            """);
        AssertRefused(diags, "C.Same", "not sealed");
        Assert.DoesNotContain(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task TypeTestsOnTheUpcastValueAreRefused()
    {
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static bool IsSquare(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<bool>(r => !r, "wrong"); Shape s = sq; return s is Square; }
                public static int Switch(Square sq) { Spec.Requires(sq is not null, "sq"); Spec.Ensures<int>(r => r == 0, "wrong"); Shape s = sq; return s switch { Square => 1, _ => 0 }; }
            }
            """);
        AssertRefused(diags, "C.IsSquare", "type pattern");
        AssertRefused(diags, "C.Switch", "type pattern");
    }

    [Fact]
    public async Task ACastToADerivedClassIsRefusedClearly()
    {
        // `(Square)s` throws for a plain Shape; it was a Z3 sort error before.
        var diags = await Run(Shapes + """
            [Verifiable] public static class C
            {
                public static int Down(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => true, "any"); return ((Square)s).Size; }
                public static int As(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => true, "any"); return (s as Square)?.Size ?? 0; }
            }
            """);
        AssertRefused(diags, "C.Down", "is not modelled: it depends on the runtime type");
        AssertRefused(diags, "C.As", "is not modelled: it depends on the runtime type");
    }

    [Fact]
    public async Task AHidingMemberMakesTheUpcastRefused()
    {
        // HD's own Size and HB's Size are two stores; the model keeps one field per name, so it refuses.
        var diags = await Run("""
            using Verifiable.Contracts;
            public record HB(int Size);
            public sealed record HD(int Size, int Other) : HB(Other) { public new int Size { get; init; } = Size; }
            [Verifiable] public static class C
            {
                public static int Get(HB s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == s.Size, "size"); return s.Size; }
                public static int Check(HD d) { Spec.Requires(d is not null, "d"); Spec.Ensures<int>(r => r == d.Size, "wrong"); return Get(d); }
            }
            """);
        AssertRefused(diags, "C.Check", "Using a 'HD' as its base class 'HB' is not modelled: 'HD' declares its own 'Size'");
    }

    [Fact]
    public async Task AVirtualCallThroughAnUpcastRunsTheOverrideOnTheObject()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record VBase(int X) { public virtual int Get() => X; }
            [Verifiable] public record VMid(int X) : VBase(X) { public override int Get() => X + 0; }
            [Verifiable] public sealed record VLeaf(int X, int Y) : VMid(X) { public override int Get() => Y; }
            [Verifiable] public static class C
            {
                public static int Leaf(VLeaf b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == b.Y, "ok"); return ((VBase)b).Get(); }
                public static int TwoCasts(VLeaf b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == b.Y, "ok"); return ((VBase)(VMid)b).Get(); }
                public static int Wrong(VLeaf b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == b.X, "wrong"); return ((VBase)b).Get(); }
            }
            """);
        AssertNoSortError(diags);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 1 && errors[0].Id == "VER102" && Msg(errors[0]).Contains("C.Wrong", StringComparison.Ordinal), Show(diags));
    }

    [Fact]
    public async Task AGenericBaseAndAPlainClassAreUpcastToo()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            public record Box<T>(T Value);
            public sealed record IntBox(int Value, int Extra) : Box<int>(Value);
            [Verifiable] public static class C
            {
                public static int Get(Box<int> b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == b.Value, "value"); return b.Value; }
                public static int Ok(IntBox i) { Spec.Requires(i is not null, "i"); Spec.Ensures<int>(r => r == i.Value, "ok"); return Get(i); }
                public static int Wrong(IntBox i) { Spec.Requires(i is not null, "i"); Spec.Ensures<int>(r => r == i.Extra, "wrong"); return Get(i); }
            }
            """);
        AssertNoSortError(diags);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 1 && errors[0].Id == "VER102" && Msg(errors[0]).Contains("C.Wrong", StringComparison.Ordinal), Show(diags));
    }

    // ---- Review of #247: casts down through object or an interface, and interface calls on a sealed receiver ----

    private const string Smuggle = """
        using Verifiable.Contracts;
        public interface IMark { }
        [Verifiable] public record Shape(int Size) : IMark;
        [Verifiable] public sealed record Square(int Size) : Shape(Size) { public int Seven() => 7; }
        """;

    [Theory]
    [InlineData("IsSquareNull", "bool", "r => !r", "object o = (object)s as Square; return (Shape)o is null;")]
    [InlineData("SizeVia", "int", "r => r == s.Size", "object o = (object)s as Square; return ((Shape)o).Size;")]
    [InlineData("Cast", "int", "r => r == 7", "return ((Square)(object)s).Seven();")]
    [InlineData("AsObjectAs", "int", "r => r == 7", "return (s as object as Square)!.Seven();")]
    [InlineData("ViaInterface", "int", "r => r == 7", "return ((Square)(IMark)s).Seven();")]
    [InlineData("AsInterface", "int", "r => r == 7", "return ((IMark)s as Square)!.Seven();")]
    [InlineData("PatternFromObject", "int", "r => r == 7", "object o = s; return o is Square q ? q.Seven() : 7;")]
    [InlineData("PatternFromInterface", "int", "r => r == 7", "IMark m = s; return m is Square q ? q.Seven() : 7;")]
    [InlineData("UnboxWrongType", "int", "r => r == 1", "object o = 1L; return (int)o;")]
    [InlineData("UnboxWrongTypeInline", "int", "r => r == 1", "return (int)(object)1L;")]
    public async Task ACastDownThroughObjectOrAnInterfaceIsNeverProved(string name, string type, string ensures, string body)
    {
        var diags = await Run(Smuggle + $$"""
            [Verifiable] public static class T
            {
                public static {{type}} {{name}}(Shape s)
                {
                    Spec.Requires(s is not null, "s");
                    Spec.Ensures<{{type}}>({{ensures}}, "claim");
                    {{body}}
                }
            }
            """);
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("T." + name, StringComparison.Ordinal)), Show(diags));
    }

    [Fact]
    public async Task ACastDownThroughObjectIsRefusedClearly()
    {
        var diags = await Run(Smuggle + """
            [Verifiable] public static class T
            {
                public static int Cast(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 7, "t"); return ((Square)(object)s).Seven(); }
                public static int Iface(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 7, "t"); return ((Square)(IMark)s).Seven(); }
            }
            """);
        AssertRefused(diags, "T.Cast", "is not modelled");
        AssertRefused(diags, "T.Iface", "is not modelled");
    }

    [Fact]
    public async Task ACastBackToTheKnownTypeStaysModelled()
    {
        // The value was a Square (or an int) just before it was converted up, so the cast back cannot fail.
        var diags = await Run(Smuggle + """
            [Verifiable] public static class T
            {
                public static int Back(Square q) { Spec.Requires(q is not null, "q"); Spec.Ensures<int>(r => r == 7, "t"); return ((Square)(object)q).Seven(); }
                public static int Unbox(int x) { Spec.Ensures<int>(r => r == x, "t"); return (int)(object)x; }
            }
            """);
        AssertProved(diags);
    }

    private const string Getters = """
        using Verifiable.Contracts;
        public interface IGet { [Verifiable] int Get(); }
        [Verifiable] public sealed record R(int X) : IGet { public int Get() => X; }
        [Verifiable] public record VB(int X) : IGet { public virtual int Get() => 0; }
        [Verifiable] public sealed record VL(int X, int Y) : VB(X) { public override int Get() => Y; }
        """;

    [Fact]
    public async Task AnInterfaceCallOnASealedRecordRunsItsImplementation()
    {
        var diags = await Run(Getters + """
            [Verifiable] public static class T
            {
                public static int Ok(R r) { Spec.Requires(r is not null, "r"); Spec.Ensures<int>(v => v == r.X, "ok"); return ((IGet)r).Get(); }
                public static int Wrong(R r) { Spec.Requires(r is not null, "r"); Spec.Ensures<int>(v => v != r.X, "wrong"); return ((IGet)r).Get(); }
                public static int WrongThroughBase(VL l) { Spec.Requires(l is not null, "l"); Spec.Ensures<int>(v => v == 0, "wrong: the base body"); return ((IGet)(VB)l).Get(); }
                public static int WrongOverride(VL l) { Spec.Requires(l is not null, "l"); Spec.Ensures<int>(v => v == 0, "wrong: the base body"); return ((IGet)l).Get(); }
            }
            """);
        AssertNoSortError(diags);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 3 && errors.All(e => e.Id == "VER102") &&
                    !errors.Any(e => Msg(e).Contains("T.Ok", StringComparison.Ordinal)) &&
                    errors.Any(e => Msg(e).Contains("T.WrongOverride", StringComparison.Ordinal)) &&
                    errors.Any(e => Msg(e).Contains("T.Wrong fails", StringComparison.Ordinal)) &&
                    errors.Any(e => Msg(e).Contains("T.WrongThroughBase", StringComparison.Ordinal)),
            string.Join("\n", errors.Select(e => $"{e.Id}: {Msg(e)}")));
    }
}
