// Correct: integer parsing allows only ASCII white space, not U+00A0; and it is exact on constants.
// @expect: proved
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseSpace
{
    public static bool Facts()
    {
        Spec.Ensures<bool>(r => r, "Exact.");
        return !int.TryParse("\u00a01", CultureInfo.InvariantCulture, out var a) && a == 0
            && int.TryParse("\t-42 \r\n", CultureInfo.InvariantCulture, out var b) && b == -42
            && !long.TryParse("9223372036854775808", CultureInfo.InvariantCulture, out var c) && c == 0;
    }
}
