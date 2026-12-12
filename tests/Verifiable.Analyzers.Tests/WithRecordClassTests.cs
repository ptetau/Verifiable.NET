using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary><c>with</c> on a record class copies every field except the named ones, like on a record struct.</summary>
public class WithRecordClassTests
{
    private static async Task<Diagnostic[]> Analyze(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();

    private static async Task AssertClean(string source)
    {
        var diags = await Analyze(source);
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRejected(string source, string id)
    {
        var diags = await Analyze(source);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(diags.Any(d => d.Id == id),
            $"expected {id}, got:\n" + string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static string Program(string record, string ensures, string body, string param = "T t") => $$"""
        using Verifiable.Contracts;
        namespace Sample;

        {{record}}

        [Verifiable]
        public static class X
        {
            public static T Run({{param}})
            {
                {{ensures}}
                return {{body}};
            }
        }
        """;

    private const string Sealed = "public sealed record T(string Title, int State);";

    [Fact]
    public Task SealedRecordClass_KeepsUnnamedFieldsAndSetsNamed() => AssertClean(Program(Sealed,
        "Spec.Ensures<T>(r => r.Title == t.Title && r.State == 1, \"ok\");", "t with { State = 1 }"));

    [Fact]
    public Task SealedRecordClass_ClaimingNamedFieldUnchanged_IsRefuted() => AssertRejected(Program(Sealed,
        "Spec.Ensures<T>(r => r.State == t.State, \"wrong\");", "t with { State = 1 }"), "VER102");

    [Fact]
    public Task SealedRecordClass_ClaimingNamedFieldKeptValue_IsRefuted() => AssertRejected(Program(Sealed,
        "Spec.Ensures<T>(r => r.Title == \"x\", \"wrong\");", "t with { State = 1 }"), "VER102");

    [Fact]
    public Task SealedRecordClass_EmptyWith_EqualsOriginal() => AssertClean(Program(Sealed,
        "Spec.Ensures<T>(r => r == t, \"same\");", "t with { }"));

    [Fact]
    public Task SealedRecordClass_OriginalIsNotMutated() => AssertClean("""
        using Verifiable.Contracts;
        namespace Sample;

        public sealed record T(string Title, int State);

        [Verifiable]
        public static class X
        {
            public static int Run(T t)
            {
                Spec.Requires(t.State == 5, "five");
                Spec.Ensures<int>(r => r == 5, "original unchanged");
                var u = t with { State = 1 };
                return t.State;
            }
        }
        """);

    [Fact]
    public Task OwnCopyConstructor_IsRefused() => AssertRejected(Program(
        "public sealed record T(string Title, int State) { private T(T o) { Title = \"\"; State = o.State; } }",
        "Spec.Ensures<T>(r => r.Title == t.Title, \"keeps\");", "t with { State = 1 }"), "VER101");

    [Fact]
    public Task NonSealedRecord_IsRefused() => AssertRejected(Program(
        "public record T(string Title, int State);",
        "Spec.Ensures<T>(r => r.Title == t.Title, \"keeps\");", "t with { State = 1 }"), "VER101");

    // A null receiver throws: the receiver must be proved non-null, and here it cannot be (#150; before, VER101).
    [Fact]
    public Task PossiblyNullReceiver_IsRefuted() => AssertRejected(Program(Sealed,
        "Spec.Ensures<T>(r => r.State == 1, \"set\");", "t! with { State = 1 }", "T? t"), "VER102");

    [Fact]
    public Task PossiblyNullReceiver_CheckedForNull_IsProved() => AssertClean(Program(Sealed,
        "Spec.Requires(t != null, \"given\"); Spec.Ensures<T>(r => r.State == 1, \"set\");", "t! with { State = 1 }", "T? t"));

    [Fact]
    public Task InitOnlyPropertyOutsideConstructor_IsReplaced() => AssertClean("""
        using Verifiable.Contracts;
        namespace Sample;

        public sealed record T(int A) { public int B { get; init; } }

        [Verifiable]
        public static class X
        {
            public static T Run(T t)
            {
                Spec.Ensures<T>(r => r.B == 2 && r.A == t.A, "ok");
                return t with { B = 2 };
            }
        }
        """);

    [Fact]
    public Task InitAccessorWithBody_IsNotTrustedAsAPlainField() => AssertRejected("""
        using Verifiable.Contracts;
        namespace Sample;

        public sealed record T(int A)
        {
            private int _c;
            public int C { get => _c; init => _c = value * 2; }
        }

        [Verifiable]
        public static class X
        {
            public static T Run(T t)
            {
                Spec.Ensures<T>(r => r.C == 2, "wrong: the accessor doubles it");
                return t with { C = 2 };
            }
        }
        """, "VER101");

    [Fact]
    public Task InitAccessorWithBody_AssignmentIsNotDropped() => AssertRejected("""
        using Verifiable.Contracts;
        namespace Sample;

        public sealed record T(int A)
        {
            private int _c;
            public int C { get => _c; init => _c = value * 2; }
        }

        [Verifiable]
        public static class X
        {
            public static T Run(T t)
            {
                Spec.Ensures<T>(r => r.C == t.C, "wrong: C is set to 4");
                return t with { C = 2 };
            }
        }
        """, "VER101");

    [Fact]
    public Task RecordStruct_StillWorks() => AssertClean(Program("public readonly record struct T(string Title, int State);",
        "Spec.Ensures<T>(r => r.Title == t.Title && r.State == 1, \"ok\");", "t with { State = 1 }"));

    private static async Task<Diagnostic[]> AnalyzeSmtOnly(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer())).ToArray();

    [Theory]
    [InlineData("public readonly record struct T(int A) { public int B { get; init => field = value < 0 ? 0 : value; } }")]
    [InlineData("public sealed record T(int A) { public int B { get; init => field = value < 0 ? 0 : value; } }")]
    [InlineData("public readonly record struct T(int A) { private readonly int _b; public int B { get => _b; init => _b = value * 2; } }")]
    public async Task With_OnAPropertyWithAHandWrittenAccessor_IsRefused(string record)
    {
        // `with` runs the property's accessor (#131): its write must not be dropped (keyed by a name with no field) or
        // taken for a plain store of the value (a stored property whose `init` changes it). The record is [Verifiable]:
        // an accessor that was not checked is refused before that (#316, HiddenCallTests).
        record = "[Verifiable] " + record;
        var inCode = await AnalyzeSmtOnly($$"""
            using Verifiable.Contracts;
            namespace Sample;
            {{record}}
            [Verifiable]
            public static class X
            {
                public static int Set(T t, int v)
                {
                    Spec.Requires(t != null);
                    Spec.Ensures<int>(r => r == v);
                    return (t with { B = v }).B;
                }
            }
            """.Replace("Spec.Requires(t != null);", record.Contains("record struct") ? "" : "Spec.Requires(t != null);"));
        Assert.True(inCode.Any(d => d.Id == "VER101" && d.GetMessage().Contains("Assigning 'T.B' is not modelled")),
            string.Join("\n", inCode.Select(d => $"{d.Id}: {d.GetMessage()}")));

        if (record.Contains("record struct"))
        {
            // In a contract the `with` is lowered on its own (LowerWithOperation), and refused the same way.
            var inContract = await AnalyzeSmtOnly($$"""
                using Verifiable.Contracts;
                namespace Sample;
                {{record}}
                [Verifiable]
                public static class X
                {
                    public static int Keep(T t, int v)
                    {
                        Spec.Ensures<int>(r => r == (t with { B = v }).B);
                        return v;
                    }
                }
                """);
            Assert.True(inContract.Any(d => d.Id == "VER101" && d.GetMessage().Contains("T.B")),
                string.Join("\n", inContract.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }
    }

    [Fact]
    public Task With_OnAnAutoInitProperty_IsProved() => AssertClean(Program(
        "public sealed record T(int A) { public int B { get; init; } }",
        "Spec.Ensures<T>(r => r.A == t.A && r.B == 5, \"ok\");", "t with { B = 5 }"));
}
