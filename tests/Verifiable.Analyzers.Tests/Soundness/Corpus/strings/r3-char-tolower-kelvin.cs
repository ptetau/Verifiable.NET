// char.ToLowerInvariant maps the Kelvin sign U+212A to the ASCII 'k'.
// @expect: rejected
// @witness: Corpus.Strings.LowerKelvin.Lower('\u212A')
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LowerKelvin
{
    public static char Lower(char c)
    {
        Spec.Requires(c >= 128, "Not ASCII.");
        Spec.Ensures<char>(r => r >= 128, "Claims the result is not ASCII either.");
        return char.ToLowerInvariant(c);
    }
}
