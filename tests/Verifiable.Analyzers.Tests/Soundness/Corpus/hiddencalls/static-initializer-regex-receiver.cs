// #350 (review of #352): IsMatch on a static readonly Regex field reads the field's pattern from its declaration, without
// lowering the read, so the static initialization of RxHolder, whose other initializer divides by zero, was never
// checked. F("a") throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.RxDemo.F("a")
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class RxHolder
{
    public static readonly int Z = 0;
    public static readonly int K = 10 / Z;
    public static readonly Regex Re = new Regex("^a\\z");
}

[Verifiable]
public static class RxDemo
{
    public static bool F(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s == "a"), "matches a");
        return RxHolder.Re.IsMatch(s);
    }
}
