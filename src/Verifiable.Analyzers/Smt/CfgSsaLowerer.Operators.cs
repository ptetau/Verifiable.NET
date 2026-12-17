using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>The built-in unary and binary operators, with their overflow and division checks.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>A built-in unary operator (<c>-</c>, <c>+</c>, <c>~</c>, <c>!</c>) on a lowered operand.</summary>
    private SmtTypedTerm LowerBuiltInUnary(IUnaryOperation un, SmtTypedTerm uOp, string gamma, bool emitObligations)
    {
        if (un.OperatorKind is UnaryOperatorKind.Minus or UnaryOperatorKind.Plus &&
            TryLowerBclUnaryOperator(un.OperatorKind, uOp, un, gamma, emitObligations, out var decimalUnary))
            return decimalUnary;
        if (un.OperatorKind == UnaryOperatorKind.Hat)
            return LowerHat(un, uOp, gamma, emitObligations);
        if (un.OperatorKind == UnaryOperatorKind.BitwiseNegation)
            return LowerBitwiseComplement(uOp, un.Type ?? uOp.Type);
        if (un.OperatorKind == UnaryOperatorKind.Not)
            return new SmtTypedTerm($"(not {uOp.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
        if (un.OperatorKind == UnaryOperatorKind.Minus)
        {
            return LowerBuiltInNegation(un, uOp, gamma, emitObligations);
        }
        if (un.OperatorKind == UnaryOperatorKind.Plus)
            return uOp;
        if (!emitObligations)
            throw new ContractLoweringException($"Unsupported unary operator '{un.OperatorKind}' in specification.");
        return uOp;
    }

    /// <summary>Unary minus: a time span, a float, a bit-vector or an integer with its overflow check, or a real number.</summary>
    private SmtTypedTerm LowerBuiltInNegation(IUnaryOperation un, SmtTypedTerm uOp, string gamma, bool emitObligations)
    {
        if (TryLowerBclCalendarUnaryMinus(uOp, un, gamma, out var timeSpanNegation))
        {
            return timeSpanNegation;
        }
        uOp = _translator.UnwrapRefinedIfApplicable(uOp);
        var sort = _types.GetSort(uOp.Type);
        if (SmtFloat.IsFloatSort(sort))
            return new SmtTypedTerm($"(fp.neg {uOp.Term})", uOp.Type);
        if (_types.UseBitVec && sort is "(_ BitVec 32)" or "(_ BitVec 64)")
        {
            return LowerBitVecNegation(un, uOp, sort, gamma, emitObligations);
        }
        if (sort == "Int" && TryGetIntegralRange(un.Type ?? uOp.Type, out var negRange) &&
            LowerIntegerNegation(un, uOp, negRange, gamma, emitObligations) is { } negation)
        {
            return negation;
        }
        if (sort == "Real")
            PropagateDecimalNegation(uOp.Term, $"(- {uOp.Term})");
        return new SmtTypedTerm($"(- {uOp.Term})", uOp.Type);
    }

    /// <summary>Unary minus on a bit-vector: the smallest value has no negation, which is checked where overflow is.</summary>
    private SmtTypedTerm LowerBitVecNegation(IUnaryOperation un, SmtTypedTerm uOp, string sort, string gamma, bool emitObligations)
    {
        if (ChecksThrowingOperations(emitObligations) && MustNotOverflow(un.Syntax, un.IsChecked))
        {
            var minVal = sort == "(_ BitVec 32)" ? "(_ bv2147483648 32)" : "(_ bv9223372036854775808 64)";
            EmitSafetyObligation("Overflow", $"Unary negation overflow check on '{un.Syntax}'", un.Syntax.GetLocation(), gamma, $"(not (= {uOp.Term} {minVal}))");
        }
        return new SmtTypedTerm($"(bvneg {uOp.Term})", uOp.Type);
    }

    /// <summary>Where a binary operator is written, and which checks it emits.</summary>
    private readonly record struct OperatorSite(string Gamma, Location Loc, bool EmitObligations, bool CheckOverflow);

    private SmtTypedTerm LowerBinaryOperator(
        BinaryOperatorKind kind,
        SmtTypedTerm left,
        SmtTypedTerm right,
        ITypeSymbol resultType,
        string gamma,
        Location loc,
        bool emitObligations = true,
        bool checkOverflow = true)
    {
        // nint and nuint: the operator at each width of the process (#194).
        if (_nativeBits is null && InvolvesNativeInteger(left.Type, right.Type, resultType))
        {
            return AtEachNativeWidth(gamma, g => LowerBinaryOperator(kind, left, right, resultType, g, loc, emitObligations, checkOverflow));
        }

        if (TryLowerBclCalendarBinaryOperator(kind, left, right, resultType, gamma, loc, out var calRes))
        {
            return calRes;
        }

        if (IsStringConcatenation(kind, resultType, left, right))
        {
            return LowerStringConcatenation(left, right, operation: null, gamma, loc, emitObligations);
        }

        if (kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
        {
            return LowerEqualityOperator(kind, left, right, resultType, gamma, loc, emitObligations);
        }

        if (kind is BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual &&
            TryLowerBclStructOperator(kind, left, right, resultType, gamma, loc, emitObligations, out var structOrdering))
        {
            return structOrdering;
        }

        if (kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract &&
            TryLowerEnumArithmetic(kind, left, right, resultType, gamma, loc, emitObligations, checkOverflow, out var enumArith))
        {
            return enumArith;
        }

        return LowerUnifiedBinaryOperator(kind, left, right, resultType, new OperatorSite(gamma, loc, emitObligations, checkOverflow));
    }

    /// <summary>== and != : IEEE equality for floats, the decimal, string and struct operators, otherwise equality of the values.</summary>
    private SmtTypedTerm LowerEqualityOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc, bool emitObligations)
    {
        RefuseReferenceEquality(left, right);
        if (LowerConstrainedFloatEquality(kind, left, right) is { } constrainedEquality)
        {
            return constrainedEquality;
        }
        if (IsFloatOperand(left) || IsFloatOperand(right))
        {
            // `==` on double and float is IEEE equality: NaN equals nothing, -0.0 equals 0.0 (#127).
            var (lFp, rFp, uFp) = _translator.UnifyNumericPair(left, right);
            return TryLowerBclBinaryOperator(kind, uFp.SpecialType, left, right, resultType, gamma, loc, emitObligations, out var fpEquality)
                ? fpEquality
                : LowerFloatOperator(kind, lFp, rFp, _types.GetSort(uFp), resultType, emitObligations);
        }
        if ((_translator.UnwrapRefinedIfApplicable(left).Type.SpecialType == SpecialType.System_Decimal ||
             _translator.UnwrapRefinedIfApplicable(right).Type.SpecialType == SpecialType.System_Decimal) &&
            TryLowerBclBinaryOperator(kind, SpecialType.System_Decimal, left, right, resultType, gamma, loc, emitObligations, out var decEquality))
        {
            return decEquality;
        }
        if (TryLowerBclStringEquality(kind, left, right, resultType, gamma, loc, emitObligations, out var strEquality))
        {
            return strEquality;
        }
        return TryLowerBclStructOperator(kind, left, right, resultType, gamma, loc, emitObligations, out var structEquality)
            ? structEquality
            : LowerStructuralEquality(kind, left, right);
    }

    /// <summary>The two operands of a binary operator in their common type, and the SMT sort of that type.</summary>
    private readonly record struct UnifiedOperands(string LTerm, string RTerm, ITypeSymbol Unified, string Sort, bool IsBv);

    /// <summary>A numeric or boolean operator, once both operands have one common type.</summary>
    private SmtTypedTerm LowerUnifiedBinaryOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var (lTerm, rTerm, unified) = _translator.UnifyNumericPair(left, right);
        var sort = _types.GetSort(unified);
        var isBv = ContractExpressionTranslator.IsBitVecSort(sort);

        if (SmtFloat.IsFloatSort(sort))
        {
            // The comparisons are manifest members (double.op_LessThan, ...); the arithmetic of double and float is the language's own.
            return TryLowerBclBinaryOperator(kind, unified.SpecialType, left, right, resultType, gamma, loc, emitObligations, out var fpResult)
                ? fpResult
                : LowerFloatOperator(kind, lTerm, rTerm, sort, resultType, emitObligations);
        }

        if (sort == "Real" && unified.SpecialType == SpecialType.System_Decimal &&
            TryLowerBclBinaryOperator(kind, SpecialType.System_Decimal, left, right, resultType, gamma, loc, emitObligations, out var decResult))
        {
            return decResult;
        }

        if (IsBitwiseOrShift(kind) && TryLowerBitwiseOperator(kind, lTerm, rTerm, sort, IsShift(kind) ? left.Type : unified, resultType, out var bitwise))
        {
            return bitwise;
        }

        return LowerCheckedArithmetic(kind, new UnifiedOperands(lTerm, rTerm, unified, sort, isBv), resultType, site);
    }

    /// <summary>Arithmetic, division and comparison on the unified operands, with the overflow and division checks.</summary>
    private SmtTypedTerm LowerCheckedArithmetic(BinaryOperatorKind kind, UnifiedOperands operands, ITypeSymbol resultType, OperatorSite site)
    {
        var lTerm = operands.LTerm;
        var rTerm = operands.RTerm;
        var sort = operands.Sort;
        var isBv = operands.IsBv;
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        CheckBitVecOverflow(kind, lTerm, rTerm, sort, isBv, site);

        if (TryLowerRangedIntegerArithmetic(kind, operands, resultType, site, out var rangedArithmetic))
        {
            return rangedArithmetic;
        }

        if (kind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder && sort != "Real")
        {
            return LowerIntegerDivision(kind, lTerm, rTerm, sort, resultType, gamma, loc, emitObligations);
        }

        CheckRealDivisor(kind, sort, rTerm, site);

        return LowerPlainBinaryOperator(kind, lTerm, rTerm, isBv, resultType, emitObligations);
    }

    /// <summary>Under [CheckedArithmetic], +, - and * on a bit-vector must not overflow.</summary>
    private void CheckBitVecOverflow(BinaryOperatorKind kind, string lTerm, string rTerm, string sort, bool isBv, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var checkOverflow = site.CheckOverflow;
        if (ChecksThrowingOperations(emitObligations) && checkOverflow && isBv && kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply)
        {
            EmitBitVecOverflowObligation(kind, lTerm, rTerm, sort, gamma, loc);
        }
    }

    /// <summary>+, - and * on an integer with a range: the overflow check, and the wrapped result where the value may wrap.</summary>
    private bool TryLowerRangedIntegerArithmetic(BinaryOperatorKind kind, UnifiedOperands operands, ITypeSymbol resultType, OperatorSite site, out SmtTypedTerm result)
    {
        var lTerm = operands.LTerm;
        var rTerm = operands.RTerm;
        var unified = operands.Unified;
        var sort = operands.Sort;
        var isBv = operands.IsBv;
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var checkOverflow = site.CheckOverflow;
        if (!isBv && sort == "Int" && TryGetIntegralRange(unified, out var range) &&
            kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply)
        {
            var op = kind switch { BinaryOperatorKind.Add => "+", BinaryOperatorKind.Subtract => "-", _ => "*" };
            var exact = $"({op} {lTerm} {rTerm})";
            if (!checkOverflow)
            {
                // Arithmetic that may wrap: the C# result is the exact result reduced into the type's range.
                result = new SmtTypedTerm(WrapIntoRange(exact, range), resultType);
                return true;
            }

            if (ChecksThrowingOperations(emitObligations))
            {
                EmitIntOverflowObligation(kind.ToString(), exact, range, gamma, loc, lTerm, rTerm);
            }

            // Under [CheckedArithmetic] a value is a bit-vector, which wraps whether or not the overflow was refuted.
            if (_types.UseBitVec)
            {
                result = new SmtTypedTerm(WrapIntoRange(exact, range), resultType);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>/ and % on a real number: the divisor must not be zero.</summary>
    private void CheckRealDivisor(BinaryOperatorKind kind, string sort, string rTerm, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        if (kind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder && sort == "Real")
        {
            if (ChecksThrowingOperations(emitObligations))
                EmitSafetyObligation("DivisionByZero", "Divisor must be non-zero", loc, gamma, $"(not (= {rTerm} 0.0))");
        }
    }

    /// <summary>The SMT operator for a C# operator that needs no check of its own.</summary>
    private SmtTypedTerm LowerPlainBinaryOperator(BinaryOperatorKind kind, string lTerm, string rTerm, bool isBv, ITypeSymbol resultType, bool emitObligations)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        return kind switch
        {
            BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual =>
                LowerOrdering(kind, lTerm, rTerm, isBv),
            BinaryOperatorKind.Add => new SmtTypedTerm($"({(isBv ? "bvadd" : "+")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Subtract => new SmtTypedTerm($"({(isBv ? "bvsub" : "-")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Multiply => new SmtTypedTerm($"({(isBv ? "bvmul" : "*")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Divide => new SmtTypedTerm($"(/ {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Remainder => new SmtTypedTerm(RealRemainder(lTerm, rTerm), resultType),
            BinaryOperatorKind.And => new SmtTypedTerm($"(and {lTerm} {rTerm})", boolType),
            BinaryOperatorKind.Or => new SmtTypedTerm($"(or {lTerm} {rTerm})", boolType),
            _ when !emitObligations => throw new ContractLoweringException($"Unsupported binary operator '{kind}' in specification."),
            _ => BindSsaValue("bin", new SmtTypedTerm(_types.GetDefaultTerm(resultType), resultType), isFreshFreeSymbol: true)
        };
    }

    private void EmitBitVecOverflowObligation(BinaryOperatorKind kind, string lTerm, string rTerm, string sort, string gamma, Location loc)
    {
        var extBits = sort == "(_ BitVec 32)" ? 32 : 64;
        var extSortWidth = sort == "(_ BitVec 32)" ? 64 : 128;
        var op = kind switch
        {
            BinaryOperatorKind.Add => "bvadd",
            BinaryOperatorKind.Subtract => "bvsub",
            BinaryOperatorKind.Multiply => "bvmul",
            _ => "bvadd"
        };

        var extResult = $"({op} ((_ sign_extend {extBits}) {lTerm}) ((_ sign_extend {extBits}) {rTerm}))";
        string minBv, maxBv;
        if (extSortWidth == 64)
        {
            minBv = "(bvneg (_ bv2147483648 64))";
            maxBv = "(_ bv2147483647 64)";
        }
        else
        {
            minBv = "(bvneg (_ bv9223372036854775808 128))";
            maxBv = "(_ bv9223372036854775807 128)";
        }

        var goal = $"(and (bvsge {extResult} {minBv}) (bvsle {extResult} {maxBv}))";
        EmitSafetyObligation("Overflow", $"Checked arithmetic overflow check ({kind})", loc, gamma, goal);
    }
}
