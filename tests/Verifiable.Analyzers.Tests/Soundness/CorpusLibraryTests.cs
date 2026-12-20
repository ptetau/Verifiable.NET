using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests.Soundness;

/// <summary>
/// #338: the corpus can reference a second assembly (<c>// @library: Name checked|unchecked [metadata|source]</c> and a
/// <c>// ---- Name.cs ----</c> section). These tests check the runner's side of it on its own, and that a wrong
/// verdict for a two-assembly program still fails the corpus check.
/// </summary>
public class CorpusLibraryTests
{
    private const string Program = """
        // @expect: proved
        // @library: Third unchecked
        // @library: Qty checked source
        using Verifiable.Contracts;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int One() { Spec.Ensures<int>(r => r == 1, "one"); return 1; }
        }
        // ---- Third.cs ----
        namespace T { public static class Z { public static int Zero() => 0; } }
        // ---- Qty.cs ----
        namespace T { public static class Y { public static int One() => 1; } }
        """;

    // ---- the directive and the sections ----

    [Fact]
    public void LibraryDirective_IsParsed_AndItsSectionIsNotPartOfTheProgram()
    {
        var program = CorpusProgram.Parse("x.cs", Program);

        Assert.Equal(
            [new CorpusLibrary("Third", IsChecked: false, AsSource: false, program.Libraries[0].Source),
             new CorpusLibrary("Qty", IsChecked: true, AsSource: true, program.Libraries[1].Source)],
            program.Libraries);
        Assert.Contains("class Z", program.Libraries[0].Source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Y", program.Libraries[0].Source, StringComparison.Ordinal);
        Assert.Contains("class Y", program.Libraries[1].Source, StringComparison.Ordinal);
        Assert.Contains("class P", program.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Z", program.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("----", program.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void ProgramWithoutLibraries_KeepsItsWholeText()
    {
        var text = "// @expect: proved\nusing Verifiable.Contracts;\n// ---- not a section\nnamespace N { }\n";
        var program = CorpusProgram.Parse("x.cs", text);

        Assert.Empty(program.Libraries);
        Assert.Equal(text, program.Source);
    }

    [Theory]
    [InlineData("// @library: Third", "@library must be")]
    [InlineData("// @library: Third maybe", "@library must be")]
    [InlineData("// @library: Third checked both", "@library must be")]
    [InlineData("// @library: 3rd checked", "is not an identifier")]
    [InlineData("// @library: Nowhere checked", "needs a section")]
    [InlineData("// @library: Third checked\n// @library: Third unchecked", "appears more than once")]
    public void MalformedLibraryDirective_IsRefused(string directives, string message)
    {
        var text = "// @expect: proved\n" + directives + "\nnamespace N { }\n// ---- Third.cs ----\nnamespace T { }\n";
        var ex = Assert.Throws<FormatException>(() => CorpusProgram.Parse("x.cs", text));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SectionWithoutADirective_IsRefused()
    {
        var ex = Assert.Throws<FormatException>(() =>
            CorpusProgram.Parse("x.cs", "// @expect: proved\nnamespace N { }\n// ---- Third.cs ----\nnamespace T { }\n"));
        Assert.Contains("has no `@library: Third", ex.Message, StringComparison.Ordinal);
    }

    // ---- checked and unchecked ----

    private const string AliasLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("A quantity is positive.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value > 0;
        }
        """;

    private static Type LoadQty(CorpusLibrary library)
    {
        var context = new AssemblyLoadContext("corpus-library-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        return context.LoadFromStream(new MemoryStream(CorpusLibraries.Image(library))).GetType("T.Qty")!;
    }

    [Fact]
    public void CheckedLibrary_IsBuiltWithVerifiablesGenerators_AndUncheckedWithoutThem()
    {
        var checkedQty = LoadQty(new CorpusLibrary("QtyLib", IsChecked: true, AsSource: false, AliasLibrary));
        var uncheckedQty = LoadQty(new CorpusLibrary("QtyLib", IsChecked: false, AsSource: false, AliasLibrary));

        // The [TypeAlias] generator writes `Value` and the constructor; the build of a checked library also records
        // what it checked (#250), which a library built without the generators cannot have.
        Assert.NotNull(checkedQty.GetProperty("Value"));
        Assert.NotNull(checkedQty.GetConstructor([typeof(int)]));
        Assert.Contains(checkedQty.Assembly.GetCustomAttributesData(), a => a.AttributeType.Name.Contains("VerifiableContractMetadata", StringComparison.Ordinal));

        Assert.Null(uncheckedQty.GetProperty("Value"));
        Assert.Null(uncheckedQty.GetConstructor([typeof(int)]));
        Assert.DoesNotContain(uncheckedQty.Assembly.GetCustomAttributesData(), a => a.AttributeType.Name.Contains("VerifiableContractMetadata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CheckedLibrary_IsTrustedByTheAnalysis_AndAnUncheckedOneIsNot()
    {
        const string app = """
            // @expect: proved
            // @library: QtyLib MODE
            using T;
            using Verifiable.Contracts;
            namespace L;
            [Verifiable]
            public static class P
            {
                public static bool Eq(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value == b.Value), "x"); return (a, 1) == (b, 1); }
            }
            // ---- QtyLib.cs ----

            """;
        var checkedReport = await CorpusRunner.RunAsync(CorpusProgram.Parse("c.cs", app.Replace("MODE", "checked", StringComparison.Ordinal) + AliasLibrary));
        Assert.Empty(checkedReport.Fatal);
        Assert.False(checkedReport.Rejected, string.Join('\n', checkedReport.Diagnostics.Where(d => d.Id.StartsWith('V')).Select(d => d.Id + " " + d.Message)));

        // Built without the generators the alias has no `Value` at all, so the program does not even compile: the
        // library really was built without them.
        var uncheckedReport = await CorpusRunner.RunAsync(CorpusProgram.Parse("u.cs", app.Replace("MODE", "unchecked", StringComparison.Ordinal) + AliasLibrary));
        Assert.Contains(uncheckedReport.Fatal, f => f.Contains("does not compile", StringComparison.Ordinal) && f.Contains("Value", StringComparison.Ordinal));
    }

    // ---- the runtime half loads both assemblies ----

    [Fact]
    public void Witness_RunsCodeOfBothAssemblies()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable]
            public static class P
            {
                public static int Next(int x) { Spec.Ensures<int>(r => r == 0, "zero"); return T.Z.Plus(x); }
            }
            """;
        const string third = "namespace T { public static class Z { public static int Plus(int x) => x + 1; } }";

        var (_, _, witnesses) = CorpusRunner.RunWithoutAnalyzer(
            source,
            [new CorpusLibrary("Third", IsChecked: false, AsSource: false, third)],
            new HashSet<string>(0, StringComparer.Ordinal),
            "L.P.Next(4)");

        // The postcondition fails only if the call reached Third.Z.Plus, which is in the other assembly.
        Assert.Contains("zero", Assert.IsType<RunOutcome.Broken>(Assert.Single(witnesses)).Reason, StringComparison.Ordinal);
    }

    // ---- a wrong verdict for a two-assembly program fails the check ----

    private static string CorpusText(string relativePath) => File.ReadAllText(Path.Combine(CorpusProgram.CorpusRoot, relativePath));

    private static CorpusProgram Corpus(string relativePath, Func<string, string> edit) =>
        CorpusProgram.Parse(relativePath, edit(CorpusText(relativePath)));

    private static async Task<(string? Problem, string? Wrong)> Check(CorpusProgram program)
    {
        var report = await CorpusRunner.RunAsync(program).ConfigureAwait(false);
        var problem = SoundnessCorpusTests.Judge(program, report, out var wrong);
        return (problem, wrong);
    }

    [Fact]
    public async Task Control_TheUneditedTwoAssemblyPrograms_PassTheCheck()
    {
        foreach (var path in new[] { "crossassembly/unchecked-alias-operator-equals.cs", "crossassembly/checked-alias-equality-proved.cs" })
        {
            var (problem, wrong) = await Check(Corpus(path, t => t));
            Assert.Null(problem);
            Assert.Null(wrong);
        }
    }

    [Fact]
    public async Task WrongVerdict_ProvedForAProgramThatTheUncheckedLibraryMakesWrong_FailsTheCheck()
    {
        var program = Corpus("crossassembly/unchecked-alias-operator-equals.cs", t =>
            string.Join('\n', t.Split('\n').Where(l => !l.StartsWith("// @witness", StringComparison.Ordinal))).Replace("@expect: rejected", "@expect: proved", StringComparison.Ordinal));

        var (problem, wrong) = await Check(program);

        Assert.Null(problem);
        Assert.Equal("The analyzer rejected a program that is right.", wrong);
    }

    [Fact]
    public async Task WrongVerdict_RejectedForAProgramThatTheCheckedLibraryKeepsRight_FailsTheCheck()
    {
        var program = Corpus("crossassembly/checked-alias-equality-proved.cs", t =>
            t.Replace("@expect: proved", "@expect: rejected\n// @witness: Corpus.CrossAssembly.CheckedQty.Make()", StringComparison.Ordinal));

        var (problem, _) = await Check(program);

        Assert.Contains("ran without breaking any contract", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongVerdict_AProgramWhoseLibraryIsLeftOut_FailsTheCheck()
    {
        // The program text alone (no `@library`, no section): the type `Fake` is not there.
        var withoutLibrary = CorpusProgram.Parse("x.cs", CorpusText("crossassembly/unchecked-alias-operator-equals.cs")).Source;
        var program = CorpusProgram.Parse("x.cs", withoutLibrary.Replace("// @library: Third unchecked", "", StringComparison.Ordinal));

        var (problem, _) = await Check(program);

        Assert.Contains("does not compile", problem, StringComparison.Ordinal);
    }
}
