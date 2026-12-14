// #348: == on an alias over double was modelled as IEEE ==, where NaN equals nothing. The alias's == is the compiler's
// record ==, whose Equals compares Value with EqualityComparer<double>.Default: NaN equals NaN, so a == a is true here.
// @expect: rejected
// @witness: Corpus.Generated.NanAliasUse.Div(Corpus.Generated.NanAliasFactory.Nan())
// @witness: Corpus.Generated.NanAliasUse.DivFloat(Corpus.Generated.NanAliasFactory.NanFloat())
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<double>("Any number, NaN too.")]
public readonly partial record struct Reading
{
    public static bool IsValid(double value) => true;
}

[TypeAlias<float>("Any number, NaN too.")]
public readonly partial record struct ReadingF
{
    public static bool IsValid(float value) => true;
}

public static class NanAliasFactory
{
    public static Reading Nan() => new(double.NaN);

    public static ReadingF NanFloat() => new(float.NaN);
}

[Verifiable]
public static class NanAliasUse
{
    public static int Div(Reading a)
    {
        Spec.Requires(double.IsNaN(a.Value), "A NaN reading.");
        var zero = 0;
        if (a == a)
        {
            return 1 / zero;
        }

        return 1;
    }

    public static int DivFloat(ReadingF a)
    {
        Spec.Requires(float.IsNaN(a.Value), "A NaN reading.");
        var zero = 0;
        if (a != a)
        {
            return 1;
        }

        return 1 / zero;
    }
}
