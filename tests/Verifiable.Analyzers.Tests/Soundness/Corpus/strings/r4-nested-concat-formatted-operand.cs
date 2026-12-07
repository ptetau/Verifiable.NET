// Wrong: s + b formats b with its ToString, which returns another string, so s + b can be past the longest .NET string
// (0x3FFFFFDF chars) and throws OutOfMemoryException (#272). The + "" outside it used to hide that: the inner + was left to
// the outer one, whose check saw the inner result's length as 0 past the limit (review of #281).
// @expect: rejected
// @no-witness: the inputs must be strings of 0x40000000 chars in total (2 GB), too much for every test run. The #281 review ran this outside the suite (s and b.S of 0x20000000 chars each): it throws OutOfMemoryException.
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public sealed record NestedConcatBox(string S)
{
    public override string ToString() => S;
}

[Verifiable]
public static class NestedConcatFormatted
{
    public static string Wrap(string s, NestedConcatBox b)
    {
        Spec.Requires(s != null && b != null, "Real inputs.");
        return s + b + "";
    }
}
