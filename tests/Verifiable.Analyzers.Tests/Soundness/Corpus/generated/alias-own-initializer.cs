// #332: in a record struct every instance initializer runs in the positional constructor, which the generator declares,
// so the initializer of the alias's own part ran inside new Ratio(0) and Ratio.From(0), which were modelled as the
// generator's template by their meaning and proved. They throw DivideByZeroException.
// @expect: rejected
// @witness: Corpus.Generated.RatioMaker.Make()
// @witness: Corpus.Generated.RatioMaker.MakeFrom()
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("Not negative.")]
public readonly partial record struct Ratio
{
    private readonly int _inverse = 100 / Value;

    public static bool IsValid(int value) => value >= 0;
}

[Verifiable]
public static class RatioMaker
{
    public static int Make()
    {
        Spec.Ensures<int>(r => r == 0, "Zero.");
        return new Ratio(0).Value;
    }

    public static int MakeFrom()
    {
        Spec.Ensures<int>(r => r == 0, "Zero.");
        return Ratio.From(0).Value;
    }
}
