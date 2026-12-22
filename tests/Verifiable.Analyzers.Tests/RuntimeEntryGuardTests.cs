using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The run-time half of the cage entry contract (#323): with <c>VerifiableRuntimeBoundaryChecks</c>, a proved member starts
/// with its generated entry guard, which checks every fact the proof assumes of its receiver and parameters, and of all their
/// parts, and throws <see cref="PreconditionViolationException"/> when one does not hold. The static contract
/// (<see cref="CageEntryContract.Facts"/>) and the run-time checks come from one list, and every fact in it has a check.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string Symbol = "VERIFIABLE_RUNTIME_CHECKS";

    private static readonly IReadOnlyDictionary<string, string> NoProperties = ImmutableDictionary<string, string>.Empty;

    /// <summary>
    /// One program per fact the guards check: a proved member that starts with its guard, and <c>Probe.Run</c>, code that is
    /// not proved and breaks the fact. The text the exception gives names the place and the fact.
    /// </summary>
    internal static readonly IReadOnlyDictionary<CageEntryFact, (string Source, string Expected)> Scenarios =
        new Dictionary<CageEntryFact, (string Source, string Expected)>
        {
            [CageEntryFact.NonNull] = ("""
                using Verifiable.Contracts;
                [Verifiable]
                public sealed record Tag(int Size);
                [Verifiable]
                public static partial class Target
                {
                    public static int Measure(Tag tag)
                    {
                        VerifiableEntry.Measure(tag);
                        return tag.Size;
                    }
                }
                [Unverifiable]
                public static class Probe
                {
                    public static int Run() => Target.Measure(null!);
                }
                """, "`tag` is not null"),
            [CageEntryFact.NonDefaultArray] = ("""
                using System.Collections.Immutable;
                using Verifiable.Contracts;
                [Verifiable]
                public static partial class Target
                {
                    public static int Count([NonDefault] ImmutableArray<int> items)
                    {
                        VerifiableEntry.Count(items);
                        return items.Length;
                    }
                }
                [Unverifiable]
                public static class Probe
                {
                    public static int Run() => Target.Count(default);
                }
                """, "`items` is not a default ImmutableArray ([NonDefault])"),
            [CageEntryFact.ClosedEnum] = ("""
                using Verifiable.Contracts;
                [Verifiable]
                public enum Color { Red = 1, Green = 2 }
                [Verifiable]
                public static partial class Target
                {
                    public static int Code(Color color)
                    {
                        VerifiableEntry.Code(color);
                        return color == Color.Red ? 1 : 2;
                    }
                }
                [Unverifiable]
                public static class Probe
                {
                    public static int Run() => Target.Code((Color)42);
                }
                """, "`color` is a declared member of `Color`"),
            [CageEntryFact.TypeRule] = ("""
                using Verifiable.Contracts;
                [TypeAlias<int>("A share of at least one percent.")]
                public readonly partial record struct Percent
                {
                    public static bool IsValid(int value) => value >= 1 && value <= 100;
                }
                [Verifiable]
                public static partial class Target
                {
                    public static int Twice(Percent share)
                    {
                        VerifiableEntry.Twice(share);
                        return share.Value * 2;
                    }
                }
                [Unverifiable]
                public static class Probe
                {
                    public static int Run() => Target.Twice(default);
                }
                """, "`share` meets `Percent.IsValid`"),
            [CageEntryFact.Invariant] = ("""
                using Verifiable.Contracts;
                [Verifiable]
                public sealed record Span(int Low, int High)
                {
                    [Invariant("Low is not above High.")]
                    public bool Ordered => Low <= High;
                }
                [Verifiable]
                public static partial class Target
                {
                    public static int Width(Span span)
                    {
                        VerifiableEntry.Width(span);
                        return span.Low;
                    }
                }
                [Unverifiable]
                public static class Probe
                {
                    public static int Run() => Target.Width(new Span(5, 1));
                }
                """, "`span` keeps the `[Invariant]` rules of `Span`"),
        };

    [Fact]
    public void EveryFactOfTheContract_HasARunTimeCheck()
    {
        Assert.NotEmpty(CageEntryContract.Facts);
        foreach (var fact in CageEntryContract.Facts)
        {
            Assert.True(CageEntryContract.RuntimeCheckOf(fact) is not null, $"The cage entry contract lets proofs assume {fact}, which nothing checks at run time.");
        }

        // And every kind of fact there is: a fact added to the contract without a check fails here, not in production.
        foreach (var fact in Enum.GetValues<CageEntryFact>())
        {
            Assert.True(CageEntryContract.RuntimeCheckOf(fact) is not null, $"{fact} has no run-time check.");
        }
    }

    [Fact]
    public void EveryFactTheGuardsCheck_IsShownToThrowAtRunTime()
    {
        var guarded = CageEntryContract.Facts.Where(f => CageEntryContract.RuntimeCheckOf(f) == RuntimeEntryCheck.EntryGuard).ToList();
        Assert.NotEmpty(guarded);
        Assert.All(guarded, fact => Assert.True(Scenarios.ContainsKey(fact), $"No run-time scenario for {fact}."));
    }

    public static TheoryData<string> GuardedFacts()
    {
        var data = new TheoryData<string>();
        foreach (var fact in Scenarios.Keys)
        {
            data.Add(fact.ToString());
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(GuardedFacts))]
    public void On_ABrokenEntryFactThrows_NamingThePlaceAndTheFact(string fact)
    {
        var (source, expected) = Scenarios[Enum.Parse<CageEntryFact>(fact)];
        var run = Load(Emit(Compile(source, Symbol)));

        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.Contains(expected, thrown.Because, StringComparison.Ordinal);
        Assert.Contains("which the proof of `Target.", thrown.Because, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(GuardedFacts))]
    public void Off_NothingIsChecked_AndTheGuardsAreTheSameText(string fact)
    {
        var (source, _) = Scenarios[Enum.Parse<CageEntryFact>(fact)];
        var run = Load(Emit(Compile(source)));
        var thrown = Record.Exception(() => run());
        Assert.IsNotType<PreconditionViolationException>(thrown);

        Assert.Equal(GuardFiles(Compile(source)), GuardFiles(Compile(source, Symbol)));
        Assert.Single(GuardFiles(Compile(source)));
    }

    [Theory]
    [MemberData(nameof(GuardedFacts))]
    public async Task On_TheGuardedProgramsPassEveryCheck(string fact)
    {
        var (source, _) = Scenarios[Enum.Parse<CageEntryFact>(fact)];
        var diagnostics = await Analyze(source, Symbol);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void On_GoodValuesPass()
    {
        var run = Load(Emit(Compile(Scenarios[CageEntryFact.Invariant].Source.Replace("new Span(5, 1)", "new Span(1, 5)", StringComparison.Ordinal), Symbol)));
        Assert.Equal(1, run());
    }

    [Fact]
    public void On_PartsAreChecked_ThroughArraysNullablesAndFields()
    {
        const string source = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Span(int Low, int High)
            {
                [Invariant("Low is not above High.")]
                public bool Ordered => Low <= High;
            }
            public sealed class Holder
            {
                public ImmutableArray<Span?> Spans;
            }
            [Verifiable]
            public static partial class Target
            {
                public static int Total(Holder holder)
                {
                    VerifiableEntry.Total(holder);
                    return holder.Spans.Length;
                }
            }
            [Unverifiable]
            public static class Probe
            {
                public static int Run() => Target.Total(new Holder { Spans = ImmutableArray.Create<Span?>(new Span(1, 2), null, new Span(9, 3)) });
            }
            """;
        var run = Load(Emit(Compile(source, Symbol)));

        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.Contains("`holder.Spans[i]` keeps the `[Invariant]` rules of `Span`", thrown.Because, StringComparison.Ordinal);
    }

    [Fact]
    public void On_TheReceiverIsChecked_AndACycleEnds()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            public sealed class Link
            {
                public Link Next = null!;
                public Tag Name = new Tag(1);
            }
            [Verifiable]
            public sealed partial class Walker
            {
                public Link Start = new Link();

                public int Length()
                {
                    VerifiableEntry.Length(this);
                    return Start.Name.Size;
                }
            }
            [Unverifiable]
            public static class Probe
            {
                public static int Run()
                {
                    var a = new Link { Name = new Tag(1) };
                    var b = new Link { Name = new Tag(2), Next = a };
                    a.Next = b;
                    var walker = new Walker { Start = a };
                    var first = walker.Length();
                    b.Name = null!;
                    return first + walker.Length();
                }
            }
            """;
        var run = Load(Emit(Compile(source, Symbol)));

        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.Contains("`this.Start.Next.Name` is not null", thrown.Because, StringComparison.Ordinal);
        Assert.Contains("Walker.Length", thrown.Because, StringComparison.Ordinal);
    }

    [Fact]
    public void On_ARuleThatThrows_DoesNotHold()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Ratio(int Top, int Bottom)
            {
                [Invariant("The ratio is below one.")]
                public bool BelowOne => Top / Bottom < 1;
            }
            [Verifiable]
            public static partial class Target
            {
                public static int Top(Ratio ratio)
                {
                    VerifiableEntry.Top(ratio);
                    return ratio.Top;
                }
            }
            [Unverifiable]
            public static class Probe
            {
                public static int Run() => Target.Top(new Ratio(1, 0));
            }
            """;
        var run = Load(Emit(Compile(source, Symbol)));

        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.IsType<DivideByZeroException>(thrown.InnerException);
    }

    [Fact]
    public async Task On_AProvedMemberWithoutItsGuard_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public static partial class Target
            {
                public static int Measure(Tag text)
                {
                    return text.Size;
                }

                public static int Arrow(Tag text) => text.Size;

                public static int Plain(int value)
                {
                    return value;
                }
            }
            """;
        var on = await Analyze(source, Symbol);
        var ver009 = on.Where(d => d.Id == "VER009").ToList();
        Assert.Equal(2, ver009.Count);
        Assert.Contains(ver009, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Add `VerifiableEntry.Measure(text);` as its first statement", StringComparison.Ordinal));
        Assert.Contains(ver009, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Give it a block body that starts with `VerifiableEntry.Arrow(text);`", StringComparison.Ordinal));

        var off = await Analyze(source);
        Assert.DoesNotContain(off, d => d.Id == "VER009");
    }

    /// <summary>#415: an event initializer and one of a partial property's implementing part run in a primary constructor.</summary>
    [Theory]
    [InlineData("public event System.Action E = null;", "")]
    [InlineData("public partial int P { get; }", "public partial int P { get => field; } = text.Size;")]
    public async Task On_APrimaryConstructorThatRunsAnInitializer_IsVer009(string declaring, string implementing)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public sealed partial class Holder(Tag text)
            {
                {{declaring}}
                public int Size() => text.Size;
            }
            public sealed partial class Holder
            {
                {{implementing}}
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("primary constructor of `Holder`", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_ATypeThatIsNotPartial_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public static class Target
            {
                public static int Measure(Tag text)
                {
                    return text.Size;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("is not declared `partial`", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGuardCallGivenOtherValues_IsVer009_InEveryBuild()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public static partial class Target
            {
                public static int Pick(int first, int second)
                {
                    VerifiableEntry.Pick(second, first);
                    return first;
                }
            }
            """;
        foreach (var symbols in new[] { Array.Empty<string>(), new[] { Symbol } })
        {
            var diagnostics = await Analyze(source, symbols);
            Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("is not the entry guard generated for", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AGuardFileAnotherGeneratorChanged_IsVer009()
    {
        var (source, _) = Scenarios[CageEntryFact.NonNull];
        var compilation = Compile(source, Symbol);
        var guard = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith(EntryGuardEmitter.HintSuffix, StringComparison.Ordinal));
        var text = (await guard.GetTextAsync()).ToString();
        var body = text.Substring(text.IndexOf('\n', StringComparison.Ordinal) + 1).Replace("w.Fail(", "if (false) w.Fail(", StringComparison.Ordinal);
        var tampered = guard.WithChangedText(SourceText.From(Verifiable.Shared.GeneratorOutputMarker.Stamp(body)));
        var changed = compilation.ReplaceSyntaxTree(guard, tampered);

        var diagnostics = await changed.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new EntryGuardAnalyzer()), Options()).GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLeadingGuard_KeepsThePreconditionsAfterIt()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public static partial class Target
            {
                public static int Half(Tag tag, int count)
                {
                    VerifiableEntry.Half(tag, count);
                    Spec.Requires(count > 0, "A count is positive.");
                    Spec.Requires(tag.Size >= 0, "A size is not negative.");
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    return tag.Size / count;
                }

                public static int Caller() => Half(new Tag(2), 0);
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Single(errors);
        Assert.Equal("VER102", errors[0].Id);
        Assert.Contains("A count is positive.", errors[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGuardedMemberIsStillExpandedInContracts()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public static partial class Target
            {
                public static int Same(int value)
                {
                    VerifiableEntry.Same(value);
                    return value;
                }

                public static int Four()
                {
                    Spec.Ensures<int>(r => r == Same(4), "It is four.");
                    return 4;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    private static Func<int> Load(byte[] image)
    {
        var context = new AssemblyLoadContext("entry-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (ctx, name) => name.Name == typeof(Spec).Assembly.GetName().Name ? typeof(Spec).Assembly : null;
        var assembly = context.LoadFromStream(new MemoryStream(image));
        var method = assembly.GetType("Probe")!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
        return () =>
        {
            try
            {
                return (int)method.Invoke(obj: null, parameters: null)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        };
    }

    private static AnalyzerOptions Options() =>
        new(ImmutableArray<AdditionalText>.Empty, AnalyzerTestHarness.GeneratorOptions(NoProperties));

    private static CSharpCompilation Compile(string source, params string[] symbols)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
        var compilation = CSharpCompilation.Create(
            "EntryGuards",
            new[] { CSharpSyntaxTree.ParseText(source, parse, path: "Target.cs") },
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions(NoProperties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        return (CSharpCompilation)updated;
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params string[] symbols) =>
        Compile(source, symbols)
            .WithAnalyzers(
                ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer(), new LinearObligationAnalyzer()),
                Options())
            .GetAllDiagnosticsAsync();

    private static string[] GuardFiles(CSharpCompilation compilation) =>
        compilation.SyntaxTrees.Where(t => t.FilePath.EndsWith(EntryGuardEmitter.HintSuffix, StringComparison.Ordinal))
            .Select(t => t.FilePath + "\n" + t.GetText())
            .ToArray();

    private static byte[] Emit(CSharpCompilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics) + "\n" + string.Join('\n', GuardFiles(compilation)));
        return pe.ToArray();
    }
}
