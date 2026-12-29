// What generic code returns in a T was checked against T, which has no rules: default(T) may have made it, so the rule
// of the type argument (Positive's Value > 0) is not assumed of it.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericStoredTypeParameterRules.Use()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly record struct Positive(int Value)
{
    [Invariant("Positive.")]
    public bool IsPositive => Value > 0;
}

public readonly record struct Holder<T>(T Item);

[Verifiable]
public static class GenericStoredTypeParameterRules
{
    public static Holder<T> Blank<T>()
    {
        var h = new Holder<T>(default!);
        return h;
    }

    public static int Use()
    {
        Spec.Ensures<int>(r => r > 0, "Wrong: Blank holds default(Positive), whose Value is 0.");
        return Blank<Positive>().Item.Value;
    }
}
