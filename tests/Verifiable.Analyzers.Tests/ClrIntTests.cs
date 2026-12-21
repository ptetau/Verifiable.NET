using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;
using Terms = Verifiable.Analyzers.Smt.SmtTerm.Terms;

namespace Verifiable.Analyzers.Tests;

public class ClrIntTests
{
    private static readonly SmtTerm A = Terms.Var("a", SmtSort.Int);
    private static readonly SmtTerm B = Terms.Var("b", SmtSort.Int);

    // The ranges as the lowerer writes them: CfgSsaLowerer.cs:5616-5619 for the four 32 and 64 bit kinds, and the
    // CalendarArithmetic.FormatBigInt spelling (CfgSsaLowerer.cs:5599) for the others.
    private static readonly (ClrIntKind Kind, string Min, string Max, string Modulus)[] Ranges =
    {
        (ClrIntKind.SByte, "(- 128)", "127", "256"),
        (ClrIntKind.Byte, "0", "255", "256"),
        (ClrIntKind.Int16, "(- 32768)", "32767", "65536"),
        (ClrIntKind.UInt16, "0", "65535", "65536"),
        (ClrIntKind.Int32, "(- 2147483648)", "2147483647", "4294967296"),
        (ClrIntKind.UInt32, "0", "4294967295", "4294967296"),
        (ClrIntKind.Int64, "(- 9223372036854775808)", "9223372036854775807", "18446744073709551616"),
        (ClrIntKind.UInt64, "0", "18446744073709551615", "18446744073709551616"),
    };

    public static IEnumerable<object[]> FixedKinds => Ranges.Select((r, i) => new object[] { i });

    public static IEnumerable<object[]> AllKinds => Enumerable.Range(0, Ranges.Length + 4).Select(i => new object[] { i });

    private static ClrIntKind KindAt(int index) => index < Ranges.Length
        ? Ranges[index].Kind
        : index switch
        {
            8 => ClrIntKind.Native(signed: true, bits: 32),
            9 => ClrIntKind.Native(signed: false, bits: 32),
            10 => ClrIntKind.Native(signed: true, bits: 64),
            _ => ClrIntKind.Native(signed: false, bits: 64),
        };

    [Fact]
    public void Checked_Int32_Sub_owes_the_overflow_obligation_text_of_EmitIntOverflowObligation()
    {
        // CfgSsaLowerer.Operators.cs:253-261 builds "(- a b)" and calls EmitIntOverflowObligation (CfgSsaLowerer.cs:5640-5646).
        var result = ClrIntKind.Int32.Value(A).CheckedSub(ClrIntKind.Int32.Value(B));
        var obligation = Assert.Single(result.Obligations);
        Assert.Equal("(- a b)", result.Exact.ToString());
        Assert.Equal("Overflow", obligation.Kind);
        Assert.Equal(
            "(=> (and (and (<= (- 2147483648) a) (<= a 2147483647)) (and (<= (- 2147483648) b) (<= b 2147483647))) " +
            "(and (<= (- 2147483648) (- a b)) (<= (- a b) 2147483647)))",
            obligation.Goal.ToString());
    }

    [Fact]
    public void Checked_negation_has_one_operand_and_no_inner_and()
    {
        // CfgSsaLowerer.cs:2563 passes the single operand, so the premise is the bare range test (CfgSsaLowerer.cs:5645).
        var obligation = Assert.Single(ClrIntKind.Int32.Value(A).CheckedNeg().Obligations);
        Assert.Equal("(=> (and (<= (- 2147483648) a) (<= a 2147483647)) (and (<= (- 2147483648) (- a)) (<= (- a) 2147483647)))", obligation.Goal.ToString());
    }

    [Fact]
    public void Unchecked_Int32_Sub_wraps_modulo_two_to_the_32()
    {
        // CfgSsaLowerer.Operators.cs:255 uses WrapIntoRange (CfgSsaLowerer.cs:5631-5632).
        Assert.Equal(
            "(ite (and (<= (- 2147483648) (- a b)) (<= (- a b) 2147483647)) (- a b) (+ (mod (- (- a b) (- 2147483648)) 4294967296) (- 2147483648)))",
            ClrIntKind.Int32.Value(A).UncheckedSub(ClrIntKind.Int32.Value(B)).ToString());
    }

    [Fact]
    public void Unchecked_UInt8_Add_uses_a_zero_minimum_without_a_negative_numeral()
    {
        Assert.Equal("(ite (and (<= 0 (+ a b)) (<= (+ a b) 255)) (+ a b) (+ (mod (- (+ a b) 0) 256) 0))", ClrIntKind.Byte.Value(A).UncheckedAdd(ClrIntKind.Byte.Value(B)).ToString());
    }

    [Theory]
    [MemberData(nameof(FixedKinds))]
    public void Range_wrap_and_in_range_text_equal_the_lowerers_own_helpers(int index)
    {
        // WrapIntoRange and InRange are private statics of CfgSsaLowerer; their output is the source of truth here.
        var (kind, min, max, modulus) = Ranges[index];
        var range = new CfgSsaLowerer.IntegralRange(min, max, modulus);
        var lowerer = typeof(CfgSsaLowerer);
        var wrapInto = lowerer.GetMethod("WrapIntoRange", BindingFlags.NonPublic | BindingFlags.Static)!;
        var inRange = lowerer.GetMethod("InRange", BindingFlags.NonPublic | BindingFlags.Static, new[] { typeof(string), typeof(CfgSsaLowerer.IntegralRange) })!;

        var typed = kind.Value(A);
        var ours = kind.Value(A).UncheckedAdd(kind.Value(B)).ToString();
        Assert.Equal((string)wrapInto.Invoke(null, new object[] { "(+ a b)", range })!, ours);
        Assert.Equal((string)inRange.Invoke(null, new object[] { "a", range })!, typed.InRange().ToString());
    }

    [Fact]
    public void Native_kinds_have_the_range_of_the_pinned_width()
    {
        // CfgSsaLowerer.NativeIntegers.cs:165-176 (TryGetNativeBounds).
        Assert.Equal("(and (<= (- 2147483648) a) (<= a 2147483647))", ClrIntKind.Native(signed: true, bits: 32).Value(A).InRange().ToString());
        Assert.Equal("(and (<= 0 a) (<= a 4294967295))", ClrIntKind.Native(signed: false, bits: 32).Value(A).InRange().ToString());
        Assert.Equal("(and (<= (- 9223372036854775808) a) (<= a 9223372036854775807))", ClrIntKind.Native(signed: true, bits: 64).Value(A).InRange().ToString());
        Assert.Equal("(and (<= 0 a) (<= a 18446744073709551615))", ClrIntKind.Native(signed: false, bits: 64).Value(A).InRange().ToString());
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Native(signed: true, bits: 16));
    }

    [Fact]
    public void Int32_division_owes_a_non_zero_divisor_and_the_MinValue_by_minus_one_edge()
    {
        // CfgSsaLowerer.Division.cs:41-58, the Int-sort form (lines 49-58).
        var obligations = ClrIntKind.Int32.Value(A).DivisionObligations(ClrIntKind.Int32.Value(B));
        Assert.Equal(2, obligations.Count);
        Assert.Equal("DivisionByZero", obligations[0].Kind);
        Assert.Equal("Overflow", obligations[1].Kind);
        Assert.Equal("(not (= b 0))", obligations[0].Goal.ToString());
        Assert.Equal("(not (and (= a (- 2147483648)) (= b (- 1))))", obligations[1].Goal.ToString());
    }

    [Fact]
    public void Narrow_and_unsigned_division_owes_no_overflow_goal()
    {
        foreach (var kind in new[] { ClrIntKind.SByte, ClrIntKind.Int16, ClrIntKind.Byte, ClrIntKind.UInt32, ClrIntKind.UInt64 })
        {
            Assert.Equal("DivisionByZero", Assert.Single(kind.Value(A).DivisionObligations(kind.Value(B))).Kind);
        }
    }

    [Fact]
    public void Checked_conversion_is_spelled_with_greater_or_equal_as_the_cast_code_does()
    {
        // CfgSsaLowerer.cs:4713-4716 (rangeGoal).
        var result = ClrIntKind.Int64.Value(A).ConvertChecked(ClrIntKind.Int32);
        Assert.Equal("a", result.Exact.ToString());
        Assert.Equal("(and (>= a (- 2147483648)) (<= a 2147483647))", Assert.Single(result.Obligations).Goal.ToString());
    }

    [Fact]
    public void Unchecked_conversion_to_a_wider_kind_keeps_the_term_and_to_a_narrower_wraps()
    {
        Assert.Equal("a", ClrIntKind.Int32.Value(A).ConvertUnchecked(ClrIntKind.Int64).ToString());
        Assert.Equal("a", ClrIntKind.Byte.Value(A).ConvertUnchecked(ClrIntKind.Int32).ToString());
        Assert.StartsWith("(ite (and (<= 0 a) (<= a 255)) a ", ClrIntKind.Int32.Value(A).ConvertUnchecked(ClrIntKind.Byte).ToString(), StringComparison.Ordinal);
        Assert.StartsWith("(ite (and (<= (- 128) a)", ClrIntKind.Byte.Value(A).ConvertUnchecked(ClrIntKind.SByte).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_operand_of_the_wrong_sort_or_the_wrong_CLR_type_throws()
    {
        var real = Terms.Var("r", SmtSort.Real);
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(real));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(Terms.Var("x", SmtSort.BitVec(32))));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(null!));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(A).CheckedAdd(ClrIntKind.Int64.Value(B)));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(A).UncheckedSub(ClrIntKind.UInt32.Value(B)));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(A).DivisionObligations(ClrIntKind.Byte.Value(B)));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Value(A).CheckedMul(null!));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.Int32.Literal(new BigInteger(int.MaxValue) + 1));
        Assert.Throws<ContractLoweringException>(() => ClrIntKind.UInt32.Literal(-1));
    }

    [Fact]
    public void A_ClrInt_cannot_be_built_from_a_null_kind_or_a_term_that_is_not_an_Int()
    {
        Assert.Throws<ContractLoweringException>(() => new ClrInt(ClrIntKind.Int32, Terms.Bool(true)));
        Assert.Throws<ContractLoweringException>(() => new ClrInt(null!, A));
        Assert.Throws<ContractLoweringException>(() => new ClrInt(ClrIntKind.Int32, null!));
    }

    [Fact]
    public void Mixing_native_widths_names_the_width_in_the_message()
    {
        var ex = Assert.Throws<ContractLoweringException>(() => ClrIntKind.Native(signed: true, bits: 32).Value(A).CheckedAdd(ClrIntKind.Native(signed: true, bits: 64).Value(B)));
        Assert.Contains("IntPtr (32 bit)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("IntPtr (64 bit)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_weakened_operand_premise_is_seen_by_Z3()
    {
        // With a and b out of range the exact sum can overflow; the obligation must still hold there (premise false), and with in-range operands it must fail at the edge.
        var goal = ClrIntKind.Int32.Value(A).CheckedAdd(ClrIntKind.Int32.Value(B)).Obligations[0].Goal;
        var outOfRange = Z3SolverRunner.Execute($"(declare-const a Int)(declare-const b Int)(assert (> a 2147483647))(assert (not {goal}))");
        Assert.Equal(SmtStatus.Unsat, outOfRange.Status);
        var edge = Z3SolverRunner.Execute($"(declare-const a Int)(declare-const b Int)(assert (= a 2147483647))(assert (= b 1))(assert {goal})");
        Assert.Equal(SmtStatus.Unsat, edge.Status);
    }

    [Fact]
    public void Literals_at_the_edges_print_as_the_lowerer_prints_them()
    {
        Assert.Equal("(- 2147483648)", ClrIntKind.Int32.Literal(int.MinValue).ToString());
        Assert.Equal("2147483647", ClrIntKind.Int32.Literal(int.MaxValue).ToString());
        Assert.Equal("(- 1)", ClrIntKind.Int32.Literal(-1).ToString());
    }

    // ---- semantics: Z3 against the C# result, computed here with checked and unchecked arithmetic ----------------------

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void Terms_agree_in_Z3_with_C_sharp_checked_and_unchecked_arithmetic(int index)
    {
        var kind = KindAt(index);
        var violation = (kind.Signed, kind.Bits) switch
        {
            (true, 8) => FirstViolation<sbyte>(kind),
            (false, 8) => FirstViolation<byte>(kind),
            (true, 16) => FirstViolation<short>(kind),
            (false, 16) => FirstViolation<ushort>(kind),
            (true, 32) => FirstViolation<int>(kind),
            (false, 32) => FirstViolation<uint>(kind),
            (true, _) => FirstViolation<long>(kind),
            _ => FirstViolation<ulong>(kind),
        };
        Assert.True(violation is null, $"{kind}: {violation}");
    }

    private static string? FirstViolation<T>(ClrIntKind kind)
        where T : IBinaryInteger<T>, IMinMaxValue<T>
    {
        var values = new[] { T.MinValue, T.MinValue + T.One, T.Zero, T.One, T.MaxValue - T.One, T.MaxValue, T.MaxValue / (T.One + T.One) }
            .Concat(kind.Signed ? new[] { T.CreateTruncating(-1), T.CreateTruncating(-2) } : Array.Empty<T>())
            .Distinct()
            .ToArray();
        var facts = new List<(string Where, SmtTerm Fact)>();
        foreach (var a in values)
        {
            AddUnary(facts, kind, a);
            foreach (var b in values)
            {
                AddBinary(facts, kind, a, b);
            }
        }

        // One script: some fact is false. All terms are ground, so Z3 only evaluates them.
        var script = "(assert (or " + string.Join(' ', facts.Select(f => $"(not {f.Fact})")) + "))";
        var answer = Z3SolverRunner.Execute(script);
        Assert.True(answer.Status is SmtStatus.Sat or SmtStatus.Unsat, $"Z3 gave {answer.Status}: {answer.ErrorMessage}");
        if (answer.Status == SmtStatus.Unsat)
        {
            return null;
        }

        var bad = facts.First(f => Z3SolverRunner.Execute($"(assert (not {f.Fact}))").Status == SmtStatus.Sat);
        return bad.Where + " :: " + bad.Fact;
    }

    private static SmtTerm Lit<T>(ClrIntKind kind, T value)
        where T : IBinaryInteger<T> =>
        kind.Literal(BigInteger.CreateChecked(value)).Term;

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static bool Throws(Func<object?> operation)
    {
        try
        {
            operation();
            return false;
        }
        catch (ArithmeticException)
        {
            return true;
        }
    }

    private static void AddUnary<T>(List<(string, SmtTerm)> facts, ClrIntKind kind, T a)
        where T : IBinaryInteger<T>, IMinMaxValue<T>
    {
        var x = kind.Literal(BigInteger.CreateChecked(a));
        var negated = unchecked(T.Zero - a);
        var overflows = Throws(() => checked(T.Zero - a));
        facts.Add((F($"unchecked -({a}) as {kind}"), Terms.Eq(x.UncheckedNeg().Term, Lit(kind, negated))));
        facts.Add((F($"checked -({a}) as {kind} throws={overflows}"), Terms.Eq(x.CheckedNeg().Obligations[0].Goal, Terms.Bool(!overflows))));
    }

    private static void AddBinary<T>(List<(string, SmtTerm)> facts, ClrIntKind kind, T a, T b)
        where T : IBinaryInteger<T>, IMinMaxValue<T>
    {
        var x = kind.Literal(BigInteger.CreateChecked(a));
        var y = kind.Literal(BigInteger.CreateChecked(b));
        var cases = new (string Op, ClrInt Wrapped, ClrChecked Checked, T Expected, bool Throws)[]
        {
            ("+", x.UncheckedAdd(y), x.CheckedAdd(y), unchecked(a + b), Throws(() => checked(a + b))),
            ("-", x.UncheckedSub(y), x.CheckedSub(y), unchecked(a - b), Throws(() => checked(a - b))),
            ("*", x.UncheckedMul(y), x.CheckedMul(y), unchecked(a * b), Throws(() => checked(a * b))),
        };
        foreach (var c in cases)
        {
            facts.Add((F($"unchecked {a} {c.Op} {b} as {kind}"), Terms.Eq(c.Wrapped.Term, Lit(kind, c.Expected))));
            facts.Add((F($"checked {a} {c.Op} {b} as {kind} throws={c.Throws}"), Terms.Eq(c.Checked.Obligations[0].Goal, Terms.Bool(!c.Throws))));
        }

        // Division: the obligations are exactly the cases where C# throws (a zero divisor, or MinValue / -1 for int and long).
        var divThrows = Throws(() => a / b);
        var goals = x.DivisionObligations(y).Select(o => o.Goal).ToArray();
        facts.Add((F($"{a} / {b} as {kind} throws={divThrows}"), Terms.Eq(Terms.And(goals), Terms.Bool(!divThrows))));

        // Conversions to every other width: checked throws exactly when the value does not fit; unchecked truncates.
        foreach (var target in ClrIntKind.Fixed)
        {
            AddConversion(facts, kind, x, a, target);
        }
    }

    private static void AddConversion<T>(List<(string, SmtTerm)> facts, ClrIntKind kind, ClrInt x, T a, ClrIntKind target)
        where T : IBinaryInteger<T>
    {
        var (fits, truncated) = (target.Signed, target.Bits) switch
        {
            (true, 8) => Convert<T, sbyte>(a),
            (false, 8) => Convert<T, byte>(a),
            (true, 16) => Convert<T, short>(a),
            (false, 16) => Convert<T, ushort>(a),
            (true, 32) => Convert<T, int>(a),
            (false, 32) => Convert<T, uint>(a),
            (true, _) => Convert<T, long>(a),
            _ => Convert<T, ulong>(a),
        };
        facts.Add((F($"checked ({target}){a} from {kind} fits={fits}"), Terms.Eq(x.ConvertChecked(target).Obligations[0].Goal, Terms.Bool(fits))));
        facts.Add((F($"unchecked ({target}){a} from {kind}"), Terms.Eq(x.ConvertUnchecked(target).Term, Terms.IntLit(truncated))));
    }

    private static (bool Fits, BigInteger Truncated) Convert<TFrom, TTo>(TFrom value)
        where TFrom : IBinaryInteger<TFrom>
        where TTo : IBinaryInteger<TTo>
    {
        var fits = !Throws(() => TTo.CreateChecked(value));
        return (fits, BigInteger.CreateChecked(TTo.CreateTruncating(value)));
    }
}
