// A correct program: on a sealed record the property cannot be overridden, so its body is the one that runs.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public abstract record VsBase(int X)
{
    public virtual int Read => 10;
}

[Verifiable]
public sealed record VsLeaf(int X) : VsBase(X)
{
    public override int Read => X > 0 ? X : 0;
}

[Verifiable]
public static class VirtSealedProp
{
    public static int ReadLeaf(VsLeaf b)
    {
        Spec.Ensures<int>(r => r == (b.X > 0 ? b.X : 0), "The leaf's own getter.");
        return b.Read;
    }
}
