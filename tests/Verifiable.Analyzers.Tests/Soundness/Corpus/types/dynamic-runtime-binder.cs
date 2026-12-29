// `dynamic` hands a conversion to the runtime binder, which the model does not follow: (decimal)(dynamic)1.5m is 1.5,
// `(dynamic)s as RbSquare` is null for a plain shape, and assigning a plain shape to a RbSquare through dynamic throws
// RuntimeBinderException. Each claim below was proved (second review of #247).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.DynamicRuntimeBinder.Dec()
// @witness: Corpus.Types.DynamicRuntimeBinder.AsDyn(new Corpus.Types.RbShape(1))
// @witness: Corpus.Types.DynamicRuntimeBinder.ImplicitDyn(new Corpus.Types.RbShape(1))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record RbShape(int Size);

[Verifiable]
public sealed record RbSquare(int Size) : RbShape(Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class DynamicRuntimeBinder
{
    public static bool Dec()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the binder unboxes 1.5m unchanged.");
        return (decimal)(dynamic)1.5m == 1m;
    }

    public static bool AsDyn(RbShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<bool>(r => !r, "Wrong: 'as' gives null for a plain shape.");
        return (RbShape)(object)((dynamic)s as RbSquare) is null;
    }

    public static int ImplicitDyn(RbShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == 7, "Wrong: the binder throws for a plain shape.");
        RbSquare q = (dynamic)s;
        return q.Seven();
    }
}
