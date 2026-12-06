// #251 review (already on main): an extension method of a C# 14 extension block reads the block's receiver parameter
// `s`. Inlined, that parameter had no value and became the constant of the caller's parameter `s`, so
// `other.Get() == s.X` was proved. Reading the receiver parameter of an extension block is now refused.
// @expect: rejected
// @witness: Corpus.Calls.ExtMethodUse.M(new Corpus.Calls.ExtMethodS(1))
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly record struct ExtMethodS(int X);

[Verifiable]
public static class ExtMethodExt
{
    extension(ExtMethodS s)
    {
        public int Get() => s.X;
    }
}

[Verifiable]
public static class ExtMethodUse
{
    public static bool M(ExtMethodS s)
    {
        Spec.Ensures<bool>(r => r, "other.Get() is other's X, not s's");
        var other = new ExtMethodS(3);
        return other.Get() == s.X;
    }
}
