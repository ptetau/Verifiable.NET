// #271: a read of an indexer dropped its arguments. A contract that read one was refused, but the arguments of an indexer
// with two parameters were not even lowered, so a null for its non-nullable parameter (Null) and a division by zero in an
// argument (Divide) were proved; both throw. The arguments are now bound to the getter's parameters like a method's, with
// their own checks, and a wrong claim about what the indexer's contract says (Plus) is refuted.
// @expect: rejected
// @witness: Corpus.Calls.IxApp.Null(0)
// @witness: Corpus.Calls.IxApp.Divide(0)
// @witness: Corpus.Calls.IxApp.Plus(1)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record IxSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record IxBoard(int N)
{
    public int this[IxSquare s]
    {
        get
        {
            Spec.Ensures<int>(r => r == s.Size, "The size of the square.");
            return s.Size;
        }
    }

    public int this[IxSquare a, long j]
    {
        get
        {
            Spec.Ensures<int>(r => r == 7, "Every square has seven.");
            return a.Seven();
        }
    }
}

[Verifiable]
public static class IxApp
{
    public static int Null(int n)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for n <= 0.");
        IxSquare? q = n > 0 ? new IxSquare(n) : null;
        return new IxBoard(1)[q!, 1L];
    }

    public static int Divide(int x)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: 10 / x throws for x == 0.");
        return new IxBoard(1)[new IxSquare(1), 10L / x];
    }

    public static int Plus(int n)
    {
        Spec.Requires(n > 0 && n < 1000, "A small size.");
        Spec.Ensures<int>(r => r == n + 1, "Wrong: the indexer gives the size itself.");
        return new IxBoard(1)[new IxSquare(n)];
    }
}
