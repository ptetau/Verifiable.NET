using System.Text.RegularExpressions;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// Every premise the prover sends to Z3 goes through one typed entry point of <c>CfgSsaLowerer.Premises.cs</c> (#364): <c>AssumeEntryFact</c>,
/// <c>AssumeConstruction</c>, <c>AssumeCalleeGuarantee</c>, <c>AssumeDefinition</c>, <c>AssumeDomain</c>, <c>AssumeModelled</c>. In every
/// <c>CfgSsaLowerer*.cs</c> file other than <c>CfgSsaLowerer.Premises.cs</c>, three things must not occur: a call of <c>AddAssertion(</c>, a write
/// to the assertion list (<c>_assertions.Add</c>), and an <c>(assert</c> in the text of a string literal (a word that only starts with it, such as
/// <c>(assertion</c>, is not one). Comments are not read. Then no premise can reach Z3 without a <c>PremiseKind</c> and the justification of its entry point.
/// </summary>
public sealed class PremiseTests
{
    private const string PremisesFile = "CfgSsaLowerer.Premises.cs";

    private static readonly Regex AddAssertionCall = new(@"\bAddAssertion\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex AssertionListWrite = new(@"\b_assertions\s*\.\s*Add\b", RegexOptions.CultureInvariant);

    private static readonly Regex AssertText = new(@"\(\s*assert(?![A-Za-z0-9_])", RegexOptions.CultureInvariant);

    [Fact]
    public void Raw_premises_appear_only_in_the_premises_file()
    {
        var offenders = LowererFiles()
            .Where(f => !string.Equals(Path.GetFileName(f), PremisesFile, StringComparison.Ordinal))
            .SelectMany(f => Sites(File.ReadAllText(f)).Select(kind => Path.GetFileName(f) + ": " + kind))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.True(offenders.Length == 0,
            offenders.Length + " raw premise sites (file: kind) outside " + PremisesFile + ": " + string.Join("; ", offenders) +
            ". Call AssumeEntryFact, AssumeConstruction, AssumeCalleeGuarantee, AssumeDefinition, AssumeDomain or AssumeModelled with a PremiseKind (#364).");
    }

    [Fact]
    public void The_premises_file_exists_and_is_where_the_raw_sites_are()
    {
        var premises = LowererFiles().Single(f => string.Equals(Path.GetFileName(f), PremisesFile, StringComparison.Ordinal));
        var sites = Sites(File.ReadAllText(premises)).ToArray();
        Assert.Contains("AddAssertion(", sites);
        Assert.Contains("_assertions.Add", sites);
        Assert.Contains("(assert", sites);
    }

    [Fact]
    public void The_scan_sees_through_comments_and_strings_and_split_lines()
    {
        Assert.Contains("AddAssertion(", Sites("AddAssertion\n  (f, k, l, loc);"));
        Assert.Contains("_assertions.Add", Sites("_assertions\n  .Add(x);"));
        Assert.Contains("(assert", Sites("var s = $\"(assert {f})\";"));
        Assert.Contains("(assert", Sites("var s = \"( assert (= a b))\";"));
        Assert.Empty(Sites("// AddAssertion(x) and _assertions.Add(y) and \"(assert\"\n/* AddAssertion( */ var a = 1;"));
        Assert.Empty(Sites("_statedFacts.Add(assertion); x.Take(assertionCount); var t = \"AddAssertion(\";"));
    }

    private static IEnumerable<string> Sites(string source)
    {
        var scanned = CodeScanner.ScanWithLiterals(source);
        if (AddAssertionCall.IsMatch(scanned.Code)) yield return "AddAssertion(";
        if (AssertionListWrite.IsMatch(scanned.Code)) yield return "_assertions.Add";
        if (scanned.Literals.Any(l => AssertText.IsMatch(l.Text))) yield return "(assert";
    }

    private static string[] LowererFiles() =>
        Directory.GetFiles(Path.Combine(CodeScanner.SourceRoot(), "Verifiable.Analyzers", "Smt"), "CfgSsaLowerer*.cs", SearchOption.TopDirectoryOnly);
}
