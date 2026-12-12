// Calling a static method first runs the static initialization of its type. SiuHolder is not [Verifiable], and its
// static constructor throws, though SiuHolder.One itself is [Verifiable]: the prover checked the static
// initialization of types of other assemblies only. Go() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SiuDemo.Go()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SiuHolder
{
    private static readonly int Zero;

    // A static constructor runs before the first use of any member (a type without one may defer its field initializers).
    static SiuHolder()
    {
        Zero = SiuUnchecked.Zero();
    }

    [Verifiable]
    public static int One()
    {
        Spec.Ensures<int>(r => r == 1, "One.");
        return 1;
    }
}

public static class SiuUnchecked
{
    public static int Zero() => throw new InvalidOperationException("unchecked");
}

[Verifiable]
public static class SiuDemo
{
    public static int Go()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the static initialization of SiuHolder throws.");
        return SiuHolder.One();
    }
}
