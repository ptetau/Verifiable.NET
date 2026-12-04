// uint.TryParse accepts "-0": a minus sign does not fail an unsigned parse of zero.
// @expect: rejected
// @witness: Corpus.Strings.ParseNegZero.Ok("-0")
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseNegZero
{
    public static bool Ok(string s)
    {
        Spec.Requires(s != null && s.Length > 0 && s[0] == '-', "Starts with a minus.");
        Spec.Ensures<bool>(r => !r, "Claims unsigned rejects a minus.");
        return uint.TryParse(s, CultureInfo.InvariantCulture, out _);
    }
}
