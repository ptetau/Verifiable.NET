using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Lowers integer <c>/</c> and <c>%</c> with C# meaning, and emits the obligations for the ways they throw.
    /// </summary>
    /// <remarks>
    /// C# division truncates toward zero, and the remainder takes the sign of the dividend: <c>-7 / 2 == -3</c> and
    /// <c>-7 % 2 == -1</c>. SMT-LIB <c>div</c> and <c>mod</c> are Euclidean (<c>-4</c> and <c>1</c>), so on Int they are
    /// applied to the absolute values and the sign is put back. On bit-vectors, <c>bvsdiv</c> and <c>bvsrem</c>
    /// already match C#.
    /// Both throw: <c>DivideByZeroException</c> for a zero divisor, and <c>OverflowException</c> for
    /// <c>MinValue / -1</c> and <c>MinValue % -1</c>, even in unchecked code. Both are checked.
    /// </remarks>
    private SmtTypedTerm LowerIntegerDivision(
        BinaryOperatorKind kind,
        string lTerm,
        string rTerm,
        string sort,
        ITypeSymbol resultType,
        string gamma,
        Location loc,
        bool emitObligations)
    {
        var isDivide = kind == BinaryOperatorKind.Divide;
        var checkThrows = ChecksThrowingOperations(emitObligations) &&
            // In a contract, a positive literal divisor cannot throw: no obligation is worth a solver call.
            !(!emitObligations && _inQuantifierDepth == 0 && IsPositiveLiteral(rTerm));

        if (ContractExpressionTranslator.IsBitVecSort(sort))
        {
            var width = sort == "(_ BitVec 32)" ? 32 : 64;
            if (checkThrows)
            {
                var zero = $"(_ bv0 {width})";
                var minValue = width == 32 ? "(_ bv2147483648 32)" : "(_ bv9223372036854775808 64)";
                var minusOne = $"(bvneg (_ bv1 {width}))";
                EmitSafetyObligation("DivisionByZero", "Divisor must be non-zero", loc, gamma, $"(not (= {rTerm} {zero}))");
                EmitSafetyObligation("Overflow", $"MinValue {(isDivide ? "/" : "%")} -1 throws OverflowException", loc, gamma,
                    $"(not (and (= {lTerm} {minValue}) (= {rTerm} {minusOne})))");
            }

            return new SmtTypedTerm($"({(isDivide ? "bvsdiv" : "bvsrem")} {lTerm} {rTerm})", resultType);
        }

        if (checkThrows)
        {
            EmitSafetyObligation("DivisionByZero", "Divisor must be non-zero", loc, gamma, $"(not (= {rTerm} 0))");
            if ((resultType.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_IntPtr || WideIntegers.Is(resultType, out var wideSigned) && wideSigned) &&
                TryGetIntegralRange(resultType, out var range))
            {
                // MinValue / -1 and MinValue % -1 throw OverflowException even in unchecked code.
                EmitSafetyObligation("Overflow", $"MinValue {(isDivide ? "/" : "%")} -1 throws OverflowException", loc, gamma,
                    $"(not (and (= {lTerm} {range.Min}) (= {rTerm} (- 1))))");
            }
        }

        // A positive literal divisor needs no sign case on the divisor. C# truncation is then floor division of the
        // magnitude with the dividend's sign, which is the same value as the general form below but much easier for
        // Z3 (it avoids `abs` on both sides), so proofs that split numbers into fixed-width digits stay decidable.
        if (System.Numerics.BigInteger.TryParse(rTerm, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var literal) && literal > 0)
        {
            var op = isDivide ? "div" : "mod";

            // A string length is never negative, so the dividend's sign case is dead and plain floor division is exact.
            if (IsStringLengthTerm(lTerm))
            {
                return new SmtTypedTerm($"({op} {lTerm} {rTerm})", resultType);
            }

            return new SmtTypedTerm($"(ite (>= {lTerm} 0) ({op} {lTerm} {rTerm}) (- ({op} (- {lTerm}) {rTerm})))", resultType);
        }

        var magnitude = $"({(isDivide ? "div" : "mod")} (abs {lTerm}) (abs {rTerm}))";
        var negative = isDivide
            ? $"(not (= (>= {lTerm} 0) (>= {rTerm} 0)))"
            : $"(< {lTerm} 0)";
        return new SmtTypedTerm($"(ite {negative} (- {magnitude}) {magnitude})", resultType);
    }

    /// <summary>
    /// C# <c>%</c> on <c>decimal</c> (and on <c>double</c>, which the analyzer models as a real number):
    /// <c>l - r * trunc(l / r)</c>, so <c>-7m % 2m == -1m</c>. The result is exact, so no rounding is lost.
    /// SMT-LIB <c>mod</c> is only defined on Int.
    /// </summary>
    /// <summary>
    /// Whether a term is exactly the lowering of <c>string.Length</c> (zero for null, else the SMT length), which is
    /// never negative. Matched by shape so nothing else is mistaken for it.
    /// </summary>
    private static bool IsStringLengthTerm(string term) =>
        StringLengthShape.IsMatch(term);

    private static readonly System.Text.RegularExpressions.Regex StringLengthShape = new(
        @"^\(ite \(= (?<s>[^\s()]+) str-null\) 0 \(str\.len \(str-text \k<s>\)\)\)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool IsPositiveLiteral(string term)
    {
        if (System.Numerics.BigInteger.TryParse(term, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
            return value > 0;
        var match = System.Text.RegularExpressions.Regex.Match(term, @"^\(_ bv(?<v>\d+) (?<w>32|64)\)$");
        return match.Success &&
            System.Numerics.BigInteger.Parse(match.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture) is var bits &&
            bits > 0 && bits < (System.Numerics.BigInteger.One << (int.Parse(match.Groups["w"].Value, System.Globalization.CultureInfo.InvariantCulture) - 1));
    }

    private const string DecimalMaxTerm = "79228162514264337593543950335.0";
    private const string DecimalMinTerm = "(- 79228162514264337593543950335.0)";

    /// <summary>
    /// <c>enum + n</c>, <c>enum - n</c> and <c>enum - enum</c>: C# does the arithmetic in the enum's underlying type, so a
    /// <c>byte</c>-based enum wraps at 255 (or throws in a checked context) exactly like <c>byte</c> would.
    /// </summary>
    private bool TryLowerEnumArithmetic(
        BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc,
        bool emitObligations, bool checkOverflow, out SmtTypedTerm result)
    {
        result = default!;
        var enumType = left.Type.TypeKind == TypeKind.Enum ? left.Type : right.Type.TypeKind == TypeKind.Enum ? right.Type : null;
        if (enumType is not INamedTypeSymbol { EnumUnderlyingType: { } underlying } ||
            !TryGetIntegralBounds(underlying, out var min, out var max, out var bits, out _))
        {
            return false;
        }

        var op = kind == BinaryOperatorKind.Add ? "+" : "-";
        var exact = $"({op} {_translator.IntTermForIndex(left)} {_translator.IntTermForIndex(right)})";
        var minStr = CalendarArithmetic.FormatBigInt(min);
        var maxStr = CalendarArithmetic.FormatBigInt(max);
        if (checkOverflow && ChecksThrowingOperations(emitObligations))
        {
            EmitSafetyObligation("Overflow", $"Arithmetic overflow check ({kind}) on enum '{enumType.Name}' (underlying {underlying.Name})", loc, gamma,
                $"(and (<= {minStr} {exact}) (<= {exact} {maxStr}))");
        }

        var wrapped = WrapIntegerTerm(exact, min, max, bits);
        var term = _types.GetSort(resultType) switch
        {
            "(_ BitVec 32)" => ToBitVec(wrapped, 32, min, max),
            "(_ BitVec 64)" => ToBitVec(wrapped, 64, min, max),
            _ => wrapped
        };
        result = new SmtTypedTerm(term, resultType);
        return true;
    }

    /// <summary>
    /// <c>Math.DivRem(a, b)</c> (and the <c>out</c> overload): it throws exactly where <c>/</c> and <c>%</c> do, so it gets the
    /// same obligations. The tuple overload on <c>int</c>/<c>long</c> is modelled as <c>(a / b, a % b)</c>, and the <c>out</c>
    /// overload binds the <c>out</c> remainder local to <c>a % b</c> and returns <c>a / b</c>.
    /// </summary>
    private bool TryLowerDivRem(IInvocationOperation inv, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc, bool emitObligations, BlockEnv? env, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (method.Name != "DivRem" || args.Count < 2)
            return false;

        if (_nativeBits is null && IsNativeInteger(method.Parameters[0].Type))
        {
            // nint and nuint: the quotient and remainder at each width of the process, MinValue / -1 included (#194).
            return TryAtEachNativeWidth(gamma, (string g, out SmtTypedTerm r) => TryLowerDivRem(inv, args, g, loc, emitObligations, env, out r), out result);
        }

        var a = _translator.UnwrapRefinedIfApplicable(args[0]);
        var b = _translator.UnwrapRefinedIfApplicable(args[1]);
        var sort = _types.GetSort(a.Type);
        if (sort is not ("Int" or "(_ BitVec 32)" or "(_ BitVec 64)") || !SymbolEqualityComparer.Default.Equals(a.Type, b.Type))
            return false;

        var (lTerm, rTerm, _) = _translator.UnifyNumericPair(a, b);
        var q = LowerIntegerDivision(BinaryOperatorKind.Divide, lTerm, rTerm, sort, a.Type, gamma, loc, emitObligations);
        q = WrapOverflowingQuotient(q, lTerm, rTerm, sort, a.Type);
        var isWide = a.Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 || IsNativeInteger(a.Type);
        if (args.Count == 3 && isWide && method.Parameters.Length == 3 && method.Parameters[2].RefKind == RefKind.Out &&
            SymbolEqualityComparer.Default.Equals(method.ReturnType, a.Type))
        {
            var rOut = LowerIntegerDivision(BinaryOperatorKind.Remainder, lTerm, rTerm, sort, a.Type, gamma, loc, emitObligations);
            BindOutArgument(inv, 2, BindSsaValue("divrem_r", new SmtTypedTerm(rOut.Term, a.Type)), env);
            result = BindSsaValue("divrem_q", new SmtTypedTerm(q.Term, method.ReturnType));
            return true;
        }

        if (args.Count != 2 || !isWide || method.ReturnType is not INamedTypeSymbol { IsTupleType: true } tupleType ||
            !_types.TryGetComposite(tupleType, out var comp) || comp!.Fields.Count != 2)
        {
            result = SymbolEqualityComparer.Default.Equals(method.ReturnType, a.Type)
                ? BindSsaValue("divrem_q", new SmtTypedTerm(q.Term, method.ReturnType))
                : BindSsaValue("divrem", new SmtTypedTerm(_types.GetDefaultTerm(method.ReturnType), method.ReturnType), isFreshFreeSymbol: true);
            return true;
        }

        var r = LowerIntegerDivision(BinaryOperatorKind.Remainder, lTerm, rTerm, sort, a.Type, gamma, loc, emitObligations);
        result = BindSsaValue("divrem", new SmtTypedTerm($"({comp.ConstructorName} {q.Term} {r.Term})", tupleType));
        return true;
    }

    /// <summary>
    /// MinValue / -1 is one past MaxValue and throws, and the Overflow obligation refutes it. A quotient read back from the
    /// tuple is assumed to be in range, so on that path it takes the value it would wrap to, as every other integer result
    /// does; otherwise the range premise contradicts it and gives a spurious VER105 (#273).
    /// </summary>
    private SmtTypedTerm WrapOverflowingQuotient(SmtTypedTerm q, string lTerm, string rTerm, string sort, ITypeSymbol type) =>
        string.Equals(sort, "Int", System.StringComparison.Ordinal) && TryGetIntegralRange(type, out var range)
            ? new SmtTypedTerm($"(ite (and (= {lTerm} {range.Min}) (= {rTerm} (- 1))) {range.Min} {q.Term})", q.Type)
            : q;

    private static string RealRemainder(string lTerm, string rTerm)
    {
        var quotient = $"(/ {lTerm} {rTerm})";
        var truncated = $"(ite (>= {quotient} 0.0) (to_real (to_int {quotient})) (- (to_real (to_int (- {quotient})))))";
        return $"(- {lTerm} (* {rTerm} {truncated}))";
    }
}
