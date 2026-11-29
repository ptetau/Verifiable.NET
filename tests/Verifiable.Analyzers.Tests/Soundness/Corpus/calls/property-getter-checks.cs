// Reading unverified side-effecting/throwing properties, ambient properties, or [Verifiable] properties violating Spec.Requires must be rejected.
// @expect: rejected
// @witness: Corpus.Calls.PropertyGetterChecks.ReadThrowingExternalProp()
// @witness: Corpus.Calls.PropertyGetterChecks.ReadEvilInstanceProp(default)
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Calls;

public static class EvilPropHost
{
    public static int ThrowingProp => throw new InvalidOperationException("BOOM");
}

public readonly struct EvilPropStruct
{
    public int Boom => throw new InvalidOperationException("BOOM");
}

[Verifiable]
public readonly record struct CheckedPropBox(int X)
{
    public int CheckedDiv
    {
        get
        {
            Spec.Requires(X > 0, "X must be positive.");
            return 100 / X;
        }
    }
}

[Verifiable]
public static class PropertyGetterChecks
{
    public static int ReadThrowingExternalProp()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Throws.");
        return EvilPropHost.ThrowingProp;
    }

    public static int ReadEvilInstanceProp(EvilPropStruct e)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Throws.");
        return e.Boom;
    }

    public static int CallPropViolatingReq()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Violates Spec.Requires.");
        var b = new CheckedPropBox(0);
        return b.CheckedDiv;
    }

    public static CultureInfo ReadAmbientCulture()
    {
        Spec.Ensures<CultureInfo>(r => true, "Ambient culture.");
        return CultureInfo.CurrentCulture;
    }
}
