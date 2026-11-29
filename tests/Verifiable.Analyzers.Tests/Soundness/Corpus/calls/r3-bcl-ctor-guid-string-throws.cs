// new Guid(s) throws FormatException unless s is a Guid, so it cannot be proved to return.
// @expect: rejected
// @witness: Corpus.Calls.BclCtorGuidString.Make("not-a-guid")
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorGuidString
{
    public static int Make(string s)
    {
        Spec.Requires(s != null, "Some text.");
        Spec.Ensures<int>(r => r == 0, "Returns zero.");
        var g = new Guid(s);
        return 0;
    }
}
