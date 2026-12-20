namespace Verifiable.Architecture.Tests;

/// <summary>The detector of <see cref="SmtTextTests"/>: counts the two kinds of hand-written SMT text in one C# source. The definitions are in the comment of that class.</summary>
internal static class SmtText
{
    internal const string Interpolated = "Interpolated";

    internal const string TextRead = "TextRead";

    private static readonly string[] ReadMethods = ["Contains", "StartsWith", "EndsWith", "IndexOf", "LastIndexOf"];

    /// <summary>The kinds found in <paramref name="source"/> with their counts. A kind with no site is not listed.</summary>
    internal static IReadOnlyList<(string Kind, int Count)> Count(string source)
    {
        var scanned = CodeScanner.ScanWithLiterals(source);
        var interpolated = scanned.Literals.Count(l => l.Interpolated && HasSExpression(l.Text));
        var reads = CountTextReads(scanned);
        var result = new List<(string Kind, int Count)>();
        if (interpolated > 0)
        {
            result.Add((Interpolated, interpolated));
        }

        if (reads > 0)
        {
            result.Add((TextRead, reads));
        }

        return result;
    }

    /// <summary>
    /// Whether <paramref name="text"/> has a <c>(</c> followed by a head and a blank. The head is one or more of letters, digits, the SMT symbol characters and
    /// holes, and does not start with a digit.
    /// </summary>
    private static bool HasSExpression(string text)
    {
        for (var open = IndexFrom(text, '(', 0); open >= 0; open = IndexFrom(text, '(', open + 1))
        {
            var end = open + 1;
            while (end < text.Length && IsHeadChar(text[end]))
            {
                end++;
            }

            var startsWithDigit = open + 1 < text.Length && char.IsDigit(text[open + 1]);
            if (end > open + 1 && end < text.Length && char.IsWhiteSpace(text[end]) && !startsWithDigit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The index of <paramref name="c"/> at or after <paramref name="from"/>, or -1.</summary>
    private static int IndexFrom(string s, char c, int from)
    {
        var found = from >= s.Length ? -1 : s.AsSpan(from).IndexOf(c);
        return found < 0 ? -1 : from + found;
    }

    private static bool IsHeadChar(char c) =>
        char.IsLetterOrDigit(c) || c == CodeScanner.HoleMark || "_=<>+*/!.-#:".Contains(c, StringComparison.Ordinal);

    private static int CountTextReads(CodeScanner.Scanned scanned)
    {
        var code = scanned.Code;
        var count = 0;
        for (var dot = IndexFrom(code, '.', 0); dot >= 0; dot = IndexFrom(code, '.', dot + 1))
        {
            if (IsTextRead(scanned, dot))
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsTextRead(CodeScanner.Scanned scanned, int dot)
    {
        var code = scanned.Code;
        var name = IdentifierAt(code, SkipForward(code, dot + 1), out var afterName);
        if (!ReadMethods.Contains(name, StringComparer.Ordinal))
        {
            return false;
        }

        var open = SkipForward(code, afterName);
        if (open >= code.Length || code[open] != '(')
        {
            return false;
        }

        return ReceiverEndsInTerm(code, dot) || FirstArgumentIsSmtLiteral(scanned, SkipForward(code, open + 1));
    }

    private static bool ReceiverEndsInTerm(string code, int dot)
    {
        var i = dot - 1;
        while (i >= 0 && (char.IsWhiteSpace(code[i]) || code[i] is '?' or '!'))
        {
            i--;
        }

        var end = i;
        while (i >= 0 && IsIdentifierPart(code[i]))
        {
            i--;
        }

        return end > i && code.AsSpan(i + 1, end - i).EndsWith("term", StringComparison.OrdinalIgnoreCase);
    }

    private static bool FirstArgumentIsSmtLiteral(CodeScanner.Scanned scanned, int at)
    {
        var code = scanned.Code;
        while (at < code.Length && code[at] is '$' or '@')
        {
            at++;
        }

        if (at >= code.Length || code[at] != CodeScanner.MarkOpen)
        {
            return false;
        }

        var close = code.IndexOf(CodeScanner.MarkClose, at);
        var slot = int.Parse(code.AsSpan(at + 1, close - at - 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
        return scanned.Literals[slot].Text.AsSpan().IndexOfAny('(', ')', '#') >= 0;
    }

    private static int SkipForward(string code, int from)
    {
        var i = from;
        while (i < code.Length && char.IsWhiteSpace(code[i]))
        {
            i++;
        }

        return i;
    }

    private static string IdentifierAt(string code, int from, out int end)
    {
        end = from;
        while (end < code.Length && IsIdentifierPart(code[end]))
        {
            end++;
        }

        return code[from..end];
    }

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
