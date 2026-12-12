using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A contract that can never be met (#79): if a method's preconditions, with the rules of its parameter types, can never
/// all hold, or a type's own rules admit no value, every proof about it passes for nothing. VER105 reports it, naming
/// the clashing rules and their clause IDs, even where there is nothing else to prove.
/// </summary>
public class UnsatisfiableContractTests
{
    private static async Task<Diagnostic[]> AnalyzeAsync(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer()))
            .Where(d => d.Id.StartsWith("VER", System.StringComparison.Ordinal) || d.Id == "AD0001")
            .ToArray();

    // The downstream example: "if a person completes a task then the task is done" and "no person completes a done
    // task". Each rule is fine alone and the type has values (an open task), but no task can ever be completed.
    private const string TaskTypes = """
        using Verifiable.Contracts;

        public sealed record TaskItem(bool Done, int CompletedBy)
        {
            [Invariant("A task someone completed is done.", Clause = "T1")]
            public bool CompletedMeansDone => CompletedBy == 0 || Done;

            [Invariant("No one completes a task that is done.", Clause = "T2")]
            public bool DoneIsNotCompleted => !Done || CompletedBy == 0;
        }

        public sealed record Person(int Id)
        {
            [Invariant("People have positive IDs.", Clause = "P1")]
            public bool HasId => Id > 0;
        }
        """;

    [Fact]
    public async Task RequiresOnly_VoidMethod_WithNothingToProve_IsRejected()
    {
        var diags = await AnalyzeAsync(TaskTypes + """

            [Verifiable]
            public static class Tasks
            {
                public static void Complete(TaskItem task, Person who)
                {
                    Spec.Requires(task.CompletedBy == who.Id, "Only the person who completed it can sign it off.", clause: "C1");
                }
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(DiagnosticSeverity.Error, vacuous.Severity);
        var message = vacuous.GetMessage();
        Assert.Contains("Tasks.Complete", message);
        Assert.Contains("task.CompletedBy == who.Id", message);
        Assert.Contains("CompletedMeansDone", message);
        Assert.Contains("DoneIsNotCompleted", message);
        Assert.Contains("HasId", message);
        Assert.Contains("[clause C1]", message);
        Assert.Contains("[clause T1]", message);
        Assert.Contains("[clause T2]", message);
        Assert.Contains("[clause P1]", message);
        Assert.DoesNotContain(diags, d => d.Id is "VER102" or "VER101" or "AD0001");
    }

    [Fact]
    public async Task RequiresOnly_SatisfiableLookAlike_StaysQuiet()
    {
        var diags = await AnalyzeAsync(TaskTypes + """

            [Verifiable]
            public static class Tasks
            {
                public static void Assign(TaskItem task, Person who)
                {
                    Spec.Requires(task.CompletedBy == 0 && !task.Done, "Only open tasks can be assigned.", clause: "C1");
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER106" or "VER101" or "VER102" or "AD0001");
    }

    [Fact]
    public async Task ContradictoryRequires_WithNoEnsures_IsRejected()
    {
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            [Verifiable]
            public static class Ledger
            {
                public static int Echo(int amount)
                {
                    Spec.Requires(amount > 0, "Positive.", clause: "L1");
                    Spec.Requires(amount < 0, "Negative.", clause: "L2");
                    return amount;
                }
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Contains("[clause L1]", vacuous.GetMessage());
        Assert.Contains("[clause L2]", vacuous.GetMessage());
    }

    [Fact]
    public async Task RequiresAgainstTypeAlias_WithTriviallyTrueEnsures_IsRejectedOnce()
    {
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            [TypeAlias<int>("Percentages are between 0 and 100.", Clause = "R1")]
            public readonly partial record struct Percent
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
            }

            [Verifiable]
            public static class Discounts
            {
                public static int Apply(int price, Percent off)
                {
                    Spec.Requires(off.Value > 100, "Only huge discounts.", clause: "D1");
                    Spec.Ensures<int>(r => true, "Anything goes.");
                    return price;
                }
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Contains("Percent.IsValid", vacuous.GetMessage());
        Assert.Contains("[clause R1]", vacuous.GetMessage());
        Assert.Contains("[clause D1]", vacuous.GetMessage());
    }

    [Fact]
    public async Task HoleMethod_WithUnmeetableRequires_IsRejected()
    {
        var diags = await AnalyzeAsync(TaskTypes + """

            [Verifiable]
            public static class Tasks
            {
                public static TaskItem Complete(TaskItem task, Person who)
                {
                    Spec.Requires(task.CompletedBy == who.Id, "Only the person who completed it can sign it off.", clause: "C1");
                    Spec.Ensures<TaskItem>(r => r.Done, "The task ends up done.", clause: "C2");
                    return Spec.Hole<TaskItem>("C2");
                }
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Contains("Tasks.Complete", vacuous.GetMessage());
        Assert.Contains("[clause C1]", vacuous.GetMessage());
        Assert.DoesNotContain(diags, d => d.Id is "VER102" or "VER101" or "AD0001");
    }

    [Fact]
    public async Task HoleMethod_WithMeetableRequires_StaysQuiet()
    {
        var diags = await AnalyzeAsync(TaskTypes + """

            [Verifiable]
            public static class Tasks
            {
                public static TaskItem Close(TaskItem task, Person who)
                {
                    Spec.Requires(!task.Done, "Only open tasks can be closed.", clause: "C1");
                    Spec.Ensures<TaskItem>(r => r.Done, "The task ends up done.", clause: "C2");
                    return Spec.Hole<TaskItem>("C2");
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER106" or "VER101" or "VER102" or "AD0001");
    }

    [Fact]
    public async Task TypeWhoseOwnInvariantsClash_IsRejectedAtTheType_EvenUnused()
    {
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            [Verifiable]
            public sealed record Window(int Start, int End)
            {
                [Invariant("A window starts before it ends.", Clause = "W1")]
                public bool Ordered => Start < End;

                [Invariant("Typo: should have been End - Start <= 60.", Clause = "W2")]
                public bool Short => End < Start;
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(DiagnosticSeverity.Error, vacuous.Severity);
        var message = vacuous.GetMessage();
        Assert.Contains("Window", message);
        Assert.Contains("Ordered", message);
        Assert.Contains("Short", message);
        Assert.Contains("[clause W1]", message);
        Assert.Contains("[clause W2]", message);
    }

    [Theory]
    [InlineData("[assembly: VerifiableCandidate]\n[Verifiable]", true)]
    [InlineData("[assembly: VerifiableCandidate]\n[VerifiableCandidate]", false)]
    [InlineData("[assembly: VerifiableCandidate]\n", false)]
    public async Task InACandidateAssembly_OnlyTypesThatAreStillProvedAreRejectedForClashingRules(string header, bool reported)
    {
        // #334: candidate code is spared the error; a [Verifiable] type in a candidate assembly is not candidate code.
        var diags = await AnalyzeAsync($$"""
            using Verifiable.Contracts;

            {{header}}
            public sealed record Pos(int X)
            {
                [Invariant("Positive.")]
                public bool A => X > 0;

                [Invariant("Negative.")]
                public bool B => X < 0;
            }
            """);

        Assert.Equal(reported, diags.Any(d => d.Id == "VER105"));
    }

    [Fact]
    public async Task TypeAliasWithNoValidValue_IsRejectedAtTheType()
    {
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            [TypeAlias<int>("Percentages are between 0 and 100.", Clause = "R1")]
            public readonly partial record struct Percent
            {
                public static bool IsValid(int value) => value > 100 && value < 0;
            }
            """);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Contains("Percent", vacuous.GetMessage());
        Assert.Contains("[clause R1]", vacuous.GetMessage());
    }

    [Fact]
    public async Task VerifiableTypeWithBadRules_IsReportedAtTheType_NotAgainAtEachMethodUsingIt()
    {
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            [TypeAlias<int>("Percentages are between 0 and 100.")]
            public readonly partial record struct Percent
            {
                public static bool IsValid(int value) => value > 100 && value < 0;
            }

            [Verifiable]
            public sealed record Window(int Start, int End)
            {
                [Invariant("A window starts before it ends.")]
                public bool Ordered => Start < End;

                [Invariant("Typo.")]
                public bool Short => End < Start;

                public int Length => End - Start;
            }

            public sealed record Holder(Percent Off, int Count);

            [Verifiable]
            public static class Discounts
            {
                public static int Apply(int price, Percent off)
                {
                    Spec.Ensures<int>(r => r == price, "Discounts never change the price.");
                    return price - off.Value;
                }

                public static void Log(Percent off) { }

                public static int Count(Holder h)
                {
                    Spec.Ensures<int>(r => r == 7, "Nonsense.");
                    return h.Count;
                }

                public static int Span(Window w)
                {
                    Spec.Ensures<int>(r => r < 0, "Nonsense.");
                    return w.Length;
                }
            }
            """);

        var vacuous = diags.Where(d => d.Id == "VER105").ToArray();
        Assert.Equal(2, vacuous.Length);
        Assert.Contains(vacuous, d => d.GetMessage().Contains("No value of `Percent`"));
        Assert.Contains(vacuous, d => d.GetMessage().Contains("No value of `Window`"));
        Assert.DoesNotContain(diags, d => d.Id is "VER102" or "VER106" or "AD0001");
    }

    [Fact]
    public async Task UnattributedTypeWithBadRules_IsReportedAtTheType_AndAtTheMethodsRelyingOnIt()
    {
        // Window is not [Verifiable], so the suppression audit does not watch its file: the methods that rely on it are
        // reported too, so the clash cannot be switched off unseen.
        var diags = await AnalyzeAsync("""
            using Verifiable.Contracts;

            public sealed record Window(int Start, int End)
            {
                [Invariant("A window starts before it ends.")]
                public bool Ordered => Start < End;

                [Invariant("Typo.")]
                public bool Short => End < Start;
            }

            [Verifiable]
            public static class Calendar
            {
                public static int Span(Window w)
                {
                    Spec.Ensures<int>(r => r < 0, "Nonsense.");
                    return w.End - w.Start;
                }
            }
            """);

        var vacuous = diags.Where(d => d.Id == "VER105").ToArray();
        Assert.Equal(2, vacuous.Length);
        Assert.Contains(vacuous, d => d.GetMessage().Contains("No value of `Window`"));
        Assert.Contains(vacuous, d => d.GetMessage().Contains("Calendar.Span"));
    }

    [Fact]
    public async Task TypesWithSatisfiableRules_StayQuiet()
    {
        var diags = await AnalyzeAsync(TaskTypes + """

            [TypeAlias<int>("Percentages are between 0 and 100.")]
            public readonly partial record struct Percent
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
            }

            [Verifiable]
            public sealed record Window(int Start, int End)
            {
                [Invariant("A window starts before it ends.")]
                public bool Ordered => Start < End;
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER106" or "AD0001");
    }
}
