using System.Text;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// Only the gatekeeper may tell <c>[VerifiableCandidate]</c> code from unannotated code (#334). Candidate code is not proved, so
/// everything that trusts, exempts or assumes asks <c>VerifiableSymbolHelpers.IsProved</c>, which has two answers. A file that
/// names the unproved scopes, calls <c>GetScope</c> or names the candidate attribute must be one of the two owners or be justified.
/// Comments and string literals are blanked and whitespace removed before the search, so a split line or a "//" inside a string hides nothing.
/// </summary>
public sealed class ScopeTests
{
    private static readonly string[] Owners =
    [
        "VerifiableGatekeeperAnalyzer.cs",
        "VerifiableSymbolHelpers.cs",
    ];

    /// <summary>File name to the reason it needs more than IsProved. Adding an entry is a deliberate decision that unproved code may be treated differently here.</summary>
    private static readonly Dictionary<string, string> Justified = new(StringComparer.Ordinal)
    {
        ["SpecQualityAnalyzer.cs"] = "Chooses which advisory spec-quality warnings to report: [VerifiableCandidate] code gets them as migration guidance, unannotated code does not; nothing is trusted or assumed.",
        ["ContractDependencies.cs"] = "Lists the contract attributes whose change invalidates a cached proof; it reads no scope.",
    };

    private static readonly string[] Banned =
    [
        "VerificationScope", "GetScope(", "VerifiableCandidateAttr",
    ];

    [Fact]
    public void Only_the_gatekeeper_and_the_justified_list_look_past_IsProved()
    {
        var offenders = Referencing()
            .Where(f => !Owners.Contains(Path.GetFileName(f)) && !Justified.ContainsKey(Path.GetFileName(f)))
            .Select(f => Path.GetRelativePath(SourceRoot(), f)).ToArray();
        Assert.True(offenders.Length == 0,
            "These files name VerificationScope, call GetScope or name VerifiableCandidateAttr: " + string.Join(", ", offenders) +
            ". Ask VerifiableSymbolHelpers.IsProved instead: [VerifiableCandidate] code is not proved, so it must not be trusted, exempted or assumed (#334).");
    }

    [Fact]
    public void Every_justified_file_still_needs_its_exception()
    {
        var names = Referencing().Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var stale = Justified.Keys.Where(k => !names.Contains(k)).ToArray();
        Assert.True(stale.Length == 0, "No longer needs its exception, so remove it from the list: " + string.Join(", ", stale));
    }

    [Fact]
    public void The_scan_sees_through_strings_comments_and_split_lines()
    {
        Assert.True(Mentions("var s = \"//\"; var t = VerifiableSymbolHelpers.GetScope(x);"));
        Assert.True(Mentions("x == VerificationScope\n    .Candidate"));
        Assert.False(Mentions("var a = VerifiableCandidateAttribute;"));
        Assert.False(Mentions("// GetScope( VerificationScope.None\n/* VerifiableCandidateAttr */ var s = \"GetScope(\";"));
    }

    private static bool Mentions(string source)
    {
        var code = CodeOnly(source);
        return Banned.Any(name => ContainsName(code, name));
    }

    /// <summary>Whether <paramref name="name"/> occurs in <paramref name="code"/> as a whole identifier prefix, so <c>VerifiableCandidateAttribute</c> is not <c>VerifiableCandidateAttr</c>.</summary>
    private static bool ContainsName(string code, string name)
    {
        for (var at = code.IndexOf(name, StringComparison.Ordinal); at >= 0; at = code.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            var end = at + name.Length;
            if (!char.IsLetterOrDigit(name[^1]) || end >= code.Length || !(char.IsLetterOrDigit(code[end]) || code[end] == '_'))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] Referencing() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        Mentions(File.ReadAllText(f)))
            .ToArray();

    /// <summary>The code of <paramref name="source"/> with comments and string and char literal contents dropped and all whitespace removed.</summary>
    private static string CodeOnly(string source)
    {
        var code = new StringBuilder();
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 1;
            }
            else if (c is '"' or '\'')
            {
                // Content is dropped; an escaped quote stays inside. (A verbatim or raw string toggles the same way.)
                for (i++; i < source.Length && source[i] != c; i++)
                {
                    if (source[i] == '\\' && c == '"') i++;
                }
            }
            else if (!char.IsWhiteSpace(c))
            {
                code.Append(c);
            }
        }

        return code.ToString();
    }

    private static string SourceRoot()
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
