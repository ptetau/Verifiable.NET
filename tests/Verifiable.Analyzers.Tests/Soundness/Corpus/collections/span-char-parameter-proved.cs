// A correct program: a ReadOnlySpan<char> parameter is a string that is never null, so it works with the string members and Regex.IsMatch (it was a sort mismatch).
// @expect: proved
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanCharParameterProved
{
    public static bool IsAs(ReadOnlySpan<char> s)
    {
        return Regex.IsMatch(s, "^a+$");
    }

    public static int Size(ReadOnlySpan<char> s)
    {
        Spec.Ensures(Spec.Result<int>() == s.Length, "The length of the span.");
        return s.Length;
    }

    public static char Second(ReadOnlySpan<char> s)
    {
        Spec.Requires(s.Length >= 2, "Two chars.");
        Spec.Ensures(Spec.Result<char>() == s[1], "The second char.");
        return s[1];
    }

    public static bool Trimmed(string? text)
    {
        Spec.Requires(text != null && text.Length >= 3, "Three chars.");
        Spec.Ensures<bool>(r => r, "The span from 1 is one char shorter than the string, as the callee's contract says.");
        return Size(text.AsSpan(1)) == text.Length - 1;
    }

    public static bool Matches(string? text)
    {
        Spec.Requires(text != null, "A string.");
        Spec.Ensures<bool>(r => r == Regex.IsMatch(text, "^a+$"), "The span overload agrees with the string one.");
        return IsAs(text);
    }
}
