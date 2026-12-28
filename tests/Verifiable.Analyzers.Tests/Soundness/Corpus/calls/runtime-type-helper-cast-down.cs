// A helper with no contracts whose cast down is refused used to be only a warning, and its callers were proved as if
// the helper returned normally with a non-null Square: `Down(new RtShape(1))` throws InvalidCastException and
// `AsSq(new RtShape(1))` is null. The helper is now an error (second review of #247).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.RuntimeTypeHelper.Caller()
// @witness: Corpus.Calls.RuntimeTypeHelper.UseDown(new Corpus.Calls.RtShape(1))
// @witness: Corpus.Calls.RuntimeTypeHelper.CallerTrue()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record RtShape(int Size);

[Verifiable]
public sealed record RtSquare(int Size) : RtShape(Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class RuntimeTypeHelper
{
    // Block bodies, so that the runtime check sees a run enter the helper (the analyzer is the same either way; the
    // expression-bodied forms are in RuntimeTypeRefusalTests).
    private static RtSquare AsSq(object o)
    {
        return (o as RtSquare)!;
    }

    private static RtSquare Down(object o)
    {
        return (RtSquare)o;
    }

    public static bool NeverNull(RtShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<bool>(r => r, "Wrong: 'as' gives null for a plain shape.");
        return AsSq(s) is not null;
    }

    public static bool Caller()
    {
        Spec.Ensures<bool>(r => r, "Wrong: NeverNull is false for a plain shape.");
        return NeverNull(new RtShape(1));
    }

    public static int UseDown(RtShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == 7, "Wrong: the cast in Down throws for a plain shape.");
        return Down(s).Seven();
    }

    public static bool CallerTrue()
    {
        Spec.Ensures<bool>(r => r, "Wrong: Down throws, so this never returns.");
        Down(new RtShape(1));
        return true;
    }
}
