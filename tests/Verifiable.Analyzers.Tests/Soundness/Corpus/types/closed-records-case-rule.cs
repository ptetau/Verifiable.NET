// What a case's own type says is known once a value is found to be that case (#368): its rule, its parts' rules and that its
// parts are not null. The check where a method starts looks at the case, and every hand-off proves the same.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrRuleCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrRuleOwner(int Age);

[Verifiable]
internal abstract record CrRulePayment;

[Verifiable]
internal sealed record CrRuleCash(int Amount, CrRuleCount Notes) : CrRulePayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrRuleCard(CrRuleOwner Holder, int Amount) : CrRulePayment;

[Verifiable]
internal static class CrRuleProgram
{
    public static int Taken(CrRulePayment p)
    {
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        return p switch
        {
            CrRuleCash c => c.Amount,
            CrRuleCard card => card.Holder.Age > 0 ? card.Holder.Age : 1,
        };
    }

    public static int Notes(CrRulePayment p)
    {
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return p is CrRuleCash c ? c.Notes.Value : 0;
    }

    public static int InAList(System.Collections.Immutable.ImmutableList<CrRulePayment> all)
    {
        Spec.Requires(all.Count > 0, "One at least.");
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        return all[0] is CrRuleCash c ? c.Amount : 1;
    }

    public static CrRulePayment Doubled(CrRulePayment p)
    {
        Spec.Requires(p is not CrRuleCash big || big.Amount < 1000, "Small.");
        return p is CrRuleCash c ? new CrRuleCash(c.Amount * 2, c.Notes) : p;
    }

    public static int Handed(CrRulePayment p) => Taken(p);
}
