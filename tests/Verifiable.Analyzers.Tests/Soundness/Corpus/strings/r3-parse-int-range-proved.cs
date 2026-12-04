// Correct: a parsed byte is at most 255, and a failed parse leaves 0.
// @expect: proved
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseByte
{
    public static int Read(string? s)
    {
        Spec.Ensures<int>(r => r >= -1 && r <= 255, "A byte or -1.");
        if (byte.TryParse(s, CultureInfo.InvariantCulture, out var b)) return b;
        return b == 0 ? -1 : -2;
    }
}
