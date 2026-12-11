// Wrong: s + s can be past the longest .NET string (0x3FFFFFDF chars) and throws OutOfMemoryException (#272). It is an
// operand of a user operator +, which checks nothing of its argument, so the inner + must be checked itself (review of #281).
// @expect: rejected
// @no-witness: the input must be a string of 0x20000000 chars (1 GB), and s + s then needs 2 GB, too much for every test run. The heavy BCL witness of string.Concat(string, string) shows the same throw.
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public sealed record UserPlusTag(int V)
{
    public static string operator +(string a, UserPlusTag t) => "x";
}

[Verifiable]
public static class ConcatInsideUserOperator
{
    public static string Tag(string s, UserPlusTag t)
    {
        Spec.Requires(s != null && t != null, "Real inputs.");
        return (s + s) + t;
    }
}
