// Correct: an ASCII digit minus '0' is its value, 0..9.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AsciiDigitValue
{
    public static int Value(char c)
    {
        Spec.Ensures<int>(r => r >= -1 && r <= 9, "A digit value or -1.");
        return char.IsAsciiDigit(c) ? c - '0' : -1;
    }
}
