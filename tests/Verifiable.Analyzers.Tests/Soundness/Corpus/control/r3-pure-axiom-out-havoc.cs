// A [PureAxiom] callee writes its out and ref arguments, so the caller's variables do not keep their values.
// @expect: rejected
// @witness: Corpus.Control.AxiomOut.Run(0)
// @witness: Corpus.Control.AxiomOut.RunRef(0)
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class AxiomOut
{
    [PureAxiom]
    public static int Split(int value, out int high)
    {
        Spec.Requires(value >= 0 && value <= 100, "Small values.");
        Spec.Ensures<int>(r => r == value % 10, "The low digit.");
        high = value / 10;
        return value % 10;
    }

    [PureAxiom]
    public static int Bump(ref int counter)
    {
        Spec.Ensures<int>(r => r == 0, "Always zero.");
        counter = counter + 1;
        return 0;
    }

    public static int Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<int>(r => r == 5, "high keeps its value.");
        var high = 5;
        _ = Split(42, out high);
        return high;
    }

    public static int RunRef(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<int>(r => r == n, "counter keeps its value.");
        var counter = n;
        _ = Bump(ref counter);
        return counter;
    }
}
