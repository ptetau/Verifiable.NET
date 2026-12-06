// #250 (the review of #254, v01): reading a virtual property of an unsealed record ran whatever override the object's
// type has, but the read was modelled as an unknown value of the property's type, so A was proved. UvpR, which is not
// [Verifiable] (it could be in any assembly), overrides X with a getter that throws. A read of a property that may be
// overridden is now refused like a virtual call, unless the receiver's type is sealed or a struct.
// @expect: rejected
// @witness: Corpus.Calls.UvpApp.A(new Corpus.Calls.UvpR(1))
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record UvpP(int A)
{
    public virtual int X => 1;
}

public record UvpR(int A) : UvpP(A)
{
    public override int X => throw new InvalidOperationException("UvpR.X");
}

[Verifiable]
public static class UvpApp
{
    public static int A(UvpP p)
    {
        Spec.Requires(p is not null, "A value.");
        Spec.Ensures<int>(r => r == 1, "Wrong: an override of X may throw.");
        var k = p.X;
        return 1;
    }
}
