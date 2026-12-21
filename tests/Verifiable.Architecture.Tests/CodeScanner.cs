using System.Text;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// A small C# reader for the source-scan architecture tests (<c>TrustClassifierTests</c>, <c>SmtTextTests</c>). It is not a parser: it walks the
/// characters once and knows comments, preprocessor lines, char literals, and every kind of string literal (plain, verbatim, interpolated, raw
/// with any number of quotes, and multi-dollar raw), including the holes of an interpolated string. Code inside a hole is kept as code.
/// </summary>
internal static class CodeScanner
{
    /// <summary>Stands for one interpolation hole in the text of a literal (see <see cref="StringLiteral.Text"/>).</summary>
    internal const char HoleMark = '\u0001';

    /// <summary>Opens a literal marker in the code of <see cref="ScanWithLiterals"/>: <c>\u0002 index \u0003</c>.</summary>
    internal const char MarkOpen = '\u0002';

    internal const char MarkClose = '\u0003';

    /// <summary>One string literal. <see cref="Text"/> is its content as written (escapes not decoded), each interpolation hole replaced by <see cref="HoleMark"/>.</summary>
    internal sealed record StringLiteral(bool Interpolated, string Text);

    internal sealed record Scanned(string Code, IReadOnlyList<StringLiteral> Literals);

    private sealed class Sink(bool mark)
    {
        private readonly StringBuilder _code = new();

        public List<StringLiteral> Literals { get; } = [];

        public int Length => _code.Length;

        public char this[int index] => _code[index];

        public void Append(char c) => _code.Append(c);

        public int OpenLiteral()
        {
            var slot = Literals.Count;
            Literals.Add(new StringLiteral(Interpolated: false, Text: string.Empty));
            if (mark)
            {
                _code.Append(MarkOpen).Append(slot).Append(MarkClose);
            }
            else
            {
                _code.Append(' ');
            }

            return slot;
        }

        public void CloseLiteral(int slot, bool interpolated, string text) => Literals[slot] = new StringLiteral(interpolated, text);

        public override string ToString() => _code.ToString();
    }

    /// <summary>
    /// <paramref name="source"/> with each comment and each string or char literal replaced by one space. Whitespace stays,
    /// so <c>return IsProved(x)</c> keeps its word break. The code inside an interpolation hole stays.
    /// </summary>
    internal static string CodeOnly(string source) => Scan(source, markLiterals: false).Code;

    /// <summary>
    /// The same scan, but each string literal leaves a marker <c>\u0002 index \u0003</c> in the code (in place of the space) and the
    /// literal is returned in <see cref="Scanned.Literals"/>, so a reader can look at the text of the literal that sits at a given spot.
    /// </summary>
    internal static Scanned ScanWithLiterals(string source) => Scan(source, markLiterals: true);

    private static Scanned Scan(string source, bool markLiterals)
    {
        var code = new Sink(markLiterals);
        var i = 0;
        while (i < source.Length)
        {
            i = Step(source, i, code);
        }

        return new Scanned(code.ToString(), code.Literals);
    }

    private static int Step(string s, int i, Sink code)
    {
        var c = s[i];
        var next = i + 1 < s.Length ? s[i + 1] : '\0';
        if (c == '/' && next == '/')
        {
            code.Append(' ');
            var end = s.IndexOf('\n', i);
            return end < 0 ? s.Length : end;
        }

        if (c == '/' && next == '*')
        {
            code.Append(' ');
            var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return end < 0 ? s.Length : end + 2;
        }

        if (c == '#' && StartsLine(s, i))
        {
            code.Append(' ');
            var end = s.IndexOf('\n', i);
            return end < 0 ? s.Length : end;
        }

        if (c == '"')
        {
            return StringEnd(s, i, code);
        }

        if (c == '\'')
        {
            code.Append(' ');
            return CharEnd(s, i);
        }

        code.Append(c);
        return i + 1;
    }

    /// <summary>Whether only blanks lie between the start of the line and <paramref name="at"/>, so a <c>#</c> there is a preprocessor directive.</summary>
    private static bool StartsLine(string s, int at)
    {
        var j = at - 1;
        while (j >= 0 && s[j] is ' ' or '\t')
        {
            j--;
        }

        return j < 0 || s[j] == '\n' || s[j] == '\r';
    }

    /// <summary>The index after the char literal that opens at <paramref name="open"/>. A char literal never spans lines, so a stray apostrophe stops at the end of its line.</summary>
    private static int CharEnd(string s, int open)
    {
        var i = open + 1;
        while (i < s.Length && s[i] != '\'' && s[i] != '\n')
        {
            i += s[i] == '\\' ? 2 : 1;
        }

        return i < s.Length && s[i] == '\'' ? i + 1 : Math.Min(i, s.Length);
    }

    private readonly record struct StringKind(bool Verbatim, int Dollars, int Delimiter)
    {
        public bool Raw => Delimiter > 1;
    }

    /// <summary>The index after the string literal that opens at <paramref name="open"/>. Interpolation holes put their code into <paramref name="code"/>.</summary>
    private static int StringEnd(string s, int open, Sink code)
    {
        var quotes = 0;
        while (open + quotes < s.Length && s[open + quotes] == '"')
        {
            quotes++;
        }

        var kind = new StringKind(
            Verbatim: PrefixCount(code, '@') > 0,
            Dollars: PrefixCount(code, '$'),
            Delimiter: quotes >= 3 ? quotes : 1);
        var slot = code.OpenLiteral();
        var text = new StringBuilder();
        var i = open + kind.Delimiter;
        while (i < s.Length && !IsClose(s, i, kind))
        {
            i = Advance(s, i, kind, code, text);
        }

        code.CloseLiteral(slot, kind.Dollars > 0, text.ToString());
        return Math.Min(i + kind.Delimiter, s.Length);
    }

    /// <summary>How many <paramref name="marker"/> characters sit in the run of <c>$</c> and <c>@</c> just before the opening quote.</summary>
    private static int PrefixCount(Sink code, char marker)
    {
        var count = 0;
        for (var i = code.Length - 1; i >= 0 && code[i] is '@' or '$'; i--)
        {
            count += code[i] == marker ? 1 : 0;
        }

        return count;
    }

    private static bool IsClose(string s, int i, StringKind kind)
    {
        if (kind.Raw)
        {
            return string.CompareOrdinal(s, i, new string('"', kind.Delimiter), 0, kind.Delimiter) == 0;
        }

        return s[i] == '"' && !(kind.Verbatim && i + 1 < s.Length && s[i + 1] == '"');
    }

    private static int Advance(string s, int i, StringKind kind, Sink code, StringBuilder text)
    {
        var c = s[i];
        if (c == '\\' && !kind.Verbatim && !kind.Raw)
        {
            text.Append(c).Append(i + 1 < s.Length ? s[i + 1] : '\0');
            return i + 2;
        }

        if (c == '"' && kind.Verbatim)
        {
            text.Append('"');
            return i + 2;
        }

        if (c == '{' && kind.Dollars > 0)
        {
            return OpenHole(s, i, kind, code, text);
        }

        text.Append(c);
        return i + 1;
    }

    /// <summary>
    /// The index after what the run of <c>{</c> at <paramref name="at"/> means. A string with n dollars opens a hole only on n braces
    /// (the braces before the last n are text); a plain <c>$"</c> string treats <c>{{</c> as an escaped brace.
    /// </summary>
    private static int OpenHole(string s, int at, StringKind kind, Sink code, StringBuilder text)
    {
        var run = 0;
        while (at + run < s.Length && s[at + run] == '{')
        {
            run++;
        }

        if (!kind.Raw && kind.Dollars == 1)
        {
            if (run >= 2)
            {
                text.Append('{');
                return at + 2;
            }

            text.Append(HoleMark);
            return Hole(s, at + 1, code, 1);
        }

        if (run < kind.Dollars)
        {
            text.Append('{', run);
            return at + run;
        }

        text.Append(HoleMark);
        return Hole(s, at + run, code, kind.Dollars);
    }

    /// <summary>Copies the code of one interpolation hole that starts at <paramref name="from"/> and returns the index after its <paramref name="closers"/> closing braces.</summary>
    private static int Hole(string s, int from, Sink code, int closers)
    {
        code.Append(' ');
        var depth = 0;
        var i = from;
        while (i < s.Length && !(s[i] == '}' && depth == 0))
        {
            if (s[i] is '{' or '}')
            {
                depth += s[i] == '{' ? 1 : -1;
                code.Append(s[i]);
                i++;
            }
            else
            {
                i = Step(s, i, code);
            }
        }

        code.Append(' ');
        return Math.Min(i + closers, s.Length);
    }

    internal static string SourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var src = Path.Combine(dir.FullName, "src");
            if (Directory.Exists(Path.Combine(src, "Verifiable.Analyzers")))
            {
                return src;
            }
        }

        throw new InvalidOperationException("The src folder was not found above " + AppContext.BaseDirectory);
    }
}
