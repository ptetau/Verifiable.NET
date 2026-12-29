// An interface marked [Verifiable] may be the type of a value: every type that implements it is proved to keep its rules, so a
// call through it goes by them. Records, structs, a default method, a list and a type parameter limited to it all work.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIpTaxRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000_000, "A sale, not a refund.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Tax is never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IpNoTax : IIpTaxRule;

[Verifiable]
public sealed record IpGst(int Percent) : IIpTaxRule
{
    [Invariant("A percentage.")]
    public bool IsPercent => Percent >= 0 && Percent <= 100;

    public long TaxOn(long net) => net / 100 * Percent;
}

[Verifiable]
public readonly record struct IpFlat(long Fee) : IIpTaxRule
{
    public long TaxOn(long net)
    {
        Spec.Ensures(Spec.Result<long>() == 0 || Spec.Result<long>() == Fee, "The fee, where it fits.");
        return Fee >= 0 && Fee <= net ? Fee : 0;
    }
}

[Verifiable]
public sealed record IpSale(long Net, IIpTaxRule Rule);

[Verifiable]
public static class IpApp
{
    public static long Gross(IIpTaxRule rule, long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(gross => gross >= net && gross <= 2 * net, "The sale and its tax.");
        return net + rule.TaxOn(net);
    }

    public static long WithFlatFee(long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(gross => gross >= net, "Never less.");
        return Gross(new IpFlat(30), net);
    }

    public static long OfSale(IpSale sale)
    {
        Spec.Requires(sale.Net >= 0 && sale.Net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "Never negative.");
        return sale.Rule.TaxOn(sale.Net);
    }

    public static IpSale NewSale(bool taxed, long net)
    {
        Spec.Ensures<IpSale>(s => s.Net == net && s.Rule != null, "The sale it is given.");
        IIpTaxRule rule = taxed ? new IpGst(15) : new IpNoTax();
        return new IpSale(net, rule);
    }

    public static long OfFirst(ImmutableArray<IIpTaxRule> rules, long net)
    {
        Spec.Requires(!rules.IsDefaultOrEmpty, "There is a rule.");
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Kept by every rule.");
        return rules[0].TaxOn(net);
    }

    public static long OfAny<T>(T rule, long net) where T : IIpTaxRule
    {
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(tax => tax <= net, "Kept by every rule.");
        return rule.TaxOn(net);
    }

    public static long OfGst(long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(tax => tax == net / 100 * 15, "Fifteen percent.");
        return new IpGst(15).TaxOn(net);
    }
}
