// #249 B: NonVirt is VMid's, so the Q it reads is VMid.Q (C# binds it statically), even on a VLeaf whose own Q hides it.
// The analyzer looked Q up by name on the receiver's type, read VLeaf.Q = 100 and proved a claim that is false.
// @expect: rejected
// @witness: Corpus.Types.HiddenNonVirt.NonVirtDirect()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HnvBase(int X)
{
    public virtual int Get() => 0;
}

[Verifiable]
public record HnvMid(int X) : HnvBase(X)
{
    public int Q => X;
    public int NonVirt() => Q;
    public override int Get() => Q;
}

[Verifiable]
public sealed record HnvLeaf(int X) : HnvMid(X)
{
    public new int Q => 100;
}

[Verifiable]
public static class HiddenNonVirt
{
    public static bool NonVirtDirect()
    {
        Spec.Ensures<bool>(r => r, "Wrong: NonVirt reads HnvMid.Q, which is X = 1.");
        var l = new HnvLeaf(1);
        return l.NonVirt() == 100;
    }
}
