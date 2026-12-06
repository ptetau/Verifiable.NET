// #266 review: a GetHashCode written by hand is refused for a hashed key even when it is verified. This one is a
// function of the field, but 0.0 and -0.0 are equal doubles that it hashes apart, so Distinct keeps both.
// @expect: rejected
// @witness: Corpus.Calls.HashKeyVerifiedDouble.Dist()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record HkvdK(double D)
{
    public override int GetHashCode() => 1.0 / D > 0.0 ? 1 : 0;
}

[Verifiable]
public static class HashKeyVerifiedDouble
{
    public static int Dist()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the two keys are equal but hash apart, so Distinct keeps both.");
        return ImmutableList<HkvdK>.Empty.Add(new HkvdK(0.0)).Add(new HkvdK(-0.0)).Distinct().Count();
    }
}
