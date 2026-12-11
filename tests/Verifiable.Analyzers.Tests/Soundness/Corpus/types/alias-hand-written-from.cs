// #305: the prover models a type alias's generated `From(value)` as the alias of that value, without its body. It took any
// one-argument static `From` of a [TypeAlias] type for the generator's, so a `From(long)` the project wrote was proved to
// give the alias of its argument, whatever its body does. Only the generator's `From(underlying)` is modelled now; one
// the project writes is lowered as the code it is.
// @expect: rejected
// @witness: Corpus.Types.AhfApp.FromLong()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("A quantity is positive.")]
public readonly partial record struct AhfQty
{
    public static bool IsValid(int value) => value > 0;

    public static AhfQty From(long v) => new AhfQty(1);
}

[Verifiable]
public static class AhfApp
{
    public static int FromLong()
    {
        Spec.Ensures<int>(r => r == 5, "Wrong: this From gives 1.");
        return AhfQty.From(5L).Value;
    }

    public static int FromInt()
    {
        Spec.Ensures<int>(r => r == 5, "The generated From keeps the value.");
        return AhfQty.From(5).Value;
    }
}
