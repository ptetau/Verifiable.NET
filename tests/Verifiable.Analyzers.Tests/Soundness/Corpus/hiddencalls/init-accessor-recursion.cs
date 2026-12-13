// #317: an object initializer runs the property's `init` accessor, a call no one writes, and this accessor calls Make,
// which builds the record again. The call graph read only the accessors of properties that are read, so the cycle
// Make -> init V -> Make went unseen and no Spec.Decreases was asked for. Make(1) never returns (stack overflow). (The
// hand-written accessor is also refused for storing a field; the cycle is reported on its own, see HiddenCallTests.)
// @expect: rejected
// @witness: Corpus.HiddenCalls.IarDemo.Make(1)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public sealed record IarBox
{
    private readonly int _v;

    public int V
    {
        get => _v;
        init => _v = IarDemo.Make(value).V;
    }
}

[Verifiable]
public static class IarDemo
{
    public static IarBox Make(int x)
    {
        Spec.Ensures<IarBox>(r => r.V == 0 || r.V != 0, "Wrong: Make never returns.");
        return new IarBox { V = x };
    }
}
