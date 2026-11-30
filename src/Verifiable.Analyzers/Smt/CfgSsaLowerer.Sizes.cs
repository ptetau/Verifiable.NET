using System.Globalization;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Collection sizes under <c>[CheckedArithmetic]</c> (#184). The collection models keep a size (<c>Count</c>, <c>Length</c>, a
/// LINQ <c>Count</c>) and an index as an SMT <c>Int</c>, in every mode. Under <c>[CheckedArithmetic]</c> a C# <c>int</c> is a
/// 32-bit vector, so the two meet at a boundary: a size read as an <c>int</c> goes through <see cref="SizeAsInt"/>, and an
/// <c>int</c> used as an index goes back through <c>ContractExpressionTranslator.IntTermForIndex</c> (the signed value of the
/// bits, which is exact).
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    private const int MaxSize = int.MaxValue;
    private const string SizeOutOfRangeDecl = "(declare-fun ver-size-out-of-range (Int) (_ BitVec 32))";

    /// <summary>
    /// <paramref name="sizeTerm"/>, an Int that is the size of a collection, as an <c>int</c> of the scope's sort. In the default
    /// mode that is the Int itself. Under <c>[CheckedArithmetic]</c> it is a 32-bit vector that holds the same value when the size
    /// is in 0..int.MaxValue, which every size of a real collection is (the model states it for each collection it does not build
    /// itself). Outside that range the vector is left unknown, never the size cut to 32 bits: a model state that no program
    /// reaches (a list one past int.MaxValue items) then proves nothing.
    /// </summary>
    private SmtTypedTerm SizeAsInt(string sizeTerm)
    {
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        if (_types.GetSort(intType) != "(_ BitVec 32)")
        {
            return new SmtTypedTerm(sizeTerm, intType);
        }

        var isLiteral = TryParseNumeral(sizeTerm, out var literal);
        if (isLiteral && literal.Sign >= 0 && literal <= MaxSize)
        {
            return new SmtTypedTerm($"(_ bv{literal.ToString(CultureInfo.InvariantCulture)} 32)", intType);
        }

        // Inside a quantifier or a definition with binders, the size may mention a bound name, so no constant can stand for it:
        // the vector is the size's bits where it is in range, and an unknown function of the size where it is not. A literal
        // out of range (a size on a path after a failed check, such as RemoveAt on an empty list) is that unknown too.
        if (isLiteral || _inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(sizeTerm))
        {
            // Looked up, not remembered: a quantified assumption that is given up removes the declarations it made.
            if (!_decls.Contains(SizeOutOfRangeDecl))
            {
                _decls.Add(SizeOutOfRangeDecl);
            }

            return new SmtTypedTerm(
                $"(ite (and (<= 0 {sizeTerm}) (<= {sizeTerm} {MaxSize.ToString(CultureInfo.InvariantCulture)})) ((_ int2bv 32) {sizeTerm}) (ver-size-out-of-range {sizeTerm}))",
                intType);
        }

        // A fresh vector tied to the size for sizes in 0..int.MaxValue (see ToBitVec): Z3 decides that tie where it often gives up
        // on int2bv.
        return new SmtTypedTerm(ToBitVec(sizeTerm, 32, BigInteger.Zero, MaxSize), intType);
    }
}
