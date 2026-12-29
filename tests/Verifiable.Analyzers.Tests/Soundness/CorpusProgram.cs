using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Verifiable.Analyzers.Tests.Soundness;

/// <summary>What a corpus program says the analyzer should do with it.</summary>
public enum Expectation
{
    /// <summary>The program is wrong, so the analyzer must report at least one error.</summary>
    Rejected,

    /// <summary>The program is right, so the analyzer must accept it, and running it must not break any contract.</summary>
    Proved,
}

/// <summary>A second assembly a corpus program references: see <c>@library</c> in <see cref="CorpusProgram"/>.</summary>
/// <param name="Name">The assembly name, which is also the name of its section.</param>
/// <param name="IsChecked">Built with Verifiable's generators (<see langword="true"/>) or without them.</param>
/// <param name="AsSource">Referenced as a compilation (<see langword="true"/>) or as an emitted assembly.</param>
/// <param name="Source">The library's code.</param>
public sealed record CorpusLibrary(string Name, bool IsChecked, bool AsSource, string Source);

/// <summary>
/// One program in the soundness corpus, with the directives from its header comment.
/// </summary>
/// <remarks>
/// Directives are comment lines of the form <c>// @name: value</c> anywhere in the file:
/// <list type="bullet">
/// <item><c>@expect: rejected</c> or <c>@expect: proved</c> (required).</item>
/// <item><c>@witness: Ns.Type.Method(args)</c>: a call that shows the program really is wrong. Running it with its
/// preconditions met must break a postcondition, a callee's precondition, a loop contract, or throw. Required for
/// rejected programs unless <c>@no-witness</c> says why there is nothing to run.</item>
/// <item><c>@no-witness: reason</c>: for bugs a run cannot show, such as a leaked <c>[MustConsume]</c> token.</item>
/// <item><c>@known-bug: description</c>: the analyzer gets this program wrong today. The test passes while that is
/// still true and fails once it is fixed, so the marker is removed with the fix.</item>
/// <item><c>@open-types: set aside</c>: the program gives a value a type verified code refuses (<c>object</c>, an interface, an
/// unlimited <c>T</c>), to try the checks behind that refusal. The verdict is the one those checks give, and the refusal must
/// be there too.</item>
/// <item><c>@runtime: skip reason</c>: do not run the random cross-check, for example because a loop is too slow.</item>
/// <item><c>@library: Name checked|unchecked [metadata|source]</c> (repeatable): a second assembly, built before the
/// program and referenced by it. Its code is the file section that starts with the line
/// <c>// ---- Name.cs ----</c> (everything after that line, up to the next such line). <c>unchecked</c> means compiled
/// without Verifiable's generators, as an assembly of a project that does not use Verifiable is; <c>checked</c> means
/// with them, as a Verifiable build. <c>metadata</c> (the default) references the emitted assembly, <c>source</c>
/// references the compilation, as an IDE references another project.</item>
/// </list>
/// </remarks>
public sealed record CorpusProgram(
    string RelativePath,
    string Source,
    Expectation Expect,
    IReadOnlyList<string> Witnesses,
    string? NoWitnessReason,
    string? KnownBug,
    string? RuntimeSkipReason,
    IReadOnlyList<CorpusLibrary> Libraries,
    bool SetsOpenTypesAside = false)
{
    private static readonly string[] KnownDirectives = ["expect", "witness", "no-witness", "known-bug", "runtime", "library", "open-types"];

    public static string CorpusRoot => Path.Combine(AppContext.BaseDirectory, "Soundness", "Corpus");

    public static IEnumerable<string> AllRelativePaths() =>
        Directory.EnumerateFiles(CorpusRoot, "*.cs", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(CorpusRoot, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal);

    public static CorpusProgram Load(string relativePath) =>
        Parse(relativePath, File.ReadAllText(Path.Combine(CorpusRoot, relativePath)));

    /// <summary>Parses the text of a corpus file; <paramref name="relativePath"/> only names it in errors.</summary>
    public static CorpusProgram Parse(string relativePath, string fileText)
    {
        var (source, sections) = SplitSections(relativePath, fileText);
        var directives = new List<(string Name, string Value)>();
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("// @", StringComparison.Ordinal)) continue;
            var colon = line.IndexOf(':');
            if (colon < 0) throw new FormatException($"{relativePath}: directive without a colon: {line}");
            directives.Add((line.Substring(4, colon - 4).Trim(), line.Substring(colon + 1).Trim()));
        }

        string? Single(string name)
        {
            var found = directives.Where(d => d.Name == name).Select(d => d.Value).ToList();
            if (found.Count > 1) throw new FormatException($"{relativePath}: @{name} appears more than once.");
            return found.Count == 0 ? null : found[0];
        }

        foreach (var (name, _) in directives)
        {
            if (Array.IndexOf(KnownDirectives, name) < 0)
            {
                throw new FormatException($"{relativePath}: unknown directive @{name}.");
            }
        }

        var expect = Single("expect") switch
        {
            "rejected" => Expectation.Rejected,
            "proved" => Expectation.Proved,
            var other => throw new FormatException($"{relativePath}: @expect must be 'rejected' or 'proved', not '{other ?? "(missing)"}'."),
        };

        var witnesses = directives.Where(d => d.Name == "witness").Select(d => d.Value).ToList();
        var noWitness = Single("no-witness");
        var runtime = Single("runtime");
        string? runtimeSkip = null;
        if (runtime is not null)
        {
            if (!runtime.StartsWith("skip ", StringComparison.Ordinal))
            {
                throw new FormatException($"{relativePath}: @runtime must be 'skip <reason>'.");
            }

            runtimeSkip = runtime.Substring(5).Trim();
        }

        foreach (var w in witnesses)
        {
            if (HasStatementSeparator(w))
            {
                throw new FormatException($"{relativePath}: @witness `{w}` has more than one statement. A witness is one call; " +
                    "write one @witness line per call, or put the sequence in a static method of the program and call that.");
            }
        }

        if (expect == Expectation.Rejected && witnesses.Count == 0 && noWitness is null)
        {
            throw new FormatException($"{relativePath}: a rejected program needs an @witness call that shows it is wrong, or @no-witness with the reason.");
        }

        if (expect == Expectation.Proved && (witnesses.Count > 0 || noWitness is not null))
        {
            throw new FormatException($"{relativePath}: @witness and @no-witness only apply to rejected programs.");
        }

        var openTypes = Single("open-types");
        if (openTypes is not (null or "set aside"))
        {
            throw new FormatException($"{relativePath}: @open-types must be 'set aside'.");
        }

        var libraries = ParseLibraries(relativePath, directives, sections);

        return new CorpusProgram(relativePath, source, expect, witnesses, noWitness, Single("known-bug"), runtimeSkip, libraries, openTypes is not null);
    }

    private static List<CorpusLibrary> ParseLibraries(string relativePath, List<(string Name, string Value)> directives, Dictionary<string, string> sections)
    {
        var libraries = directives.Where(d => string.Equals(d.Name, "library", StringComparison.Ordinal)).Select(d => ParseLibrary(relativePath, d.Value, sections)).ToList();
        var duplicate = libraries.GroupBy(l => l.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Skip(1).Any());
        if (duplicate is not null)
        {
            throw new FormatException($"{relativePath}: @library {duplicate.Key} appears more than once.");
        }

        var orphan = sections.Keys.FirstOrDefault(n => libraries.TrueForAll(l => !string.Equals(l.Name, n, StringComparison.Ordinal)));
        if (orphan is not null)
        {
            throw new FormatException($"{relativePath}: the section `// ---- {orphan}.cs ----` has no `@library: {orphan} ...` directive.");
        }

        return libraries;
    }

    private static CorpusLibrary ParseLibrary(string relativePath, string value, Dictionary<string, string> sections)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var validWords = words.Length is 2 or 3 && words[1] is "checked" or "unchecked" && (words.Length == 2 || words[2] is "metadata" or "source");
        if (!validWords)
        {
            throw new FormatException($"{relativePath}: @library must be `Name checked|unchecked [metadata|source]`, not `{value}`.");
        }

        var name = words[0];
        if (!IsIdentifier(name))
        {
            throw new FormatException($"{relativePath}: @library name `{name}` is not an identifier.");
        }

        if (!sections.TryGetValue(name, out var librarySource))
        {
            throw new FormatException($"{relativePath}: @library {name} needs a section that starts with the line `// ---- {name}.cs ----`.");
        }

        var isChecked = string.Equals(words[1], "checked", StringComparison.Ordinal);
        var asSource = words.Length == 3 && string.Equals(words[2], "source", StringComparison.Ordinal);
        return new CorpusLibrary(name, isChecked, asSource, librarySource);
    }

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>
    /// Splits a file at the lines <c>// ---- Name.cs ----</c>: the text before the first one is the program, each later
    /// part is the code of one library. The program text keeps its own line numbers.
    /// </summary>
    private static (string Program, Dictionary<string, string> Sections) SplitSections(string relativePath, string fileText)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        var program = new System.Text.StringBuilder();
        System.Text.StringBuilder? current = null;
        string? currentName = null;
        foreach (var raw in fileText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("// ---- ", StringComparison.Ordinal) && line.EndsWith(".cs ----", StringComparison.Ordinal))
            {
                if (currentName is not null) sections[currentName] = current!.ToString();
                currentName = line.Substring(8, line.Length - 8 - 8).Trim();
                if (sections.ContainsKey(currentName))
                {
                    throw new FormatException($"{relativePath}: the section `// ---- {currentName}.cs ----` appears more than once.");
                }

                current = new System.Text.StringBuilder();
                continue;
            }

            (current ?? program).Append(raw).Append('\n');
        }

        if (currentName is not null) sections[currentName] = current!.ToString();
        var text = program.ToString();
        return (currentName is null ? fileText : text, sections);
    }

    /// <summary>True if the witness has a <c>;</c> outside string and char literals, so it would be more than one statement.</summary>
    internal static bool HasStatementSeparator(string witness)
    {
        for (var i = 0; i < witness.Length; i++)
        {
            var c = witness[i];
            if (c is '"' or '\'')
            {
                for (i++; i < witness.Length && witness[i] != c; i++)
                {
                    if (witness[i] == '\\') i++;
                }
            }
            else if (c == ';')
            {
                return true;
            }
        }

        return false;
    }

    public override string ToString() => RelativePath;
}
