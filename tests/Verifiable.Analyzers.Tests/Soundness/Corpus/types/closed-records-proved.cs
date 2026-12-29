// A closed family of records (#368): an abstract record that only this project's sealed records derive from. A switch over
// it needs no default arm, `is` tells the cases apart, and what the case stores can be read.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record Payment;

internal sealed record Cash(long Amount) : Payment;

internal sealed record Card(long Amount, string Last4) : Payment;

internal sealed record Voucher : Payment;

// Public, and still closed: no other assembly can override an internal abstract member.
public abstract record ClosedMove(int Units)
{
    internal abstract int Sign { get; }
}

public sealed record StockIn(int Units) : ClosedMove(Units)
{
    internal override int Sign => 1;
}

public sealed record StockOut(int Units, int Order) : ClosedMove(Units)
{
    internal override int Sign => -1;
}

[Verifiable]
internal static class ClosedRecordsProved
{
    public static long Taken(Payment p)
    {
        Spec.Ensures<long>(r => r == (p is Cash ? ((p is Cash { Amount: var a }) ? a : 0) : r), "Cash gives its amount.");
        return p switch
        {
            Cash c => c.Amount,
            Card c => c.Amount,
            Voucher => 0,
        };
    }

    public static int Kind(Payment p)
    {
        Spec.Ensures<int>(r => (r == 1) == (p is Cash), "1 is cash.");
        Spec.Ensures<int>(r => (r == 2) == (p is Card), "2 is a card.");
        Spec.Ensures<int>(r => r >= 1 && r <= 3, "There is no other kind.");
        switch (p)
        {
            case Cash:
                return 1;
            case Card:
                return 2;
            case Voucher:
                return 3;
            default:
                return 0;
        }
    }

    public static bool OnlyOneCase(Payment p)
    {
        Spec.Ensures<bool>(r => !r, "No value is two cases.");
        return p is Cash && p is Card;
    }

    public static bool NullIsNoCase(Payment? p)
    {
        Spec.Ensures<bool>(r => r == (p is null), "What is no case is null.");
        return p is not Cash and not Card and not Voucher;
    }

    public static long BuiltThenMatched(long amount)
    {
        Spec.Ensures<long>(r => r == amount, "What went in comes out.");
        Payment p = new Card(amount, "4242");
        return p is Card { Last4: "4242", Amount: var a } ? a : -1;
    }

    public static bool AmountFits(Payment p)
    {
        Spec.Ensures<bool>(r => r, "A long is never more than its largest value.");
        return p is not Cash c || c.Amount <= long.MaxValue;
    }

    public static int BaseField(ClosedMove m)
    {
        Spec.Requires(m.Units >= 0 && m.Units <= 1000, "A small move.");
        Spec.Ensures<int>(r => m is StockIn ? r == m.Units : r == -m.Units, "In adds, out takes away.");
        return m switch
        {
            StockIn i => i.Units,
            StockOut o => -o.Units,
        };
    }

    public static int BaseFieldBuilt(int units, int order)
    {
        Spec.Ensures<int>(r => r == units, "The base record's field, through the case.");
        ClosedMove m = new StockOut(units, order);
        return m.Units;
    }

    public static bool FirstIsCash(ImmutableList<Payment> all)
    {
        Spec.Requires(all.Count > 0, "There is a payment.");
        Spec.Ensures<bool>(r => r == (all[0] is Cash), "Reads the first one.");
        return all[0] switch
        {
            Cash => true,
            Card or Voucher => false,
        };
    }
}
