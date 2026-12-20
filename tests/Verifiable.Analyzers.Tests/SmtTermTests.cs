using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Verifiable.Analyzers.Smt;
using Xunit;
using Terms = Verifiable.Analyzers.Smt.SmtTerm.Terms;

namespace Verifiable.Analyzers.Tests;

public class SmtTermTests
{
    private static readonly SmtSort Bv32 = SmtSort.BitVec(32);
    private static readonly SmtSort Bv64 = SmtSort.BitVec(64);
    private static readonly SmtSort F64 = SmtSort.Float(11, 53);
    private static readonly SmtSort F32 = SmtSort.Float(8, 24);

    private static readonly SmtTerm B = Terms.Var("b", SmtSort.Bool);
    private static readonly SmtTerm I = Terms.Var("i", SmtSort.Int);
    private static readonly SmtTerm J = Terms.Var("j", SmtSort.Int);
    private static readonly SmtTerm R = Terms.Var("r", SmtSort.Real);
    private static readonly SmtTerm X = Terms.Var("x", Bv32);
    private static readonly SmtTerm Y = Terms.Var("y", Bv32);
    private static readonly SmtTerm Z = Terms.Var("z", Bv64);
    private static readonly SmtTerm D = Terms.Var("d", F64);
    private static readonly SmtTerm E = Terms.Var("e", F64);
    private static readonly SmtTerm S = Terms.Var("s", SmtSort.String);

    private static readonly (string Name, Func<object> Build)[] MismatchCases =
    {
        ("Eq", () => Terms.Eq(I, R)),
        ("Distinct", () => Terms.Distinct(I, B)),
        ("Distinct one operand", () => Terms.Distinct(I)),
        ("And", () => Terms.And(B, I)),
        ("Or", () => Terms.Or(I, B)),
        ("Not", () => Terms.Not(I)),
        ("Implies", () => Terms.Implies(B, I)),
        ("Ite condition", () => Terms.Ite(I, I, J)),
        ("Ite branches", () => Terms.Ite(B, I, R)),
        ("Add", () => Terms.Add(I, R)),
        ("Add on bool", () => Terms.Add(B, B)),
        ("Sub", () => Terms.Sub(R, I)),
        ("Mul", () => Terms.Mul(I, X)),
        ("Neg", () => Terms.Neg(X)),
        ("Div", () => Terms.Div(I, R)),
        ("Mod", () => Terms.Mod(R, R)),
        ("Lt", () => Terms.Lt(I, X)),
        ("Le", () => Terms.Le(I, R)),
        ("Gt", () => Terms.Gt(B, B)),
        ("Ge", () => Terms.Ge(R, I)),
        ("BvAdd width", () => Terms.BvAdd(X, Z)),
        ("BvSub", () => Terms.BvSub(I, J)),
        ("BvMul", () => Terms.BvMul(X, I)),
        ("BvAnd", () => Terms.BvAnd(X, Z)),
        ("BvOr", () => Terms.BvOr(X, Z)),
        ("BvXor", () => Terms.BvXor(X, Z)),
        ("BvShl", () => Terms.BvShl(X, Z)),
        ("BvLshr", () => Terms.BvLshr(X, Z)),
        ("BvAshr", () => Terms.BvAshr(X, Z)),
        ("BvNeg", () => Terms.BvNeg(I)),
        ("BvNot", () => Terms.BvNot(I)),
        ("BvUlt", () => Terms.BvUlt(X, Z)),
        ("BvUle", () => Terms.BvUle(X, Z)),
        ("BvSlt", () => Terms.BvSlt(X, Z)),
        ("BvSle", () => Terms.BvSle(I, J)),
        ("IntToReal", () => Terms.IntToReal(R)),
        ("IntToBitVec", () => Terms.IntToBitVec(X, 32)),
        ("BitVecToInt", () => Terms.BitVecToInt(I)),
        ("Widen same width", () => Terms.Widen(X, 32, signed: true)),
        ("Widen of Int", () => Terms.Widen(I, 64, signed: false)),
        ("Narrow wider", () => Terms.Narrow(X, 64)),
        ("Narrow of Int", () => Terms.Narrow(I, 8)),
        ("ToFloat from Int", () => Terms.ToFloat(I, F64)),
        ("ToFloat to Int", () => Terms.ToFloat(X, SmtSort.Int)),
        ("FloatToReal", () => Terms.FloatToReal(R)),
        ("FpAdd", () => Terms.FpAdd(D, Terms.Var("f", F32))),
        ("FpSub", () => Terms.FpSub(R, R)),
        ("FpMul", () => Terms.FpMul(D, R)),
        ("FpDiv", () => Terms.FpDiv(I, I)),
        ("FpNeg", () => Terms.FpNeg(R)),
        ("FpAbs", () => Terms.FpAbs(X)),
        ("FpEq", () => Terms.FpEq(D, X)),
        ("FpLt", () => Terms.FpLt(D, R)),
        ("FpLeq", () => Terms.FpLeq(R, R)),
        ("FpGt", () => Terms.FpGt(D, Terms.Var("f", F32))),
        ("FpIsNaN", () => Terms.FpIsNaN(R)),
        ("FpIsInfinite", () => Terms.FpIsInfinite(X)),
        ("FpIsZero", () => Terms.FpIsZero(I)),
        ("FloatLit on Int", () => Terms.FloatLit(1.0, SmtSort.Int)),
        ("StrLen", () => Terms.StrLen(I)),
        ("StrConcat", () => Terms.StrConcat(S, I)),
        ("Sort width", () => SmtSort.BitVec(0)),
        ("Datatype name", () => SmtSort.Datatype(string.Empty)),
    };

    private static readonly (SmtTerm Term, string Text)[] PrintedCases =
    {
        (Terms.Bool(value: true), "true"),
        (Terms.Bool(value: false), "false"),
        (Terms.IntLit(0), "0"),
        (Terms.IntLit(42), "42"),
        (Terms.IntLit(-5), "(- 5)"),
        (Terms.IntLit(long.MinValue), "(- 9223372036854775808)"),
        (Terms.IntLit(BigInteger.Pow(10, 30)), "1000000000000000000000000000000"),
        (Terms.RealLit(new BigInteger(3)), "3.0"),
        (Terms.RealLit(new BigInteger(-3)), "(- 3.0)"),
        (Terms.RealLit(0m), "0.0"),
        (Terms.RealLit(1.25m), "(/ 125 100)"),
        (Terms.RealLit(-1.25m), "(- (/ 125 100))"),
        (Terms.RealLit(7m), "7.0"),
        (Terms.RealLit(2.0m), "(/ 20 10)"),
        (Terms.BitVecLit(5, 32), "(_ bv5 32)"),
        (Terms.BitVecLit(-1, 32), "(_ bv4294967295 32)"),
        (Terms.BitVecLit(int.MinValue, 32), "(_ bv2147483648 32)"),
        (Terms.BitVecLit(-1, 64), "(_ bv18446744073709551615 64)"),
        (Terms.BitVecLit(256, 8), "(_ bv0 8)"),
        (Terms.FloatLit(1.0, F64), "(fp #b0 #b01111111111 #b" + new string('0', 52) + ")"),
        (Terms.FloatLit(-2.0, F64), "(fp #b1 #b10000000000 #b" + new string('0', 52) + ")"),
        (Terms.FloatLit(1.0, F32), "(fp #b0 #b01111111 #b" + new string('0', 23) + ")"),
        (Terms.FloatLit(double.NaN, F64), "(_ NaN 11 53)"),
        (Terms.FloatLit(double.NaN, F32), "(_ NaN 8 24)"),
        (Terms.StringLit("abc"), "\"abc\""),
        (Terms.StringLit("a\"b"), "\"a\"\"b\""),
        (Terms.StringLit("a\\b"), "\"a\\u{5c}b\""),
        (Terms.StringLit("\u00e9\n"), "\"\\u{e9}\\u{a}\""),
        (Terms.StringLit(string.Empty), "\"\""),
        (Terms.Eq(I, J), "(= i j)"),
        (Terms.Distinct(I, J, Terms.IntLit(1)), "(distinct i j 1)"),
        (Terms.And(), "true"),
        (Terms.Or(), "false"),
        (Terms.And(B), "b"),
        (Terms.Or(B), "b"),
        (Terms.And(B, Terms.Not(B)), "(and b (not b))"),
        (Terms.Or(B, B, B), "(or b b b)"),
        (Terms.And(new[] { B, B }.AsEnumerable()), "(and b b)"),
        (Terms.Implies(B, Terms.Eq(I, J)), "(=> b (= i j))"),
        (Terms.Ite(B, I, J), "(ite b i j)"),
        (Terms.Add(I, J), "(+ i j)"),
        (Terms.Sub(I, Terms.IntLit(-1)), "(- i (- 1))"),
        (Terms.Mul(R, R), "(* r r)"),
        (Terms.Neg(I), "(- i)"),
        (Terms.Div(I, J), "(div i j)"),
        (Terms.Div(R, R), "(/ r r)"),
        (Terms.Mod(I, Terms.IntLit(2)), "(mod i 2)"),
        (Terms.Lt(I, J), "(< i j)"),
        (Terms.Le(I, J), "(<= i j)"),
        (Terms.Gt(R, R), "(> r r)"),
        (Terms.Ge(I, J), "(>= i j)"),
        (Terms.BvAdd(X, Y), "(bvadd x y)"),
        (Terms.BvSub(X, Y), "(bvsub x y)"),
        (Terms.BvMul(X, Y), "(bvmul x y)"),
        (Terms.BvAnd(X, Y), "(bvand x y)"),
        (Terms.BvOr(X, Y), "(bvor x y)"),
        (Terms.BvXor(X, Y), "(bvxor x y)"),
        (Terms.BvShl(X, Y), "(bvshl x y)"),
        (Terms.BvLshr(X, Y), "(bvlshr x y)"),
        (Terms.BvAshr(X, Y), "(bvashr x y)"),
        (Terms.BvNeg(X), "(bvneg x)"),
        (Terms.BvNot(X), "(bvnot x)"),
        (Terms.BvUlt(X, Y), "(bvult x y)"),
        (Terms.BvUle(X, Y), "(bvule x y)"),
        (Terms.BvSlt(X, Y), "(bvslt x y)"),
        (Terms.BvSle(X, Y), "(bvsle x y)"),
        (Terms.IntToReal(I), "(to_real i)"),
        (Terms.IntToBitVec(I, 32), "((_ int2bv 32) i)"),
        (Terms.BitVecToInt(X), "(bv2int x)"),
        (Terms.Widen(X, 64, signed: false), "((_ zero_extend 32) x)"),
        (Terms.Widen(X, 64, signed: true), "((_ sign_extend 32) x)"),
        (Terms.Narrow(Z, 32), "((_ extract 31 0) z)"),
        (Terms.ToFloat(Z, F64), "((_ to_fp 11 53) RNE z)"),
        (Terms.ToFloat(D, F32), "((_ to_fp 8 24) RNE d)"),
        (Terms.FloatToReal(D), "(fp.to_real d)"),
        (Terms.FpAdd(D, E), "(fp.add RNE d e)"),
        (Terms.FpSub(D, E), "(fp.sub RNE d e)"),
        (Terms.FpMul(D, E), "(fp.mul RNE d e)"),
        (Terms.FpDiv(D, E), "(fp.div RNE d e)"),
        (Terms.FpNeg(D), "(fp.neg d)"),
        (Terms.FpAbs(D), "(fp.abs d)"),
        (Terms.FpEq(D, E), "(fp.eq d e)"),
        (Terms.FpLt(D, E), "(fp.lt d e)"),
        (Terms.FpLeq(D, E), "(fp.leq d e)"),
        (Terms.FpGt(D, E), "(fp.gt d e)"),
        (Terms.FpIsNaN(D), "(fp.isNaN d)"),
        (Terms.FpIsInfinite(D), "(fp.isInfinite d)"),
        (Terms.FpIsZero(D), "(fp.isZero d)"),
        (Terms.StrLen(S), "(str.len s)"),
        (Terms.StrConcat(S, S), "(str.++ s s)"),
        (Terms.Not(Terms.Lt(I, Terms.Add(J, Terms.IntLit(1)))), "(not (< i (+ j 1)))"),
    };

    public static IEnumerable<object[]> Mismatches() =>
        MismatchCases.Select((m, index) => new object[] { index, m.Name });

    public static IEnumerable<object[]> Printed() =>
        PrintedCases.Select((m, index) => new object[] { index, m.Text });

    [Theory]
    [MemberData(nameof(Mismatches))]
    public void A_factory_given_mismatched_sorts_throws_ContractLoweringException(int index, string name)
    {
        Assert.NotNull(name);
        Assert.Throws<ContractLoweringException>(MismatchCases[index].Build);
    }

    [Theory]
    [MemberData(nameof(Printed))]
    public void The_printer_writes_the_text_the_string_built_code_writes(int index, string expected) =>
        Assert.Equal(expected, SmtPrinter.Print(PrintedCases[index].Term));

    [Fact]
    public void Sorts_print_as_the_sort_names_the_type_system_uses()
    {
        Assert.Equal("Bool", SmtSort.Bool.ToString());
        Assert.Equal("Int", SmtSort.Int.ToString());
        Assert.Equal("Real", SmtSort.Real.ToString());
        Assert.Equal("String", SmtSort.String.ToString());
        Assert.Equal("(_ BitVec 32)", Bv32.ToString());
        Assert.Equal("Float64", F64.ToString());
        Assert.Equal("Float32", F32.ToString());
        Assert.Equal("Float16", SmtSort.Float(5, 11).ToString());
        Assert.Equal("(_ FloatingPoint 15 113)", SmtSort.Float(15, 113).ToString());
        Assert.Equal("(Array Int Bool)", SmtSort.Array(SmtSort.Int, SmtSort.Bool).ToString());
        Assert.Equal("(Seq Int)", SmtSort.Seq(SmtSort.Int).ToString());
        Assert.Equal("Opt", SmtSort.Datatype("Opt").ToString());
    }

    [Fact]
    public void Terms_carry_the_sort_the_operator_gives_them()
    {
        Assert.Equal(SmtSort.Bool, Terms.Lt(I, J).Sort);
        Assert.Equal(SmtSort.Int, Terms.Add(I, J).Sort);
        Assert.Equal(SmtSort.Real, Terms.IntToReal(I).Sort);
        Assert.Equal(Bv64, Terms.Widen(X, 64, signed: true).Sort);
        Assert.Equal(Bv32, Terms.Narrow(Z, 32).Sort);
        Assert.Equal(F32, Terms.ToFloat(D, F32).Sort);
        Assert.Equal(SmtSort.Int, Terms.StrLen(S).Sort);
        Assert.Equal(SmtSort.Real, Terms.Ite(B, R, R).Sort);
    }

    [Fact]
    public void Raw_round_trips_its_text_and_carries_its_sort()
    {
        var raw = SmtTerm.Raw("(opt-val o)", SmtSort.Datatype("Opt"));
        Assert.Equal("(opt-val o)", raw.ToString());
        Assert.Equal("(opt-val o)", SmtPrinter.Print(raw));
        Assert.Equal(SmtSort.Datatype("Opt"), raw.Sort);
        Assert.Equal("(= (opt-val o) (opt-val o))", Terms.Eq(raw, raw).ToString());
        Assert.Throws<ContractLoweringException>(() => Terms.Add(raw, raw));
    }

    [Fact]
    public void A_typed_term_in_an_interpolated_string_prints_as_the_printer_does()
    {
        var sum = Terms.Add(I, Terms.IntLit(-1));
        Assert.Equal("(= (+ i (- 1)) j)", $"(= {sum} {J})");
        Assert.Equal(SmtPrinter.Print(sum), $"{sum}");
    }

    [Fact]
    public void Terms_are_equal_by_sort_and_text_and_do_not_change()
    {
        var first = Terms.Add(I, J);
        var second = Terms.Add(I, J);
        Assert.NotSame(first, second);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(Terms.Add(I, J), Terms.Add(J, I));
        Assert.NotEqual(Terms.Var("v", SmtSort.Int), Terms.Var("v", SmtSort.Real));
        Assert.Equal(SmtTerm.Raw("(+ i j)", SmtSort.Int), Terms.Add(I, J));
        Assert.Equal(SmtSort.BitVec(32), Bv32);
        Assert.NotEqual(SmtSort.BitVec(32), Bv64);

        var operands = new[] { B, B };
        var conjunction = Terms.And(operands);
        operands[0] = Terms.Not(B);
        Assert.Equal("(and b b)", conjunction.ToString());
    }

    [Fact]
    public void The_getters_of_a_term_give_no_way_to_change_it()
    {
        var sum = Terms.Add(I, I);
        Assert.Null(sum.Args as SmtTerm[]);
        Assert.Throws<NotSupportedException>(() => ((IList<SmtTerm>)sum.Args)[1] = B);
        Assert.Equal("(+ i i)", sum.ToString());
        Assert.Equal(SmtSort.Int, sum.Sort);

        var narrow = Terms.Narrow(Z, 8);
        Assert.Null(narrow.Indices as int[]);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)narrow.Indices)[0] = 99);
        Assert.Equal("((_ extract 7 0) z)", narrow.ToString());
    }

    [Fact]
    public void A_term_can_only_be_made_by_the_factories_and_Raw()
    {
        var open = typeof(SmtTerm).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(c => !c.IsPrivate)
            .ToArray();
        Assert.Empty(open);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("__ver_x")]
    [InlineData("ver-char-upper")]
    [InlineData("v_value")]
    [InlineData("a.b")]
    [InlineData("x!1")]
    [InlineData("$00e9")]
    [InlineData("Seq_12")]
    [InlineData("|a b|")]
    public void Names_that_are_SMT_LIB_symbols_are_accepted(string name)
    {
        Assert.Equal(name, Terms.Var(name, SmtSort.Int).ToString());
        Assert.Equal(name, SmtSort.Datatype(name).ToString());
    }

    [Theory]
    [InlineData("(assert false)")]
    [InlineData("a b)")]
    [InlineData("")]
    [InlineData("1x")]
    [InlineData("a;b")]
    [InlineData("a\"b")]
    [InlineData("|a|b|")]
    [InlineData("|a\\b|")]
    [InlineData("|unterminated")]
    [InlineData("a\nb")]
    public void Names_that_are_not_SMT_LIB_symbols_are_refused(string name)
    {
        Assert.Throws<ContractLoweringException>(() => Terms.Var(name, SmtSort.Bool));
        Assert.Throws<ContractLoweringException>(() => SmtSort.Datatype(name));
    }

    public static IEnumerable<object[]> NullCases() =>
        NullCaseList.Select((c, index) => new object[] { index, c.Name });

    private static readonly (string Name, Func<object> Build)[] NullCaseList =
    {
        ("Raw sort", () => SmtTerm.Raw("x", null!)),
        ("Raw text", () => SmtTerm.Raw(null!, SmtSort.Int)),
        ("Var name", () => Terms.Var(null!, SmtSort.Int)),
        ("Var sort", () => Terms.Var("v", null!)),
        ("Seq", () => SmtSort.Seq(null!)),
        ("Array key", () => SmtSort.Array(null!, SmtSort.Int)),
        ("Array value", () => SmtSort.Array(SmtSort.Int, null!)),
        ("Datatype", () => SmtSort.Datatype(null!)),
        ("StringLit", () => Terms.StringLit(null!)),
        ("And element", () => Terms.And(B, null!)),
        ("And array", () => Terms.And((SmtTerm[])null!)),
        ("And sequence", () => Terms.Or((IEnumerable<SmtTerm>)null!)),
        ("Eq", () => Terms.Eq(I, null!)),
        ("Eq first", () => Terms.Eq(null!, I)),
        ("Ite", () => Terms.Ite(B, I, null!)),
        ("Add", () => Terms.Add(null!, I)),
        ("Neg", () => Terms.Neg(null!)),
        ("BvAdd", () => Terms.BvAdd(X, null!)),
        ("Widen", () => Terms.Widen(null!, 64, signed: true)),
        ("ToFloat term", () => Terms.ToFloat(null!, F64)),
        ("ToFloat sort", () => Terms.ToFloat(X, null!)),
        ("FloatLit sort", () => Terms.FloatLit(1.0, null!)),
        ("FpAdd", () => Terms.FpAdd(D, null!)),
        ("StrLen", () => Terms.StrLen(null!)),
    };

    [Theory]
    [MemberData(nameof(NullCases))]
    public void A_null_argument_throws_ContractLoweringException(int index, string name)
    {
        Assert.NotNull(name);
        Assert.Throws<ContractLoweringException>(NullCaseList[index].Build);
    }
}
