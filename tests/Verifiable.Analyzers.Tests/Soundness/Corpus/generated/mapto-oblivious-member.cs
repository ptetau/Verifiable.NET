// #321: a member declared where nullable annotations are off may hold null; [MapTo] copied it into a [Verifiable] target
// that promises none, and verified code read it as not null. The generator refuses the mapping now (VER203).
// @expect: rejected
// @no-witness: the generator writes no projection for the refused mapping, so nothing here can run it.
using Verifiable.Contracts;

namespace Corpus.Generated;

[Verifiable]
public sealed record ObliviousSquare(int Side);

#nullable disable
[MapTo(typeof(ObliviousTarget))]
public sealed class ObliviousDto
{
    public ObliviousSquare S { get; set; }
}
#nullable restore

[Verifiable]
public sealed record ObliviousTarget(ObliviousSquare S);

[Verifiable]
public static class ObliviousReader
{
    public static int Side(ObliviousTarget t)
    {
        Spec.Ensures<int>(r => r == t.S.Side, "the side");
        return t.S.Side;
    }
}
