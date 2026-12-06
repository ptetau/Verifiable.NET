// #251 review: an extension property's body reads the extension block's receiver parameter `s`. Inlined, that parameter
// had no value and became the constant of a parameter of the same name, the caller's `s`, so `other.Same == s.X` was
// proved although `other` is another value. Reading the receiver parameter of an extension block is now refused.
// @expect: rejected
// @witness: Corpus.Calls.ExtPropUse.Capture(new Corpus.Calls.ExtPropS(1))
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly record struct ExtPropS(int X);

[Verifiable]
public static class ExtPropExt
{
    extension(ExtPropS s)
    {
        public int Same => s.X;
    }
}

[Verifiable]
public static class ExtPropUse
{
    public static bool Capture(ExtPropS s)
    {
        Spec.Ensures<bool>(r => r, "other.Same is other's X, not s's");
        var other = new ExtPropS(3);
        return other.Same == s.X;
    }
}
