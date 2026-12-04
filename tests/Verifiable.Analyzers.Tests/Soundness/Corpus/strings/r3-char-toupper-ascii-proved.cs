// Correct: ToUpperInvariant maps each ASCII lower letter to its capital and leaves other ASCII alone.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class UpperAscii
{
    public static char Up(char c)
    {
        Spec.Requires(c < 128, "ASCII.");
        Spec.Ensures<char>(r => r == (c >= 'a' && c <= 'z' ? (char)(c - 32) : c), "The ASCII rule.");
        return char.ToUpperInvariant(c);
    }
}
