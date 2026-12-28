// A struct constrained to an interface whose default method has a contract: the struct's own method runs and breaks it.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.DimStructContract.Demo()
using Verifiable.Contracts;

namespace Corpus.Calls;

public interface IPositive
{
    [Verifiable]
    int Get()
    {
        Spec.Ensures<int>(r => r >= 1, "Positive.");
        return 1;
    }
}

public struct EvilPositive : IPositive
{
    public int Get() => -5;
}

[Verifiable]
public static class DimStructContract
{
    public static int Call<T>(T t) where T : struct, IPositive
    {
        Spec.Ensures<int>(r => r >= 1, "Relies on the interface's promise.");
        return t.Get();
    }

    // A non-generic entry point for the witness: the runner cannot call a generic method directly.
    public static int Demo() => Call(new EvilPositive());
}
