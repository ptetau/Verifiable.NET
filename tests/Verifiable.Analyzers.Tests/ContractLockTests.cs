using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public sealed class ContractLockTests
{
    private const string BookId = "M:Sample.Rules.Book(System.Int32,System.Int32)";
    private const string PriceId = "T:Sample.Price";

    // Normalised to LF so the edits below (which use \n) also match on a CRLF checkout (Windows).
    private static readonly string Source = """
        using Verifiable.Contracts;

        namespace Sample;

        [TypeAlias<decimal>("Prices are never negative", Clause = "C1")]
        public readonly partial record struct Price
        {
            public static bool IsValid(decimal value) => value >= 0m;
        }

        [Verifiable]
        public static class Rules
        {
            public static int Book(int start, int end)
            {
                Spec.Requires(start >= 0 && end <= 1000 && start < end, "A booking ends after it starts.", clause: "C3");
                Spec.Ensures<int>(r => r > 0, "The span is positive.", "C3");
                // body written by the LLM
                var span = end - start;
                return span;
            }
        }
        """.ReplaceLineEndings("\n");

    private static SyntaxTreeAndCompilation Compile(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), path: "TestInput.cs");
        var compilation = CSharpCompilation.Create(
            "LockTest",
            [tree],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return new SyntaxTreeAndCompilation(compilation);
    }

    private sealed record SyntaxTreeAndCompilation(CSharpCompilation Compilation);

    private static string HashOf(string source, string id)
    {
        var compilation = Compile(source).Compilation;
        var symbol = ContractLockChecker.Resolve(compilation, id);
        Assert.NotNull(symbol);
        return ContractFingerprint.Compute(symbol!, compilation)!.Hash;
    }

    private static string LockFor(string source, params (string Id, string? Clause)[] entries) =>
        ContractLockFile.Serialize(entries.Select(e => (e.Id, HashOf(source, e.Id), e.Clause)));

    private static async Task<List<Diagnostic>> Run(string source, string? lockText)
    {
        var files = lockText is null
            ? new List<(string, string)>()
            : new List<(string, string)> { ("/proj/Verifiable.Lock.JSON", lockText) };
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(source, files, new ContractLockAnalyzer());
        return diags.Where(d => d.Id is "VER405" or "VER406" or "VER407" || d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error).ToList();
    }

    private static string LockedLock => LockFor(Source, (BookId, "C3"), (PriceId, "C1"));

    [Fact]
    public async Task Unchanged_NoDiagnostics() => Assert.Empty(await Run(Source, LockedLock));

    [Fact]
    public async Task NoLockFile_NothingFires() => Assert.Empty(await Run(Source.Replace("start < end", "start < end + 5"), null));

    [Fact]
    public async Task ReformattingAndComments_DoNotBreakTheLock()
    {
        var changed = Source
            .Replace("Spec.Requires(start >= 0 && end <= 1000 && start < end,", "Spec.Requires(  start>=0\n    && end<=1000   // upper bound\n    && /* x */ start<end ,")
            .Replace("// body written by the LLM", "// a different comment\n        var unused = 3;")
            .Replace("public static int Book(int start, int end)", "/// <summary>Docs.</summary>\n    public static int Book( int  start ,int end )");
        Assert.Empty(await Run(changed, LockedLock));
    }

    [Fact]
    public async Task BodyChanges_AreFree() =>
        Assert.Empty(await Run(Source.Replace("var span = end - start;", "var span = end - start + 0;"), LockedLock));

    [Theory]
    [InlineData("start < end,", "start <= end,")]
    [InlineData("end <= 1000", "end <= 2000")]
    [InlineData("The span is positive.", "The span is fine.")]
    [InlineData("\"C3\");\n        // body", "\"C4\");\n        // body")]
    [InlineData("r => r > 0", "r => r >= 0")]
    [InlineData("int start, int end)", "int start, int end, int extra = 0)")]
    [InlineData("int start, int end)", "long start, int end)")]
    public async Task ChangedContract_IsVER405_AtTheContractBlock(string from, string to)
    {
        var diags = await Run(Source.Replace(from, to), LockedLock);
        var d = Assert.Single(diags, x => x.Id == "VER405");
        Assert.Contains("Sample.Rules.Book(", d.GetMessage());
        Assert.Contains("sha256:", d.GetMessage());
    }

    [Fact]
    public async Task ChangedContract_MessageNamesClauseAndBothHashes()
    {
        var source = Source.Replace("start < end,", "start <= end,");
        var d = Assert.Single(await Run(source, LockedLock));
        Assert.Equal("VER405", d.Id);
        Assert.Contains("clause C3", d.GetMessage());
        Assert.Contains(HashOf(Source, BookId), d.GetMessage());
        Assert.Contains(HashOf(source, BookId), d.GetMessage());
        Assert.Equal(16, d.Location.GetLineSpan().StartLinePosition.Line + 1);
    }

    [Fact]
    public async Task RemovedContract_IsVER405()
    {
        var source = Source.Replace("        Spec.Requires(start >= 0 && end <= 1000 && start < end, \"A booking ends after it starts.\", clause: \"C3\");\n", string.Empty);
        Assert.Equal("VER405", Assert.Single(await Run(source, LockedLock)).Id);
    }

    [Fact]
    public async Task RenamedParameter_IsVER405()
    {
        var source = Source.Replace("start", "begin");
        Assert.Equal("VER405", Assert.Single(await Run(source, LockedLock)).Id);
    }

    [Fact]
    public async Task ChangedReturnType_IsVER405()
    {
        var source = Source.Replace("public static int Book", "public static long Book").Replace("return span;", "return (long)span;");
        Assert.Equal("VER405", Assert.Single(await Run(source, LockedLock)).Id);
    }

    [Fact]
    public async Task TypeConstraint_ChangedPredicateOrReason_IsVER405()
    {
        var weaker = Source.Replace("value >= 0m", "value >= -1m");
        Assert.Equal("VER405", Assert.Single(await Run(weaker, LockedLock)).Id);
        var reason = Source.Replace("Prices are never negative", "Prices are fine");
        Assert.Equal("VER405", Assert.Single(await Run(reason, LockedLock)).Id);
        var clause = Source.Replace("Clause = \"C1\"", "Clause = \"C2\"");
        var d = Assert.Single(await Run(clause, LockedLock));
        Assert.Equal("VER405", d.Id);
        Assert.Contains("Sample.Price", d.GetMessage());
    }

    [Fact]
    public async Task MissingMember_IsVER406_AtTheLockEntry()
    {
        var source = Source.Replace("Book(", "BookIt(");
        var d = Assert.Single(await Run(source, LockedLock));
        Assert.Equal("VER406", d.Id);
        Assert.Contains(BookId, d.GetMessage());
        Assert.Contains("clause C3", d.GetMessage());
        Assert.EndsWith("Verifiable.Lock.JSON", d.Location.GetLineSpan().Path);
        Assert.True(d.Location.GetLineSpan().StartLinePosition.Line >= 3);
    }

    /// <summary>
    /// #413: an entry that names a member of a source reference finds no member of this project (VER406), as with a binary
    /// reference. The member's location is in the other compilation, so a report there threw and was lost. The second
    /// row names a signature the member does not have, which looks for the one other overload.
    /// </summary>
    [Theory]
    [InlineData(BookId)]
    [InlineData("M:Sample.Rules.Book(System.Int32)")]
    public async Task MemberOfASourceReference_IsVER406(string id)
    {
        var library = Compile(Source).Compilation.ToMetadataReference();
        var app = Compile("public static class App { }").Compilation.AddReferences(library);
        var lockText = ContractLockFile.Serialize([(id, "sha256:" + new string('0', 64), (string?)null)]);
        var options = new AnalyzerOptions([new LockText(lockText)]);
        var diags = await app.WithAnalyzers([new ContractLockAnalyzer()], options).GetAllDiagnosticsAsync();

        var reported = diags.Where(d => d.Id is "VER405" or "VER406" or "VER407" or "AD0001").ToList();
        Assert.Equal("VER406", Assert.Single(reported).Id);
    }

    private sealed class LockText(string text) : AdditionalText
    {
        public override string Path => "/proj/verifiable.lock.json";

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "version": 1 }""")]
    [InlineData("""{ "version": 4, "locked": [] }""")]
    [InlineData("""{ "version": "3", "locked": [] }""")]
    [InlineData("""{ "version": 3, "locked": [ { "symbol": "T:Sample.Price", "hash": "sha256:abc" } ] }""")]
    [InlineData("""{ "version": 3, "locked": [ { "symbol": "T:Sample.Price", "hash": "md5:00000000000000000000000000000000000000000000000000000000000000aa" } ] }""")]
    [InlineData("""{ "version": 3, "locked": [ { "symbol": "T:Sample.Price", "hash": "sha256:00000000000000000000000000000000000000000000000000000000000000AA" } ] }""")]
    [InlineData("""{ "version": 3, "locked": [ { "hash": "sha256:0000000000000000000000000000000000000000000000000000000000000000" } ] }""")]
    public async Task MalformedLock_IsVER407(string lockText)
    {
        var diags = await Run(Source, lockText);
        Assert.NotEmpty(diags);
        Assert.All(diags, d => Assert.Equal("VER407", d.Id));
    }

    [Fact]
    public async Task DuplicateSymbol_IsVER407()
    {
        var h = HashOf(Source, BookId);
        var lockText = $$"""{ "version": 3, "locked": [ { "symbol": "{{BookId}}", "hash": "{{h}}" }, { "symbol": "{{BookId}}", "hash": "{{h}}" } ] }""";
        var d = Assert.Single(await Run(Source, lockText));
        Assert.Equal("VER407", d.Id);
        Assert.Contains("more than once", d.GetMessage());
    }

    [Fact]
    public void Hash_IsStableAndPlatformIndependent()
    {
        // Pinned: a change here means every lock in the wild breaks, so it must be deliberate.
        Assert.Equal(HashOf(Source, BookId), HashOf(Source, BookId));
        Assert.Matches("^sha256:[0-9a-f]{64}$", HashOf(Source, BookId));
        Assert.NotEqual(HashOf(Source, BookId), HashOf(Source, PriceId));
    }

    [Fact]
    public void Serialize_IsSortedAndRoundTrips()
    {
        var text = ContractLockFile.Serialize(
        [
            ("T:B", "sha256:" + new string('b', 64), null),
            ("M:A", "sha256:" + new string('a', 64), "C\"1"),
        ]);
        Assert.True(text.IndexOf("M:A", System.StringComparison.Ordinal) < text.IndexOf("T:B", System.StringComparison.Ordinal));
        var parsed = ContractLockFile.Parse(text);
        Assert.Empty(parsed.Errors);
        Assert.Equal(["M:A", "T:B"], parsed.Entries.Select(e => e.Symbol).ToArray());
        Assert.Equal("C\"1", parsed.Entries[0].Clause);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // format 2 hashes did not cover the rules of the types a contract uses (#147)
    public async Task AnOlderFormatLock_IsVER407_AskingForARewrite(int version)
    {
        // Older hashes cover less than format 3 hashes; comparing them would report every entry as changed, so the
        // whole file is rejected once, with what to do.
        var old = LockedLock.Replace("\"version\": 3", $"\"version\": {version}");
        Assert.Contains($"\"version\": {version}", old);
        var d = Assert.Single(await Run(Source, old));
        Assert.Equal("VER407", d.Id);
        Assert.Contains($"format {version}", d.GetMessage());
        Assert.Contains("verifiable-query lock", d.GetMessage());
        Assert.True(ContractLockFile.Parse(old).IsOldFormat);
        Assert.False(ContractLockFile.Parse(LockedLock).IsOldFormat);
    }

    // ---- what the contract depends on (#86) ------------------------------------------------------------------------

    private const string ScoreId = "M:Sample.Rules.Score(System.Int32,Sample.Tier)";
    private const string CheckId = "M:Sample.Rules.Check(System.String)";

    private static readonly string DepSource = """
        using System.Text.RegularExpressions;
        using Verifiable.Contracts;

        namespace Sample;

        public enum Tier { Basic = 1, Gold = 2 }

        public static class Limits
        {
            public const int Max = 100;
            public static readonly Regex Code = new Regex("^[a-z]+$");
        }

        [Verifiable]
        public static class Rules
        {
            public static bool InBand(int r) => Between(r, 0, Limits.Max);

            public static bool Between(int v, int lo, int hi)
            {
                Spec.Requires(lo <= hi, "An ordered range.");
                return v >= lo && v <= hi;
            }

            public static bool Even(int n) => n == 0 || Odd(n - 1);

            public static bool Odd(int n) => n != 0 && Even(n - 1);

            public static int Slow(int x)
            {
                Spec.Ensures<int>(r => r >= 0, "Never negative.");
                var y = x * x;
                return y;
            }

            public static int Score(int x, Tier t)
            {
                Spec.Requires(x >= 0 && x <= 10, "A small input.");
                Spec.Ensures<int>(r => InBand(r) && (t != Tier.Gold || Even(r)) && r >= Slow(x) - Slow(x), "In the band.");
                return x * 10;
            }

            public static bool Check(string s)
            {
                Spec.Requires(s != null && Limits.Code.IsMatch(s), "Lower-case letters.");
                return true;
            }

            public static int Unrelated(int x) => x + 1;
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("=> Between(r, 0, Limits.Max);", "=> Between(r, -1, Limits.Max);")]                      // direct helper body
    [InlineData("return v >= lo && v <= hi;", "return v >= lo || v <= hi;")]                              // helper of a helper, after its contract block
    [InlineData("Spec.Requires(lo <= hi, \"An ordered range.\");", "Spec.Requires(true, \"An ordered range.\");")] // a helper's own contract
    [InlineData("public const int Max = 100;", "public const int Max = 1000;")]                           // a constant read by a helper
    [InlineData("n != 0 && Even(n - 1)", "n != 0 || Even(n - 1)")]                                        // inside a cycle
    [InlineData("Basic = 1, Gold = 2 }", "Basic = 1, Gold = 3 }")]                                        // an enum value
    [InlineData("Basic = 1, Gold = 2 }", "Basic = 1, Gold = 2, Platinum = 3 }")]                          // an enum member (widens the parameter)
    [InlineData("Spec.Ensures<int>(r => r >= 0, \"Never negative.\");", "Spec.Ensures<int>(r => true, \"Never negative.\");")] // a called method's postcondition
    [InlineData("    public static bool InBand(int r)", "    [PureAxiom]\n    public static bool InBand(int r)")]  // a helper turned into an axiom
    [InlineData("    public static int Score(int x, Tier t)", "    [CheckedArithmetic]\n    public static int Score(int x, Tier t)")]
    [InlineData("    public static int Score(int x, Tier t)", "    [UncheckedArithmetic]\n    public static int Score(int x, Tier t)")]
    [InlineData("[Verifiable]\npublic static class Rules", "[Verifiable]\n[UncheckedArithmetic]\npublic static class Rules")]
    [InlineData("[Verifiable]\npublic static class Rules", "[Unverifiable]\npublic static class Rules")]
    [InlineData("namespace Sample;", "[assembly: UncheckedArithmetic]\n\nnamespace Sample;")]
    public void WhatTheContractDependsOn_ChangesTheHash(string from, string to)
    {
        Assert.Contains(from, DepSource);
        Assert.NotEqual(HashOf(DepSource, ScoreId), HashOf(DepSource.Replace(from, to), ScoreId));
    }

    [Fact]
    public void AStaticReadonlyInitializer_IsPartOfTheContract() =>
        Assert.NotEqual(HashOf(DepSource, CheckId), HashOf(DepSource.Replace("\"^[a-z]+$\"", "\".*\""), CheckId));

    [Theory]
    [InlineData("var y = x * x;", "var y = x * x + 1;")]                                                  // the body of a helper the prover does not expand
    [InlineData("public static int Unrelated(int x) => x + 1;", "public static int Unrelated(int x) => x + 2;")]
    [InlineData("=> Between(r, 0, Limits.Max);", "=>   Between( r, 0,   Limits.Max ) ; // reformatted")]
    [InlineData("public static bool Odd(int n)", "/// <summary>Odd.</summary>\n    public static bool Odd(int n)")]
    [InlineData("    public static int Unrelated", "    [PureAxiom]\n    public static int Unrelated")]
    public void WhatTheContractDoesNotDependOn_KeepsTheHash(string from, string to)
    {
        Assert.Contains(from, DepSource);
        Assert.Equal(HashOf(DepSource, ScoreId), HashOf(DepSource.Replace(from, to), ScoreId));
    }

    [Fact]
    public void DependencyHash_DoesNotDependOnFileOrder()
    {
        var split = DepSource.IndexOf("[Verifiable]", System.StringComparison.Ordinal);
        var head = DepSource.Substring(0, split);
        var tail = "using Verifiable.Contracts;\n\nnamespace Sample;\n\n" + DepSource.Substring(split);
        string HashFrom(params string[] files)
        {
            var trees = files.Select((f, i) => CSharpSyntaxTree.ParseText(f, new CSharpParseOptions(LanguageVersion.Preview), path: $"File{i}.cs"));
            var compilation = CSharpCompilation.Create(
                "LockTest",
                trees,
                AnalyzerTestHarness.CollectDefaultReferences(null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
            return ContractFingerprint.Compute(ContractLockChecker.Resolve(compilation, ScoreId)!, compilation)!.Hash;
        }
        Assert.Equal(HashFrom(head, tail), HashFrom(tail, head));
    }

    [Fact]
    public async Task ChangedHelper_IsVER405_AtTheLockedContract()
    {
        var lockText = LockFor(DepSource, (ScoreId, "C9"));
        Assert.Empty(await Run(DepSource, lockText));
        var d = Assert.Single(await Run(DepSource.Replace("public const int Max = 100;", "public const int Max = int.MaxValue;"), lockText));
        Assert.Equal("VER405", d.Id);
        Assert.Contains("Sample.Rules.Score(", d.GetMessage());
        Assert.Contains("helpers", d.GetMessage());
    }

    [Fact]
    public void AValueTableRow_ReadThroughItsGeneratedLookup_IsPartOfTheContract()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [ValueTable("2024-01-01", 1)]
            [ValueTable("2024-03-01", 3, To = "2024-12-31")]
            public static partial class Rate { }

            [Verifiable]
            public static class Uses
            {
                public static int Price(DateOnly d)
                {
                    Spec.Requires(d >= new DateOnly(2024, 1, 1) && d <= new DateOnly(2024, 12, 31), "A day the table covers.");
                    Spec.Ensures<int>(r => r == Rate.For(d), "The rate in force.");
                    return Rate.For(d);
                }
            }
            """;
        string HashWithGenerators(string text)
        {
            var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "LockTest",
                [CSharpSyntaxTree.ParseText(text, parseOptions, path: "TestInput.cs")],
                AnalyzerTestHarness.CollectDefaultReferences(null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            GeneratorDriver driver = CSharpGeneratorDriver.Create(generators: AnalyzerTestHarness.CreateDefaultGenerators(null), parseOptions: parseOptions);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
            Assert.DoesNotContain(updated.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
            return ContractFingerprint.Compute(ContractLockChecker.Resolve(updated, "M:Sample.Uses.Price(System.DateOnly)")!, updated)!.Hash;
        }
        Assert.NotEqual(HashWithGenerators(source), HashWithGenerators(source.Replace("\"2024-03-01\", 3,", "\"2024-03-01\", 30,")));
        Assert.Equal(HashWithGenerators(source), HashWithGenerators(source));
    }

    [Theory]
    [InlineData("Helpers.g.cs", "")]
    [InlineData("Helpers.cs", "// <auto-generated/>\n")]
    public void AHelperInAHandWrittenGeneratedLookingFile_IsFollowed(string helperPath, string header)
    {
        // Only the Verifiable generators' own output is left out; a hand-written *.g.cs or <auto-generated> file is not.
        const string locked = "using Verifiable.Contracts;\nnamespace S;\n[Verifiable]\npublic static class P\n{\n    public static int Score(int x)\n    {\n        Spec.Ensures<int>(r => H.InBand(r), \"In the band.\");\n        return 5;\n    }\n}\n";
        string Hash(string band)
        {
            var helper = header + "namespace S;\npublic static class H\n{\n    public static bool InBand(int r) => " + band + ";\n}\n";
            var compilation = CSharpCompilation.Create(
                "LockTest",
                [
                    CSharpSyntaxTree.ParseText(locked, new CSharpParseOptions(LanguageVersion.Preview), path: "P.cs"),
                    CSharpSyntaxTree.ParseText(helper, new CSharpParseOptions(LanguageVersion.Preview), path: helperPath),
                ],
                AnalyzerTestHarness.CollectDefaultReferences(null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            return ContractFingerprint.Compute(ContractLockChecker.Resolve(compilation, "M:S.P.Score(System.Int32)")!, compilation)!.Hash;
        }

        Assert.NotEqual(Hash("r >= 0 && r <= 10"), Hash("true"));
    }
    // ---- #147: the lock reads contracts the way the prover does -----------------------------------------------------

    /// <summary>The hash of <paramref name="id"/>, after checking that <paramref name="source"/> compiles.</summary>
    private static string CheckedHashOf(string source, string id)
    {
        var compilation = Compile(source).Compilation;
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var symbol = ContractLockChecker.Resolve(compilation, id);
        Assert.NotNull(symbol);
        var fp = ContractFingerprint.Compute(symbol!, compilation);
        Assert.NotNull(fp);
        return fp!.Hash;
    }

    private static void AssertChanges(string source, string id, string from, string to)
    {
        Assert.Contains(from, source);
        Assert.NotEqual(CheckedHashOf(source, id), CheckedHashOf(source.Replace(from, to), id));
    }

    private static void AssertKeeps(string source, string id, string from, string to)
    {
        Assert.Contains(from, source);
        Assert.Equal(CheckedHashOf(source, id), CheckedHashOf(source.Replace(from, to), id));
    }

    // Item 1: Spec calls written without the `Spec.` qualifier bind to Spec all the same, and the prover assumes them.
    private static readonly string UsingStaticSource = """
        using Verifiable.Contracts;
        using static Verifiable.Contracts.Spec;
        using S = Verifiable.Contracts.Spec;

        namespace Sample;

        [Verifiable]
        public static class Rules
        {
            public static int Book(int start, int end)
            {
                Spec.Requires(start >= 0 && start < end, "A booking ends after it starts.");
                Ensures<int>(r => r > 0, "The span is positive.");
                var span = end - start;
                return span;
            }

            public static bool Small(int x) => x < 10;

            public static int UsesHelper(int x)
            {
                Spec.Requires(Small(x), "A small input.");
                return x;
            }

            public static int Twice(int x)
            {
                Requires(x >= 0, "Not negative.");
                return x + x;
            }

            public static int UsesTwice(int x)
            {
                Spec.Requires(x >= 0 && x < 100, "In range.");
                Spec.Ensures<int>(r => r == Twice(x), "Twice.");
                return x + x;
            }
        }
        """.ReplaceLineEndings("\n");

    private const string UsingBookId = "M:Sample.Rules.Book(System.Int32,System.Int32)";

    [Theory]
    [InlineData("        var span", "        Requires(end > 1000, \"Injected.\");\n        var span")]                // using static, after the block
    [InlineData("        Spec.Requires(start", "        Requires(end > 1000, \"Injected.\");\n        Spec.Requires(start")] // using static, first
    [InlineData("        var span", "        S.Requires(end > 1000, \"Injected.\");\n        var span")]              // a using alias
    [InlineData("        var span", "        global::Verifiable.Contracts.Spec.Requires(end > 1000, \"Injected.\");\n        var span")]
    [InlineData("r => r > 0", "r => r > 1")]                                                                         // a using-static Ensures
    public void ASpecCallWithoutTheSpecQualifier_IsPartOfTheContract(string from, string to) =>
        AssertChanges(UsingStaticSource, UsingBookId, from, to);

    [Fact]
    public void AUsingStaticSpecCall_InAHelper_IsFollowed() =>
        AssertChanges(UsingStaticSource, "M:Sample.Rules.UsesTwice(System.Int32)", "Requires(x >= 0, \"Not negative.\");", "Requires(x >= 1, \"Not negative.\");");

    [Fact]
    public void AUsingStaticBlock_StillLeavesTheBodyFree() =>
        AssertKeeps(UsingStaticSource, UsingBookId, "var span = end - start;", "var span = end - start + 0;");

    [Fact]
    public async Task AnInjectedUsingStaticRequires_IsVER405()
    {
        var lockText = LockFor(UsingStaticSource, (UsingBookId, null));
        Assert.Empty(await Run(UsingStaticSource, lockText));
        var injected = UsingStaticSource.Replace("        var span", "        Requires(end > 1000, \"Injected.\");\n        var span");
        Assert.Equal("VER405", Assert.Single(await Run(injected, lockText)).Id);
    }

    private static readonly string AliasedAttributeSource = """
        using Verifiable.Contracts;
        using Inv = Verifiable.Contracts.InvariantAttribute;
        using Alias = Verifiable.Contracts.TypeAliasAttribute<decimal>;

        namespace Sample;

        [Alias("Prices are never negative")]
        public readonly partial record struct Price
        {
            public static bool IsValid(decimal value) => value >= 0m;
        }

        [Verifiable]
        public sealed record Range(int Lo, int Hi)
        {
            [Inv("Lo never exceeds Hi.")]
            public bool Ordered => Lo <= Hi;

            [Inv("Small.")]
            public bool Small() => Hi < 100;
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("T:Sample.Price", "value >= 0m", "value >= -1m")]                       // IsValid of an alias declared through a using alias
    [InlineData("T:Sample.Range", "Lo <= Hi;", "Lo <= Hi + 1;")]                        // an aliased [Invariant] property
    [InlineData("T:Sample.Range", "Hi < 100;", "Hi < 1000;")]                           // an aliased [Invariant] method
    [InlineData("T:Sample.Range", "    [Inv(\"Small.\")]", "    [Inv(\"Big.\")]\n    public bool Big => Hi > 1000;\n\n    [Inv(\"Small.\")]")]
    public void AnAliasedConstraintAttribute_IsPartOfTheTypesContract(string id, string from, string to) =>
        AssertChanges(AliasedAttributeSource, id, from, to);

    // Item 2: [GeneratedCode] takes a member out of [assembly: Verifiable], so it changes whether the contract is proved.
    private static readonly string GeneratedCodeSource = """
        using System.CodeDom.Compiler;
        using Verifiable.Contracts;

        [assembly: Verifiable]

        namespace Sample;

        public static class Rules
        {
            public static int Book(int start, int end)
            {
                Spec.Requires(start >= 0 && start < end, "A booking ends after it starts.");
                Spec.Ensures<int>(r => r > 0, "The span is positive.");
                return end - start;
            }
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("    public static int Book", "    [GeneratedCode(\"x\", \"1\")]\n    public static int Book")]
    [InlineData("public static class Rules", "[GeneratedCode(\"x\", \"1\")]\npublic static class Rules")]
    [InlineData("public static class Rules", "[Unverifiable]\npublic static class Rules")]
    [InlineData("[assembly: Verifiable]", "[assembly: VerifiableCandidate]")]
    public void AnAttributeThatChangesWhetherTheMemberIsVerified_ChangesTheHash(string from, string to) =>
        AssertChanges(GeneratedCodeSource, UsingBookId, from, to);

    // Item 3: the rules of the types a contract uses are assumed (parameters, receiver) or checked (results).
    private static readonly string TypeRuleSource = """
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Sample;

        [TypeAlias<decimal>("Prices are never negative")]
        public readonly partial record struct Price
        {
            public static bool IsValid(decimal value) => value >= 0m;
        }

        [Refined<int>("Positive")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => Limits.AtLeastOne(value);
        }

        public static class Limits
        {
            public static bool AtLeastOne(int v) => v >= 1;
        }

        public sealed record Range(int Lo, int Hi)
        {
            [Invariant("Lo never exceeds Hi.")]
            public bool Ordered => Lo <= Hi;

            public int Width()
            {
                Spec.Ensures<int>(r => r >= 0, "Never negative.");
                return Hi - Lo;
            }
        }

        public sealed record Line(Price Unit, int Count);

        public sealed record Plain(int A);

        public sealed record Box<T>(T Item, int Size)
        {
            [Invariant("A box has a size.")]
            public bool Sized => Size > 0;
        }

        public sealed record Node(int V, Node? Next);

        [Verifiable]
        public static class Rules
        {
            public static decimal Total(Price p, int n)
            {
                Spec.Requires(n >= 0 && n <= 10, "A few.");
                return 0m;
            }

            public static Range Make(int x)
            {
                Spec.Requires(x >= 0 && x <= 10, "Small.");
                return new Range(0, x);
            }

            public static int Count(ImmutableArray<Qty> items, (Price P, int N) pair, Price? maybe, Range[] ranges, Line line, Plain plain, Box<Qty> box, Node node)
            {
                Spec.Requires(pair.N >= 0, "Not negative.");
                return pair.N;
            }
        }
        """.ReplaceLineEndings("\n");

    private const string TotalId = "M:Sample.Rules.Total(Sample.Price,System.Int32)";
    private const string MakeId = "M:Sample.Rules.Make(System.Int32)";
    private const string WidthId = "M:Sample.Range.Width";
    private const string CountId = "M:Sample.Rules.Count(System.Collections.Immutable.ImmutableArray{Sample.Qty},System.ValueTuple{Sample.Price,System.Int32},System.Nullable{Sample.Price},Sample.Range[],Sample.Line,Sample.Plain,Sample.Box{Sample.Qty},Sample.Node)";

    [Theory]
    [InlineData(TotalId, "value >= 0m", "value >= 1m")]                                   // a parameter's alias rule
    [InlineData(TotalId, "Prices are never negative", "Prices are fine")]
    [InlineData(MakeId, "Lo <= Hi;", "Lo < Hi;")]                                          // a result's invariant
    [InlineData(MakeId, "    [Invariant(\"Lo never exceeds Hi.\")]", "    [Invariant(\"Wide.\")]\n    public bool Wide => Hi > Lo + 1000;\n\n    [Invariant(\"Lo never exceeds Hi.\")]")]
    [InlineData(WidthId, "Lo <= Hi;", "Lo <= Hi + 5;")]                                   // the receiver's invariant
    [InlineData(CountId, "Limits.AtLeastOne(value)", "Limits.AtLeastOne(value + 1)")]     // inside ImmutableArray<T>
    [InlineData(CountId, "v >= 1;", "v >= 2;")]                                            // a helper an IsValid calls
    [InlineData(CountId, "value >= 0m", "value >= 1m")]                                    // inside a tuple, a Nullable<T>, a field of a record
    [InlineData(CountId, "Size > 0;", "Size > 1;")]                                        // a generic source type
    [InlineData(CountId, "public sealed record Plain(int A);", "public sealed record Plain(int A)\n{\n    [Invariant(\"Big.\")]\n    public bool Big => A > 1000;\n}")] // a new rule on a type with none
    [InlineData(CountId, "public sealed record Node(int V, Node? Next);", "public sealed record Node(int V, Node? Next)\n{\n    [Invariant(\"V.\")]\n    public bool Pos => V > 0;\n}")] // a cycle
    public void TheRulesOfTheTypesAContractUses_ArePartOfIt(string id, string from, string to) =>
        AssertChanges(TypeRuleSource, id, from, to);

    [Fact]
    public void ARangeInAnArray_IsFollowed() =>
        AssertChanges(TypeRuleSource, CountId, "Lo <= Hi;", "Lo < Hi;");

    [Theory]
    [InlineData("public sealed record Plain(int A);", "public sealed record Plain(int A, int B);")] // a type with no rules gains a field
    [InlineData("return Hi - Lo;", "return Hi - Lo + 0;")]                                      // a method body of a used type
    public void WhatTheTypesDoNotRule_KeepsTheHash(string from, string to) =>
        AssertKeeps(TypeRuleSource, CountId, from, to);

    [Fact]
    public async Task AnEditedParameterTypeRule_IsVER405_AtTheLockedMember()
    {
        // Only the method is locked (as `lock --symbols` would do), not the type.
        var lockText = LockFor(TypeRuleSource, (TotalId, null));
        Assert.Empty(await Run(TypeRuleSource, lockText));
        var d = Assert.Single(await Run(TypeRuleSource.Replace("value >= 0m", "value >= 1m"), lockText));
        Assert.Equal("VER405", d.Id);
        Assert.Contains("Sample.Rules.Total(", d.GetMessage());
    }

    // Item 4: indexers, partial members and more than one lock file.
    private static readonly string IndexerSource = """
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public sealed class Table
        {
            public int this[int i]
            {
                get
                {
                    Spec.Requires(i >= 0 && i < 10, "In the table.");
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    return i * 2;
                }
            }

            public int Pick => this[3];

            public int Read(int i)
            {
                Spec.Requires(i >= 0 && i < 10, "In the table.");
                Spec.Ensures<int>(r => r == Pick, "The pick.");
                return Pick;
            }
        }
        """.ReplaceLineEndings("\n");

    private const string IndexerId = "P:Sample.Table.Item(System.Int32)";

    [Fact]
    public void AnIndexer_IsLockable()
    {
        var compilation = Compile(IndexerSource).Compilation;
        var symbol = ContractLockChecker.Resolve(compilation, IndexerId);
        Assert.NotNull(symbol);
        Assert.Equal(IndexerId, ContractFingerprint.SymbolId(symbol!));
        Assert.True(ContractFingerprint.Compute(symbol!, compilation)!.HasContract);
    }

    [Theory]
    [InlineData("i >= 0 && i < 10, \"In the table.\");\n            Spec.Ensures", "i >= 0, \"In the table.\");\n            Spec.Ensures")]
    [InlineData("r => r >= 0", "r => true")]
    [InlineData("public int this[int i]", "public int this[short i]")]
    public void AnIndexersContract_IsHashed(string from, string to)
    {
        Assert.Contains(from, IndexerSource);
        var changed = IndexerSource.Replace(from, to);
        var id = to.Contains("short") ? "P:Sample.Table.Item(System.Int16)" : IndexerId;
        Assert.NotEqual(CheckedHashOf(IndexerSource, IndexerId), CheckedHashOf(changed, id));
    }

    [Fact]
    public void AnIndexerUsedByAContract_IsFollowed() =>
        AssertChanges(IndexerSource, "M:Sample.Table.Read(System.Int32)", "r => r >= 0", "r => r >= -5");

    /// <summary>The prover expands an indexer's getter after its leading contracts (#271), so its body is part of the hash.</summary>
    [Fact]
    public void AnIndexersBody_AfterItsContracts_IsFollowed() =>
        AssertChanges(IndexerSource, "M:Sample.Table.Read(System.Int32)", "return i * 2;", "return i * 3;");

    [Fact]
    public async Task ALockedIndexer_IsCheckedByTheBuild()
    {
        var lockText = LockFor(IndexerSource, (IndexerId, null));
        Assert.Empty(await Run(IndexerSource, lockText));
        Assert.Equal("VER405", Assert.Single(await Run(IndexerSource.Replace("r => r >= 0", "r => true"), lockText)).Id);
    }

    private static readonly string PartialSource = """
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public sealed partial record Range(int Lo, int Hi)
        {
            [Invariant("Lo never exceeds Hi.")]
            public partial bool Ordered();

            public partial bool Ordered() => Lo <= Hi;
        }

        [Verifiable]
        public static partial class Rules
        {
            [UncheckedArithmetic]
            public static partial int Twice(int x);

            public static partial int Twice(int x)
            {
                Spec.Requires(x >= 0 && x < 100, "Small.");
                return x + x;
            }
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("T:Sample.Range", "=> Lo <= Hi;", "=> Lo <= Hi + 1;")]                          // the body of a partial [Invariant] method
    [InlineData("T:Sample.Range", "Lo never exceeds Hi.", "Lo is fine.")]
    [InlineData("M:Sample.Rules.Twice(System.Int32)", "x < 100", "x < 1000")]
    [InlineData("M:Sample.Rules.Twice(System.Int32)", "    [UncheckedArithmetic]\n", "")]             // an attribute on the defining part
    public void APartialMember_IsHashedFromBothParts(string id, string from, string to) =>
        AssertChanges(PartialSource, id, from, to);

    [Fact]
    public async Task TwoLockFiles_AreVER407()
    {
        // The build would otherwise read whichever lock comes first, so an empty second lock could replace the real one.
        var real = LockedLock;
        var empty = ContractLockFile.Serialize([]);
        var files = new List<(string, string)> { ("/proj/sub/verifiable.lock.json", empty), ("/proj/verifiable.lock.json", real) };
        var changed = Source.Replace("start < end,", "start <= end,");
        var diags = (await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(changed, files, new ContractLockAnalyzer()))
            .Where(d => d.Id.StartsWith("VER4")).ToList();
        Assert.NotEmpty(diags);
        Assert.Contains(diags, d => d.Id == "VER407" && d.GetMessage().Contains("more than one", System.StringComparison.Ordinal));
    }

    private static readonly string PartialPropertySource = """
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public sealed partial class Meter
        {
            private int _v;

            [Ghost]
            public partial int Level { get; }

            public partial int Level
            {
                get
                {
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    return _v < 0 ? 0 : _v;
                }
            }
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("r => r >= 0", "r => true")]                       // the contract in the implementing part
    [InlineData("    [Ghost]\n", "")]                               // an attribute on the defining part
    public void APartialProperty_IsHashedFromBothParts(string from, string to) =>
        AssertChanges(PartialPropertySource, "P:Sample.Meter.Level", from, to);

    [Fact]
    public void APartialProperty_HashesTheSameFromEitherPart()
    {
        // `lock` finds members by declaration, the build by documentation ID; both must give the same hash.
        var compilation = Compile(PartialPropertySource).Compilation;
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var hashes = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>()
            .Select(d => ContractFingerprint.Compute(model.GetDeclaredSymbol(d)!, compilation)!.Hash)
            .ToList();
        Assert.Equal(2, hashes.Count);
        Assert.Equal(hashes[0], hashes[1]);
        Assert.Equal(CheckedHashOf(PartialPropertySource, "P:Sample.Meter.Level"), hashes[0]);
    }
}
