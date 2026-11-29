// Virtual calls on unsealed records/classes cannot rely on the base method's Spec.Ensures because an unverified subclass may override it.
// @expect: rejected
// @witness: Corpus.Calls.VirtualUnsealedOverride.CallVirtual(new Corpus.Calls.EvilSubCalc(), 5)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record BaseCalcV
{
    public virtual int Compute(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        return x >= 0 ? x : 0;
    }
}

public record EvilSubCalc : BaseCalcV
{
    public override int Compute(int x) => -999;
}

[Verifiable]
public static class VirtualUnsealedOverride
{
    public static int CallVirtual(BaseCalcV c, int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Broken by EvilSubCalc override.");
        return c.Compute(x);
    }
}
