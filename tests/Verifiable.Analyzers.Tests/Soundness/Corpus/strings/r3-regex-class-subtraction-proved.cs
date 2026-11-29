// Correct: character class subtraction, as .NET evaluates it (the subtraction applies after a negation).
// @expect: proved
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SubtractionOk
{
    public static bool VowelIsNotAConsonant(string s)
    {
        Spec.Requires(s == "e", "A vowel.");
        Spec.Ensures<bool>(r => r == false, "A vowel is subtracted from a-z.");
        return Regex.IsMatch(s, "^[a-z-[aeiou]]\\z");
    }

    public static bool ConsonantMatches(string s)
    {
        Spec.Requires(s == "b", "A consonant.");
        Spec.Ensures<bool>(r => r == true, "b stays in a-z minus the vowels.");
        return Regex.IsMatch(s, "^[a-z-[aeiou]]\\z");
    }

    public static bool NotAVowelOrLetter(string s)
    {
        Spec.Requires(s == "5", "A digit.");
        Spec.Ensures<bool>(r => r == true, "A negated class minus a subtraction still matches a digit.");
        return Regex.IsMatch(s, "^[^a-z-[aeiou]]\\z");
    }

    public static bool EmptyClass(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == false, "A minus A matches nothing.");
        return Regex.IsMatch(s, "^[A-[A]]\\z");
    }
}
