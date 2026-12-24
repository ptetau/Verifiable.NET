using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// The hand-off check of #409 must know how deep every name of a term was read, so a name is made in one place,
/// <c>CfgSsaLowerer.NewTermName</c>, which records it. A name made elsewhere would be refused when it is met.
/// </summary>
public sealed class TermNameTests
{
    [Fact]
    public void Only_NewTermName_writes_the_prefix_of_a_term_name()
    {
        var smt = Path.Combine(CodeScanner.SourceRoot(), "Verifiable.Analyzers", "Smt");
        var sites = Directory.EnumerateFiles(smt, "CfgSsaLowerer*.cs")
            .SelectMany(path => CodeScanner.ScanWithLiterals(File.ReadAllText(path)).Literals
                .Where(literal => literal.Text.StartsWith("ssa_", StringComparison.Ordinal))
                .Select(literal => Path.GetFileName(path) + ": " + literal.Text))
            .ToList();
        Assert.Equal(["CfgSsaLowerer.HandOffDepth.cs: ssa_"], sites);
    }
}
