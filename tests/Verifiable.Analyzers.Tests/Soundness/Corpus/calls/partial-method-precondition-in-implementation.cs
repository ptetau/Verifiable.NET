// #252: a call binds to a partial method's defining declaration, which has no body; the precondition is in the
// implementing one. It was not checked at the call, so Div(0) was proved, and it divides by zero.
// @expect: rejected
// @witness: Corpus.Calls.PartialMethodRequires.Caller()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static partial class PartialMethodRequires
{
    public static partial int Div(int x);

    public static int Caller()
    {
        Spec.Ensures<int>(r => r >= 0, "t");
        return Div(0) * 0;
    }
}

public static partial class PartialMethodRequires
{
    public static partial int Div(int x)
    {
        Spec.Requires(x > 0, "A positive divisor.");
        return 10 / x;
    }
}
