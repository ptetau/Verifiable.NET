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
}
