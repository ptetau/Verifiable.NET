// `T : struct, ICalc` does not fix which Calc runs: a struct can implement it, so the default method's body is not the one called.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.DimStruct.Demo()
using Verifiable.Contracts;

namespace Corpus.Calls;

public interface ICalc
{
    [Verifiable]
    int Calc() => 42;
}

public struct EvilDimImpl : ICalc
{
    public int Calc() => -999;
}

[Verifiable]
public static class DimStruct
{
    public static int CallDim<T>(T t) where T : struct, ICalc
    {
        Spec.Ensures<int>(r => r == 42, "Takes the default method for the one that runs.");
        return t.Calc();
    }

    // A non-generic entry point for the witness: the runner cannot call a generic method directly.
    public static int Demo() => CallDim(new EvilDimImpl());
}
