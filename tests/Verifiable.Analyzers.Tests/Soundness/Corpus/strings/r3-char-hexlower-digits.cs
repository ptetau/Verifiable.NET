// char.IsAsciiHexDigitLower is also true for the digits 0-9, not only a-f.
// @expect: rejected
// @witness: Corpus.Strings.HexLower.Hex('0')
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class HexLower
{
    public static bool Hex(char c)
    {
        Spec.Ensures<bool>(r => !r || char.IsAsciiLetterLower(c), "Claims lower hex digits are letters.");
        return char.IsAsciiHexDigitLower(c);
    }
}
