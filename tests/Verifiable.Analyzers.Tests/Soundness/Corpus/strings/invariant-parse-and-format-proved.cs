// Culture-invariant parsing sets default values on failure, and invariant formatting produces expected fixed lengths.
// @expect: proved
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InvariantParseAndFormatProved
{
    public static bool Check(string? raw, decimal amount, DateOnly day, Guid id)
    {
        Spec.Ensures<bool>(r => r, "Invariant parse defaults and fixed formatting lengths hold.");
        var parsedOk = decimal.TryParse(raw, CultureInfo.InvariantCulture, out var parsed) || parsed == 0m;
        var guidOk = Guid.TryParseExact("00000000-0000-0000-0000-000000000001", "D", out var g) && g != Guid.Empty;
        var lenOk = amount.ToString("F2", CultureInfo.InvariantCulture).Length >= 4
            && day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Length == 10
            && id.ToString("N").Length == 32;
        return parsedOk && guidOk && lenOk;
    }
}
