// #251 review: a class's primary constructor also runs the base constructor with the arguments of `: PcbaB(5)`, which
// stores them in the base's captured parameter. The projection of the primary constructor ignored the base call, so
// the base's state was taken as its default and `new PcbaD(1).GetB() == 0` was proved; GetB returns 5.
// @expect: rejected
// @witness: Corpus.Types.PcbaUse.Zero()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public class PcbaB(int x)
{
    public int GetB() => x;
}

[Verifiable]
public sealed class PcbaD(int x) : PcbaB(5)
{
    public int GetD() => x;
}

[Verifiable]
public static class PcbaUse
{
    public static bool Zero()
    {
        Spec.Ensures<bool>(r => r, "the base's captured x is 0");
        return new PcbaD(1).GetB() == 0;
    }
}
