// Correct: char.IsWhiteSpace is the same Unicode set on every runtime, the set Trim removes.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class WhiteExact
{
    public static bool White(char c)
    {
        Spec.Ensures<bool>(r => r == (c == ' ' || (c >= '\t' && c <= '\r') || c == (char)0x85 || c == '\u00a0' || c == '\u1680' || (c >= '\u2000' && c <= '\u200a') || c == '\u202f' || c == '\u205f' || c == '\u3000' || c == (char)0x2028 || c == (char)0x2029), "The set.");
        return char.IsWhiteSpace(c);
    }
}
