// #249: HrD implements IHr again with its own V, which hides HrB.V. HrB.ReadV still reads HrB.V (C# binds it), while a
// read through the interface runs HrD.V. The analyzer read V by name on the receiver's type.
// @expect: rejected
// @witness: Corpus.Types.HiddenReimplementation.ReadV()
using Verifiable.Contracts;

namespace Corpus.Types;

public interface IHr
{
    int V { get; }
}

[Verifiable]
public record HrB(int X) : IHr
{
    public int V => 1;
    public int ReadV() => V;
}

[Verifiable]
public sealed record HrD(int X) : HrB(X), IHr
{
    public new int V => 2;
}

[Verifiable]
public static class HiddenReimplementation
{
    public static bool ReadV()
    {
        Spec.Ensures<bool>(r => r, "Wrong: ReadV reads HrB.V, which is 1.");
        return new HrD(0).ReadV() == 2;
    }
}
