using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Verifiable.Analyzers.Smt;

/// <summary>The only code that writes SMT-LIB text for a term or a sort. The spelling is the one the string-built code uses today.</summary>
internal static class SmtPrinter
{
    public static string Print(SmtSort sort) => sort.Kind switch
    {
        SmtSortKind.Bool => "Bool",
        SmtSortKind.Int => "Int",
        SmtSortKind.Real => "Real",
        SmtSortKind.String => "String",
        SmtSortKind.BitVec => FormattableString.Invariant($"(_ BitVec {sort.Width})"),
        SmtSortKind.Float => PrintFloat(sort),
        SmtSortKind.Seq => $"(Seq {Print(sort.Element!)})",
        SmtSortKind.Array => $"(Array {Print(sort.Element!)} {Print(sort.Value!)})",
        _ => sort.Name,
    };

    public static string Print(SmtTerm term)
    {
        switch (term.Kind)
        {
            case SmtTermKind.App:
                return PrintApplication(term);
            case SmtTermKind.List:
                return "(" + string.Join(" ", term.Args.Select(Print)) + ")";
            case SmtTermKind.BoolLit:
                return (bool)term.Value! ? "true" : "false";
            case SmtTermKind.IntLit:
                return PrintSigned((BigInteger)term.Value!, string.Empty);
            case SmtTermKind.RealInt:
                return PrintSigned((BigInteger)term.Value!, ".0");
            case SmtTermKind.RealDecimal:
                return ContractExpressionTranslator.FormatDecimalLiteral((decimal)term.Value!);
            case SmtTermKind.BitVecLit:
                return PrintBitVec((BigInteger)term.Value!, term.Sort.Width);
            case SmtTermKind.FloatLit:
                return SmtFloat.Literal((double)term.Value!, PrintFloat(term.Sort));
            case SmtTermKind.StringLit:
                return ContractExpressionTranslator.EscapeSmtString((string)term.Value!);
            default:
                return term.Head;
        }
    }

    private static string PrintFloat(SmtSort sort) => (sort.Width, sort.Significand) switch
    {
        (11, 53) => SmtFloat.Double,
        (8, 24) => SmtFloat.Single,
        (5, 11) => SmtFloat.Half,
        _ => FormattableString.Invariant($"(_ FloatingPoint {sort.Width} {sort.Significand})"),
    };

    private static string PrintSigned(BigInteger value, string suffix)
    {
        var digits = BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture) + suffix;
        return value.Sign < 0 ? $"(- {digits})" : digits;
    }

    private static string PrintBitVec(BigInteger value, int width)
    {
        var modulus = BigInteger.One << width;
        var pattern = ((value % modulus) + modulus) % modulus;
        return FormattableString.Invariant($"(_ bv{pattern.ToString(CultureInfo.InvariantCulture)} {width})");
    }

    private static string PrintApplication(SmtTerm term)
    {
        var sb = new StringBuilder("(");
        if (term.Indices.Count == 0)
        {
            sb.Append(term.Head);
        }
        else
        {
            sb.Append("(_ ").Append(term.Head);
            foreach (var index in term.Indices)
            {
                sb.Append(' ').Append(index.ToString(CultureInfo.InvariantCulture));
            }

            sb.Append(')');
        }

        if (term.Rounded)
        {
            sb.Append(' ').Append(SmtFloat.Rne);
        }

        foreach (var arg in term.Args)
        {
            sb.Append(' ').Append(Print(arg));
        }

        return sb.Append(')').ToString();
    }
}
