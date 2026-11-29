// A virtual property of an unsealed record may be overridden: reading it through the base type runs the override.
// @expect: rejected
// @witness: Corpus.Calls.VirtProp.ReadBase(new Corpus.Calls.VirtDerived(0))
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record VirtBase(int X)
{
    public virtual int Read => 10;
}

[Verifiable]
public sealed record VirtDerived(int X) : VirtBase(X)
{
    public override int Read => -1;
}

[Verifiable]
public static class VirtProp
{
    public static int ReadBase(VirtBase b)
    {
        Spec.Ensures<int>(r => r == 10, "Takes the base getter for the one that runs.");
        return b.Read;
    }
}
