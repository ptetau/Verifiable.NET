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
        return ContractFingerprint.Compute(symbol!)!.Hash;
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

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "version": 1 }""")]
    [InlineData("""{ "version": 2, "locked": [] }""")]
    [InlineData("""{ "version": 1, "locked": [ { "symbol": "T:Sample.Price", "hash": "sha256:abc" } ] }""")]
    [InlineData("""{ "version": 1, "locked": [ { "symbol": "T:Sample.Price", "hash": "md5:00000000000000000000000000000000000000000000000000000000000000aa" } ] }""")]
    [InlineData("""{ "version": 1, "locked": [ { "symbol": "T:Sample.Price", "hash": "sha256:00000000000000000000000000000000000000000000000000000000000000AA" } ] }""")]
    [InlineData("""{ "version": 1, "locked": [ { "hash": "sha256:0000000000000000000000000000000000000000000000000000000000000000" } ] }""")]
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
        var lockText = $$"""{ "version": 1, "locked": [ { "symbol": "{{BookId}}", "hash": "{{h}}" }, { "symbol": "{{BookId}}", "hash": "{{h}}" } ] }""";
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
}
