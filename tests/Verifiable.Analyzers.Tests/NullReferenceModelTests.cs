using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>How null of a reference type is modelled and checked (#150).</summary>
public class NullReferenceModelTests
{
    private const string Types = """
        public sealed record BoolFlag(bool Value);
        public sealed record UnitTag;
        public readonly record struct Holder(BoolFlag? Flag);
        """;

    [Fact]
    public async Task NullIsNotOneOfAFiniteRecordsValues()
    {
        // As a constant of the record's sort, null had to be BoolFlag(false) once BoolFlag(true) was built.
        await Check("""
            public static bool Steal(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r);
                var t = new BoolFlag(true);
                if (f == null) return t.Value;
                return f.Value;
            }
            """, "VER102");
    }

    [Fact]
    public async Task ARecordWithNoFieldsIsNotNull()
    {
        await Check("""
            public static bool Fresh()
            {
                Spec.Ensures<bool>(r => r);
                UnitTag? a = new UnitTag();
                return a != null;
            }
            """);
    }

    [Fact]
    public async Task ARecordWithNoFieldsCanStillBeNull()
    {
        await Check("""
            public static bool NeverNull(UnitTag? a)
            {
                Spec.Ensures<bool>(r => r);
                var t = new UnitTag();
                return a == t;
            }
            """, "VER102");
    }

    [Fact]
    public async Task APropertyPatternDoesNotMatchNull()
    {
        await Check("""
            public static bool Matches(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r);
                return f is { };
            }
            """, "VER102");
    }

    [Fact]
    public async Task APropertyPatternMatchesOnlyNonNull()
    {
        await Check("""
            public static bool Matches(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r == (f != null && f.Value));
                return f is { Value: true };
            }
            """);
    }

    [Fact]
    public async Task AReferenceFieldOfADefaultStructIsNull()
    {
        await Check("""
            public static bool DefaultIsNull()
            {
                Spec.Ensures<bool>(r => r);
                Holder h = default;
                return h.Flag == null;
            }
            """);
    }

    private static async Task Check(string methods, string? expected = null)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            #nullable enable
            using Verifiable.Contracts;
            {{Types}}
            [Verifiable]
            public static class C
            {
                {{methods}}
            }
            """, new VerifiableSmtAnalyzer());
        var failures = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER104");
        if (expected is null)
            Assert.Empty(failures);
        else
            Assert.Equal(expected, Assert.Single(failures).Id);
    }
}
