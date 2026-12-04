// int.TryParse accepts trailing NUL chars: "1\0" parses as 1.
// @expect: rejected
// @witness: Corpus.Strings.ParseNul.Ok("1\0")
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseNul
{
    public static bool Ok(string s)
    {
        Spec.Requires(s != null && s.Contains('\0'), "Has a NUL.");
        Spec.Ensures<bool>(r => !r, "Claims a NUL fails the parse.");
        return int.TryParse(s, CultureInfo.InvariantCulture, out _);
    }
}
