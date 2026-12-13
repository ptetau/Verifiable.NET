// #347 (review of #351): a constructor that uses `this` the usual way still proves. It stores the object's fields, reads
// them back through `this` once they are stored, runs a loop, and chains to another constructor; it never hands the
// unfinished object to other code. (A caller is not followed into these constructors, which do more than store their
// parameters, so the entry has none.)
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtpSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record CtpHolder
{
    public CtpSquare S { get; }

    public int N { get; }

    public CtpHolder(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "A few passes.");
        Spec.Ensures(N == 14, "Two squares' worth.");
        var k = n;
        var r = 7;
        while (k > 0)
        {
            Spec.Decreases(k, "k counts down.");
            Spec.LoopInvariant(r == 7, "Every square has seven.");
            r = new CtpSquare(k).Seven();
            k--;
        }

        this.S = new CtpSquare(r);
        N = this.S.Seven() + S.Seven();
    }

    public CtpHolder() : this(2)
    {
    }
}
