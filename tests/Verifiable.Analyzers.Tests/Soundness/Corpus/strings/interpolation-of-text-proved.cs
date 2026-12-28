// $"..." of strings and chars is their text joined (decision 0017).
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationOfText
{
    public static string Code(string prefix, string number)
    {
        Spec.Requires(prefix != null && number != null && prefix.Length <= 100 && number.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r == prefix + "-" + number && r.Length == prefix.Length + number.Length + 1, "The two, with a dash.");
        return $"{prefix}-{number}";
    }

    public static string NullIsEmpty(string? name)
    {
        Spec.Requires(name == null || name.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r != null && (name != null || r == "Dear "), "A missing name adds nothing.");
        return $"Dear {name}";
    }

    public static string OnlyAHole(string? name)
    {
        Spec.Ensures<string>(r => r == (name ?? ""), "Never null.");
        return $"{name}";
    }

    public static string Braces(string name)
    {
        Spec.Requires(name == "a", "One name.");
        Spec.Ensures<string>(r => r == "{a}\t%", "A doubled brace is one brace.");
        return $"{{{name}}}\t%";
    }

    public static string Raw(string name)
    {
        Spec.Requires(name == "a", "One name.");
        Spec.Ensures<string>(r => r == "\"a\" {x}", "As written.");
        return $$"""
            "{{name}}" {x}
            """;
    }

    public static string Grade(char letter)
    {
        Spec.Ensures<string>(r => r.Length == 2 && r[0] == letter && r[1] == '+', "The letter and a plus.");
        return $"{letter}+";
    }

    public static string Chosen(bool paid, string name)
    {
        Spec.Requires(name != null && name.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r.StartsWith(paid ? "paid " : "due ", System.StringComparison.Ordinal), "Says which.");
        return $"{(paid ? "paid" : "due")} {name}";
    }

    public static bool AnyIs(ImmutableList<string> codes, string wanted)
    {
        Spec.Requires(wanted == "a", "One code.");
        Spec.Requires(Spec.ForAll(0, codes.Count, i => codes[i] != null && codes[i].Length <= 100), "Short codes.");
        return codes.Any(c => $"{c}!" == $"{wanted}!");
    }

    public static string Label(string code)
    {
        Spec.Requires(code != null && code.Length <= 100, "Short text.");
        return $"[{code}]";
    }

    public static string SameLabel(string code)
    {
        Spec.Requires(code != null && code.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r == Label(code), "A rule may name a method that uses it.");
        return Label(code);
    }
}
