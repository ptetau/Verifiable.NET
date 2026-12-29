using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests.Soundness;

/// <summary>
/// The break-it corpus: programs written to catch the analyzer out. See <c>Soundness/Corpus/README.md</c>.
/// </summary>
public class SoundnessCorpusTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Programs() => CorpusProgram.AllRelativePaths().Select(p => new object[] { p });

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task CorpusProgram_GetsTheVerdictItExpects(string relativePath)
    {
        var program = CorpusProgram.Load(relativePath);
        var report = await CorpusRunner.RunAsync(program);

        foreach (var d in report.Diagnostics.Where(d => d.Id.StartsWith("VER")))
        {
            output.WriteLine($"diagnostic: {d.Id} {d.Level}{(d.IsSuppressed ? " (suppressed)" : "")}{(d.IsOpenType ? " (open type)" : "")} at {d.Line + 1}:{d.Column + 1}: {FirstLine(d.Message)}");
        }

        foreach (var (witness, outcome) in report.Witnesses) output.WriteLine($"witness {witness}: {outcome}");
        foreach (var note in report.CrossCheckNotes) output.WriteLine($"cross-check: {note}");

        var problem = Judge(program, report, out var wrong);
        if (program.KnownBug is not null && problem is null)
        {
            Assert.True(
                wrong is not null,
                $"This looks fixed: the analyzer now handles it correctly. Remove `// @known-bug: {program.KnownBug}` from {relativePath}.");
            output.WriteLine($"known bug, still present: {program.KnownBug}");
            return;
        }

        Assert.True(problem is null, problem);
        Assert.True(wrong is null, wrong);
    }

    /// <summary>
    /// What is wrong with the result of running <paramref name="program"/>, or <see langword="null"/> if it got the verdict
    /// it expects. A fatal error or a witness that shows nothing is a <c>problem</c> (the entry itself is mistaken);
    /// <paramref name="wrong"/> is a verdict the analyzer got wrong.
    /// </summary>
    internal static string? Judge(CorpusProgram program, CorpusReport report, out string? wrong)
    {
        wrong = null;
        if (report.Fatal.Count > 0) return string.Join("\n", report.Fatal);

        // Every witness must really show the program is wrong; otherwise the corpus entry itself is mistaken.
        foreach (var (witness, outcome) in report.Witnesses)
        {
            if (outcome is RunOutcome.Broken) continue;
            return outcome is RunOutcome.Discarded
                ? $"@witness {witness} does not meet the method's own preconditions, so it shows nothing."
                : $"@witness {witness} ran without breaking any contract, so it does not show the program is wrong.";
        }

        wrong = program.Expect switch
        {
            Expectation.Rejected when !report.Rejected =>
                "The analyzer accepted a program that is wrong (a false proof).",
            Expectation.Proved when report.Rejected =>
                "The analyzer rejected a program that is right.",
            Expectation.Proved when report.CrossCheckFailures.Count > 0 =>
                "The analyzer accepted this program, but running it broke a contract:\n" + string.Join("\n", report.CrossCheckFailures),
            _ when report.CrossCheckFailures.Count > 0 =>
                "A method the analyzer accepted broke a contract when run:\n" + string.Join("\n", report.CrossCheckFailures),
            _ => null,
        };
        return null;
    }

    private static string FirstLine(string message) => message.Split('\n')[0].TrimEnd('\r');
}
