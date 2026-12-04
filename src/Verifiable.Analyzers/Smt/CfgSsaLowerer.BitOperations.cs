using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The integer bit utilities (#199, part A): System.Numerics.BitOperations, Math.BigMul, and the static helpers of int, uint, long,
// ulong, nint and nuint that .NET's generic math adds (IsPow2, IsEvenInteger, IsOddInteger, CopySign, RotateLeft, RotateRight,
// LeadingZeroCount, TrailingZeroCount, PopCount, Log2).
//
// Every one is exact. The operand is taken as a bit-vector of its width (the term itself where int or long is a bit-vector under
// [CheckedArithmetic], else the Int tied to a bit-vector by ToBitVec, as & | ^ << >> do), the answer is computed on the bits, and
// it is read back as the result type. What the runtimes do was checked on .NET 8, 9, 10 and 11, and they agree:
// - PopCount, LeadingZeroCount, TrailingZeroCount, Log2 of the unsigned types and of BitOperations take the bit pattern, so a
//   negative int counts its two's-complement bits; LeadingZeroCount(0) and TrailingZeroCount(0) are the width (32 or 64);
//   BitOperations.Log2(0) and uint.Log2(0) are 0; int.Log2 and long.Log2 (and nint.Log2) throw ArgumentOutOfRangeException for a
//   negative value and give 0 for 0;
// - RotateLeft and RotateRight reduce the offset modulo the width, a negative offset included;
// - IsPow2 is true for a positive power of two only (int.MinValue is not one); IsEvenInteger and IsOddInteger read bit 0;
// - CopySign(value, sign) is abs(value) for a sign that is zero or positive and -abs(value) for a negative one, and throws
//   OverflowException for CopySign(MinValue, non-negative) (a negative sign keeps MinValue);
// - BitOperations.RoundUpToPowerOf2(x) is the least power of two at or above x, with 0 for 0 and 0 (wrapped) for x above the
//   largest power of two of the width (2^31 for uint, 2^63 for ulong);
// - Math.BigMul is the exact product: the high and the low half for the out forms (the high half is signed for long), the whole
//   product for the forms that return a wider type (long, ulong, Int128, UInt128).
// BitOperations.Crc32C is a table-driven CRC and is not modelled.
internal sealed partial class CfgSsaLowerer
{
    internal bool LowerIntegerBitOperation(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.IntegerBitOperation);
        var method = site.Invocation!.TargetMethod;
        if (_nativeBits is null && method.Parameters.Length > 0 && IsNativeInteger(method.Parameters[0].Type))
        {
            // nint and nuint: the answer at each width of the process (#194).
            return TryAtEachNativeWidth(site.Gamma, (string g, out SmtTypedTerm r) => LowerIntegerBitOperationAt(site, g, out r), out result);
        }

        return LowerIntegerBitOperationAt(site, site.Gamma, out result);
    }

    private static string BitVecLiteral(BigInteger value, int bits) =>
        $"(_ bv{(value & ((BigInteger.One << bits) - 1)).ToString(CultureInfo.InvariantCulture)} {bits})";

    /// <summary>The bits of an operand: the term itself where it is a bit-vector of the operand type's width, else the Int tied to a bit-vector.</summary>
    private bool TryBitsOf(SmtTypedTerm operand, int bits, BigInteger min, BigInteger max, out string bv)
    {
        var sort = _types.GetSort(operand.Type);
        if (ContractExpressionTranslator.IsBitVecSort(sort))
        {
            bv = operand.Term;
            return (sort == "(_ BitVec 32)" ? 32 : 64) == bits;
        }

        bv = sort == "Int" ? ToBitVec(operand.Term, bits, min, max) : string.Empty;
        return sort == "Int";
    }

    /// <summary>A bit-vector term used several times: a name stays, anything larger is bound once.</summary>
    private static string WithShared(string term, string name, Func<string, string> body)
    {
        if (term.IndexOf(' ') < 0 && term.IndexOf('(') < 0)
        {
            return body(term);
        }

        return $"(let (({name} {term})) {body(name)})";
    }

    /// <summary>A count of at most 64 (computed in 32 bits) as a term of <paramref name="type"/>'s sort.</summary>
    private string CountOfType(string bv32, ITypeSymbol type)
    {
        var sort = _types.GetSort(type);
        if (sort == "(_ BitVec 32)")
        {
            return bv32;
        }

        if (sort == "(_ BitVec 64)")
        {
            return $"((_ zero_extend 32) {bv32})";
        }

        return FromBitVec(bv32, 32, signed: false);
    }

    private bool LowerIntegerBitOperationAt(BclSite site, string gamma, out SmtTypedTerm result)
    {
        result = default!;
        var method = site.Invocation!.TargetMethod;
        var args = site.Arguments;
        if (!method.IsStatic || args.Count == 0 || method.Parameters.Length != args.Count)
        {
            return false;
        }

        var operandType = method.Parameters[0].Type;
        if (!TryGetIntegralBounds(operandType, out var min, out var max, out var bits, out var signed) || bits is not (32 or 64))
        {
            return false;
        }

        var a = _translator.UnwrapRefinedIfApplicable(args[0]);
        var aSort = _types.GetSort(a.Type);
        if (!TryBitsOf(a, bits, min, max, out var x))
        {
            return false;
        }

        var returnType = method.ReturnType;
        string Lit(int n) => IntegerLiteralOfType(returnType, n);
        string Bit(string v, int i) => $"(= ((_ extract {i} {i}) {v}) #b1)";
        string Chain(string v, IEnumerable<int> order, Func<int, int> valueOf, int fallback)
        {
            var term = Lit(fallback);
            foreach (var i in order.Reverse())
            {
                term = $"(ite {Bit(v, i)} {Lit(valueOf(i))} {term})";
            }

            return term;
        }

        SmtTypedTerm Done(string term) => new(term, returnType);

        switch (method.Name)
        {
            case "PopCount" when args.Count == 1:
            {
                // The parallel count (pairs, nibbles, bytes, then the sum of the bytes by a multiplication): Z3 decides it far more
                // easily than a sum of the single bits.
                string C(BigInteger v) => BitVecLiteral(v, bits);
                var m1 = bits == 32 ? 0x55555555UL : 0x5555555555555555UL;
                var m2 = bits == 32 ? 0x33333333UL : 0x3333333333333333UL;
                var m4 = bits == 32 ? 0x0F0F0F0FUL : 0x0F0F0F0F0F0F0F0FUL;
                var h01 = bits == 32 ? 0x01010101UL : 0x0101010101010101UL;
                var swar = WithShared(x, "_bx", v =>
                    $"(let ((_p1 (bvsub {v} (bvand (bvlshr {v} {C(1)}) {C(m1)})))) " +
                    $"(let ((_p2 (bvadd (bvand _p1 {C(m2)}) (bvand (bvlshr _p1 {C(2)}) {C(m2)})))) " +
                    $"(let ((_p3 (bvand (bvadd _p2 (bvlshr _p2 {C(4)})) {C(m4)}))) " +
                    $"(bvlshr (bvmul _p3 {C(h01)}) {C(bits - 8)}))))");
                var count32 = bits == 32 ? swar : $"((_ extract 31 0) {swar})";
                result = Done(CountOfType(count32, returnType));
                return true;
            }

            case "LeadingZeroCount" when args.Count == 1:
                result = Done(WithShared(x, "_bx", v => Chain(v, Enumerable.Range(0, bits).Select(i => bits - 1 - i), i => bits - 1 - i, bits)));
                return true;

            case "TrailingZeroCount" when args.Count == 1:
                result = Done(WithShared(x, "_bx", v => Chain(v, Enumerable.Range(0, bits), i => i, bits)));
                return true;

            case "Log2" when args.Count == 1:
            {
                if (signed && ChecksThrowingOperations(site.EmitObligations))
                {
                    // int.Log2, long.Log2 and nint.Log2 throw ArgumentOutOfRangeException for a negative value.
                    var zero = aSort == "Int" ? "0" : BitVecLiteral(BigInteger.Zero, bits);
                    EmitSafetyObligation("Precondition", $"{operandType.Name}.Log2 requires a non-negative value (ArgumentOutOfRangeException)", site.Location, gamma,
                        $"({(aSort == "Int" ? ">=" : "bvsge")} {a.Term} {zero})");
                }

                result = Done(WithShared(x, "_bx", v => Chain(v, Enumerable.Range(1, bits - 1).Select(i => bits - i), i => i, 0)));
                return true;
            }

            case "IsPow2" when args.Count == 1:
            {
                var zero = BitVecLiteral(BigInteger.Zero, bits);
                var one = BitVecLiteral(BigInteger.One, bits);
                result = Done(WithShared(x, "_bx", v => $"(and {(signed ? $"(bvsgt {v} {zero})" : $"(not (= {v} {zero}))")} (= (bvand {v} (bvsub {v} {one})) {zero}))"));
                return true;
            }

            case "IsEvenInteger" or "IsOddInteger" when args.Count == 1:
            {
                var even = method.Name == "IsEvenInteger";
                result = aSort == "Int"
                    ? Done($"(= (mod {a.Term} 2) {(even ? "0" : "1")})")
                    : Done($"(= ((_ extract 0 0) {x}) {(even ? "#b0" : "#b1")})");
                return true;
            }

            case "RotateLeft" or "RotateRight" when args.Count == 2:
            {
                // The JIT of .NET 8 to 11 folds a rotate of two constants on a 32-bit operand into a constant that is not sign-extended
                // (dotnet/runtime#135814, fixed only for .NET 12), so a later comparison, division or remainder with it is wrong in optimized
                // code. long and ulong are not affected (checked); nint and nuint are 32 bits in a 32-bit process.
                if ((bits == 32 || IsNativeInteger(operandType)) && site.Invocation!.Arguments.Length == 2 &&
                    site.Invocation.Arguments.All(arg => arg.Value.ConstantValue.HasValue))
                {
                    throw new ContractLoweringException(
                        $"'{site.Invocation.Syntax}': a rotate of two constants is folded wrongly by the .NET 8-11 JIT (dotnet/runtime#135814); write the constant instead.");
                }

                var offset = _translator.UnwrapRefinedIfApplicable(args[1]);
                string count;
                if (TryParseNumeral(offset.Term, out var literal))
                {
                    count = BitVecLiteral(((literal % bits) + bits) % bits, bits);
                }
                else if (_types.GetSort(offset.Type) is { } offsetSort && (offsetSort == "(_ BitVec 32)" || offsetSort == "Int" &&
                         TryGetIntegralBounds(offset.Type, out var oMin, out var oMax, out var oBits, out _) && oBits == 32))
                {
                    // The low bits of the offset are its value modulo the width (a negative offset included): mask the 32 bits of it.
                    var offsetBits = offsetSort == "Int" ? ToBitVec(offset.Term, 32, oMin, oMax) : offset.Term;
                    var masked = $"(bvand {offsetBits} (_ bv{bits - 1} 32))";
                    count = bits == 32 ? masked : $"((_ zero_extend 32) {masked})";
                }
                else
                {
                    return false;
                }

                // x << c | x >> (width - c): c is already below the width, and a shift by the whole width gives 0, so c = 0 is x.
                var (up, down) = method.Name == "RotateLeft" ? ("bvshl", "bvlshr") : ("bvlshr", "bvshl");
                var rotated = WithShared(x, "_bx", v => WithShared(count, "_bc", c =>
                    $"(bvor ({up} {v} {c}) ({down} {v} (bvsub {BitVecLiteral(bits, bits)} {c})))"));
                result = Done(ReadBack(rotated, bits, signed, returnType));
                return true;
            }

            case "CopySign" when args.Count == 2 && signed:
            {
                var sign = _translator.UnwrapRefinedIfApplicable(args[1]);
                var isInt = aSort == "Int";
                if (_types.GetSort(sign.Type) != aSort)
                {
                    return false;
                }

                var zero = isInt ? "0" : BitVecLiteral(BigInteger.Zero, bits);
                string Negative(string t) => $"({(isInt ? "<" : "bvslt")} {t} {zero})";
                string Negate(string t) => isInt ? $"(- {t})" : $"(bvneg {t})";
                if (ChecksThrowingOperations(site.EmitObligations))
                {
                    // CopySign(MinValue, a sign that is zero or positive) has no positive counterpart and throws OverflowException.
                    EmitSafetyObligation("Overflow", $"{operandType.Name}.CopySign(MinValue, a non-negative sign) throws OverflowException", site.Location, gamma,
                        $"(not (and (= {a.Term} {IntegerLiteralOfType(operandType, min)}) (not {Negative(sign.Term)})))");
                }

                result = Done($"(ite {Negative(sign.Term)} (ite {Negative(a.Term)} {a.Term} {Negate(a.Term)}) (ite {Negative(a.Term)} {Negate(a.Term)} {a.Term}))");
                return true;
            }

            case "RoundUpToPowerOf2" when args.Count == 1 && !signed:
            {
                // The bit trick: smear the bits of x - 1 downward, add 1. 0 gives 0, and so does a value above the top power of two.
                var one = BitVecLiteral(BigInteger.One, bits);
                var steps = new List<int>();
                for (var s = 1; s < bits; s <<= 1)
                {
                    steps.Add(s);
                }

                var term = "_ru" + steps.Count;
                var body = $"(bvadd {term} {one})";
                for (var i = steps.Count - 1; i >= 0; i--)
                {
                    var previous = "_ru" + i;
                    var next = "_ru" + (i + 1);
                    body = $"(let (({next} (bvor {previous} (bvlshr {previous} {BitVecLiteral(steps[i], bits)})))) {body})";
                }

                body = $"(let ((_ru0 (bvsub {x} {one}))) {body})";
                result = Done(ReadBack(body, bits, signed: false, returnType));
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>A bit-vector result as a term of <paramref name="type"/>: the bit-vector itself where the type is one, else the Int it reads back as.</summary>
    private string ReadBack(string bv, int bits, bool signed, ITypeSymbol type) =>
        ContractExpressionTranslator.IsBitVecSort(_types.GetSort(type)) ? bv : FromBitVec(bv, bits, signed);

    /// <summary><c>Math.BigMul</c>, <c>int.BigMul</c>, <c>uint.BigMul</c>, <c>long.BigMul</c>, <c>ulong.BigMul</c>.</summary>
    internal bool LowerIntegerBigMul(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.IntegerBigMul);
        result = default!;
        var method = site.Invocation!.TargetMethod;
        var args = site.Arguments;
        var hasOut = method.Parameters.Length == 3 && method.Parameters[2].RefKind == RefKind.Out;
        if (method.Name != "BigMul" || !method.IsStatic || args.Count != method.Parameters.Length || args.Count is not (2 or 3) ||
            args.Count == 3 && !hasOut || IsNativeInteger(method.Parameters[0].Type))
        {
            return false;
        }

        var operandType = method.Parameters[0].Type;
        if (!TryGetIntegralBounds(operandType, out var min, out var max, out var bits, out var signed) || bits is not (32 or 64))
        {
            return false;
        }

        var a = _translator.UnwrapRefinedIfApplicable(args[0]);
        var b = _translator.UnwrapRefinedIfApplicable(args[1]);
        var returnType = method.ReturnType;
        var outType = hasOut ? method.Parameters[2].Type : null;
        var wide = bits * 2;
        string high;
        string? low = null;

        if (ContractExpressionTranslator.IsBitVecSort(_types.GetSort(returnType)))
        {
            // int * int as a bit-vector long, and the halves of a long * long: the product of the sign-extended operands.
            if (!TryBitsOf(a, bits, min, max, out var abv) || !TryBitsOf(b, bits, min, max, out var bbv))
            {
                return false;
            }

            var extend = signed ? "sign_extend" : "zero_extend";
            var product = $"(bvmul ((_ {extend} {bits}) {abv}) ((_ {extend} {bits}) {bbv}))";
            if (hasOut)
            {
                high = $"((_ extract {wide - 1} {bits}) {product})";
                low = $"((_ extract {bits - 1} 0) {product})";
            }
            else
            {
                high = product;
            }
        }
        else
        {
            // The exact product of two Ints (a long or ulong in the default mode, Int128 and UInt128 always).
            string IntOf(SmtTypedTerm t)
            {
                var sort = _types.GetSort(t.Type);
                return ContractExpressionTranslator.IsBitVecSort(sort) ? FromBitVec(t.Term, sort == "(_ BitVec 32)" ? 32 : 64, signed) : t.Term;
            }

            var product = $"(* {IntOf(a)} {IntOf(b)})";
            if (hasOut)
            {
                var modulus = CalendarArithmetic.FormatBigInt(BigInteger.One << bits);
                high = $"(div {product} {modulus})";
                var wrapped = $"(mod {product} {modulus})";
                low = signed
                    ? $"(let ((_bl {wrapped})) (ite (>= _bl {CalendarArithmetic.FormatBigInt(BigInteger.One << (bits - 1))}) (- _bl {modulus}) _bl))"
                    : wrapped;
            }
            else
            {
                high = product;
            }
        }

        if (hasOut)
        {
            BindOutArgument(site.Invocation, 2, BindSsaValue("bigmul_low", new SmtTypedTerm(low!, outType!)), site.Env);
            result = BindSsaValue("bigmul_high", new SmtTypedTerm(high, returnType));
        }
        else
        {
            result = BindSsaValue("bigmul", new SmtTypedTerm(high, returnType));
        }

        return true;
    }
}
