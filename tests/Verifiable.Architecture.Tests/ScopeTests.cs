using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// Only the gatekeeper may tell <c>[VerifiableCandidate]</c> code from unannotated code (#334). Candidate code is not proved, so
/// everything that trusts, exempts or assumes asks <c>VerifiableSymbolHelpers.IsProved</c>, which has two answers. A file that
/// names <c>VerificationScope.None</c> or <c>VerificationScope.Candidate</c> must be one of the two below or be justified on the list.
/// </summary>
public sealed class ScopeTests
{
    private static readonly string[] Owners =
    [
        "VerifiableGatekeeperAnalyzer.cs",
        "VerifiableSymbolHelpers.cs",
    ];

    /// <summary>File name to the reason it needs all three states. Adding an entry is a deliberate decision that unproved code may be treated differently here.</summary>
    private static readonly Dictionary<string, string> Justified = new(StringComparer.Ordinal)
    {
        ["SpecQualityAnalyzer.cs"] = "Chooses which advisory spec-quality warnings to report: [VerifiableCandidate] code gets them as migration guidance, unannotated code does not; nothing is trusted or assumed.",
    };

    private static readonly string[] Banned = ["VerificationScope.None", "VerificationScope.Candidate"];

    [Fact]
    public void Only_the_gatekeeper_and_the_justified_list_name_the_unproved_scopes()
    {
        var offenders = Referencing()
            .Where(f => !Owners.Contains(Path.GetFileName(f)) && !Justified.ContainsKey(Path.GetFileName(f)))
            .Select(f => Path.GetRelativePath(SourceRoot(), f)).ToArray();
        Assert.True(offenders.Length == 0,
            "These files name VerificationScope.None or VerificationScope.Candidate: " + string.Join(", ", offenders) +
            ". Ask VerifiableSymbolHelpers.IsProved instead: [VerifiableCandidate] code is not proved, so it must not be trusted, exempted or assumed (#334).");
    }

    [Fact]
    public void Every_justified_file_still_needs_its_exception()
    {
        var names = Referencing().Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var stale = Justified.Keys.Where(k => !names.Contains(k)).ToArray();
        Assert.True(stale.Length == 0, "No longer names an unproved scope, so remove it from the list: " + string.Join(", ", stale));
    }

    private static string[] Referencing() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        File.ReadLines(f).Select(CodeOnly).Any(l => Banned.Any(b => l.Contains(b, StringComparison.Ordinal))))
            .ToArray();

    private static string CodeOnly(string line)
    {
        var comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment < 0 ? line : line[..comment];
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
