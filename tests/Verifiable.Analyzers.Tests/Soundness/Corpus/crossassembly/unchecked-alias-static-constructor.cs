// #318 / #338: a [TypeAlias] struct of an assembly built without Verifiable has a static constructor that throws; the
// record struct's `==` runs it first. Pinned by ConstrainedStructTrustTests. (`alias-static-constructor.cs` in
// generated/ is the same bug inside one compilation.)
// @expect: rejected
// @library: Third unchecked
// @witness: Corpus.CrossAssembly.StaticInitEquality.Same(default(T.Boom), default(T.Boom))
using T;
using Verifiable.Contracts;

namespace Corpus.CrossAssembly;

[Verifiable]
public static class StaticInitEquality
{
    public static bool Same(Boom a, Boom b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return a == b;
    }
}

// ---- Third.cs ----
using Verifiable.Contracts;

namespace T;

[TypeAlias<int>("anything")]
public readonly record struct Boom(int Value)
{
    static Boom() { throw new System.InvalidOperationException("static initialization"); }
}
