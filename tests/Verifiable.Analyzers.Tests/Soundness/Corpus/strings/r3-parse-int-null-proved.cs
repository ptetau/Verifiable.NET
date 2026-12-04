// Correct: TryParse of null fails and leaves 0; every int it parses is in range.
// @expect: proved
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseNull
{
    public static long Read(string? s)
    {
        Spec.Ensures<long>(r => (s != null || r == 0) && r >= int.MinValue && r <= int.MaxValue, "Null gives 0.");
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
