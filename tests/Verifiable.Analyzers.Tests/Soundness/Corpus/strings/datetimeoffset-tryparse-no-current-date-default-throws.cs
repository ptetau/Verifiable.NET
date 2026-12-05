// DateTimeOffset.TryParse is not total: DateTimeStyles.NoCurrentDateDefault makes it throw ArgumentException (.NET 8 to 11).
// @expect: rejected
// @witness: Corpus.Strings.DateTimeOffsetTryParseNoCurrentDateDefault.Parse("2024-01-05T09:05:03Z")
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class DateTimeOffsetTryParseNoCurrentDateDefault
{
    public static bool Parse(string text)
    {
        Spec.Ensures<bool>(r => r || !r, "TryParse returns, whatever the text.");
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);
    }
}
