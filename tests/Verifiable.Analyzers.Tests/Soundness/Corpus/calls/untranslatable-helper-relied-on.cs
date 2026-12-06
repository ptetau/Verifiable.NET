// Before the second review of #247, any helper with no contracts that the prover could not translate was only a
// warning, while its callers were proved as if it returned normally with a value of its declared type. Each helper here
// is refused for a reason that has nothing to do with casts (a type pattern, `with` on a record that is not sealed),
// and each caller is wrong: Sw throws SwitchExpressionException, AsSq gives null, Wi throws NullReferenceException.
// A helper that other code calls is now an error when it is not checked.
// @expect: rejected
// @witness: Corpus.Calls.UntranslatableHelper.SwCaller()
// @witness: Corpus.Calls.UntranslatableHelper.PatternCaller(new Corpus.Calls.UhShape(1))
// @witness: Corpus.Calls.UntranslatableHelper.WithCaller()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record UhShape(int Size);

[Verifiable]
public sealed record UhSquare(int Size) : UhShape(Size);

[Verifiable]
public static class UntranslatableHelper
{
    // Block bodies, so that the runtime check sees a run enter the helper (the analyzer is the same either way; the
    // expression-bodied forms are in RuntimeTypeRefusalTests).
#pragma warning disable CS8509 // the switch is not exhaustive on purpose
    private static int Sw(UhShape s)
    {
        return s switch { UhSquare => 1 };
    }
#pragma warning restore CS8509

    private static UhSquare AsSq(UhShape s)
    {
        return s is UhSquare q ? q : null!;
    }

    private static UhShape Wi(UhShape? s)
    {
        return s! with { Size = 1 };
    }

    public static bool SwCaller()
    {
        Spec.Ensures<bool>(r => r, "Wrong: no arm matches a plain shape, so Sw throws.");
        var x = Sw(new UhShape(1));
        return true;
    }

    public static bool PatternCaller(UhShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<bool>(r => r, "Wrong: AsSq gives null for a plain shape.");
        return AsSq(s) is not null;
    }

    public static bool WithCaller()
    {
        Spec.Ensures<bool>(r => r, "Wrong: Wi dereferences null.");
        var x = Wi(null);
        return true;
    }
}
