using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The prover assumes a fact of an incoming value only where the entry check (VER008 and the run-time guard) enforces it:
/// the payload of a <c>Result</c> (#403), and the parts of a value down to the depth the entry check walks (#402). Each
/// witness is a whole program: code that is not proved passes a bad value into a proved reader, which the build must refuse.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string Declarations = """
        #nullable enable
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [Verifiable] public sealed record Square(int Size);
        [TypeAlias<int>("Positive.")] public readonly partial record struct PosInt { public static bool IsValid(int value) => value > 0; }
        [Verifiable] public sealed record Account(int Balance) { [Invariant("Not negative.")] public bool NonNegative => Balance >= 0; }
        [Verifiable] public enum Color { Red = 1, Green = 2 }

        """;

    /// <summary>The errors of a whole build of <paramref name="source"/> with the inbound boundary enforced, as (id, message).</summary>
    private static async Task<(string Id, string Message)[]> Build(string source)
    {
        var options = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, AnalyzerTestHarness.GeneratorOptions(InboundBoundaryCrossingTests.EnforceOpts));
        var diagnostics = await Compile(source)
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer(), new InboundBoundaryAnalyzer()), options)
            .GetAllDiagnosticsAsync().ConfigureAwait(false);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Id, Message: d.GetMessage(CultureInfo.InvariantCulture))).ToArray();
        Assert.DoesNotContain(errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id is "AD0001" or "VER104");
        return errors;
    }

    private static string Shown((string Id, string Message)[] errors) => string.Join('\n', errors.Select(e => e.Id + " " + e.Message));

    private static string Reader(string parameterType, string body, string probe = "") => Declarations + $$"""
        [Verifiable]
        public static partial class Target
        {
            public static int Read({{parameterType}} r)
            {
                VerifiableEntry.Read(r);
                Spec.Ensures<int>(x => x >= int.MinValue, "Any.");
                {{body}}
            }
        }
        {{probe}}
        """;

    private static string Passing(string value) => $$"""
        public static class Probe
        {
            public static int Run() => Target.Read({{value}});
        }
        """;

    private const string ReadsSuccess = "return r.IsSuccess ? r.Value.Size : 0;";

    /// <summary>#403, the witness: the reader is proved, so the build refuses the caller that is not.</summary>
    [Fact]
    public async Task ResultPayload_NullPassedByUnprovedCode_IsVer008_AndTheGuardThrows()
    {
        var source = Reader("Result<Square, string>", ReadsSuccess, Passing("Result<Square?, string>.Ok(null)!"));
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Length == 1 && string.Equals(errors[0].Id, "VER008", StringComparison.Ordinal) && errors[0].Message.Contains("`r.Value` is not null", StringComparison.Ordinal), Shown(errors));

        var thrown = Assert.Throws<PreconditionViolationException>(() => Load(Emit(Compile(source, Symbol)))());
        Assert.Contains("`r.Value` is not null", thrown.Because, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Result<PosInt, int>", "return r.IsSuccess ? r.Value.Value : 1;", "Result<PosInt, int>.Ok(default)", "`r.Value` meets `PosInt.IsValid`")]
    [InlineData("Result<PosInt?, int>", "return r.IsSuccess && r.Value.HasValue ? r.Value.Value.Value : 1;", "Result<PosInt?, int>.Ok(default(PosInt))", "`r.Value` meets `PosInt.IsValid`")]
    [InlineData("Result<Account, int>", "return r.IsSuccess ? r.Value.Balance : 0;", "Result<Account, int>.Ok(null!)", "`r.Value` is not null")]
    [InlineData("Result<Color, int>", "return r.IsSuccess ? (int)r.Value : 1;", "Result<Color, int>.Ok((Color)42)", "`r.Value` is a declared member of `Color`")]
    public async Task ResultPayload_EveryAssumedFact_IsCheckedAtEntry(string type, string body, string value, string fact)
    {
        var source = Reader(type, body, Passing(value));
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Length > 0 && errors.All(e => string.Equals(e.Id, "VER008", StringComparison.Ordinal)) && errors.Any(e => e.Message.Contains(fact, StringComparison.Ordinal)), Shown(errors));

        var thrown = Assert.Throws<PreconditionViolationException>(() => Load(Emit(Compile(source, Symbol)))());
        Assert.Contains(fact, thrown.Because, StringComparison.Ordinal);
    }

    /// <summary>A record made by checked code holds a Result: its constructor is where the payload is checked.</summary>
    [Fact]
    public async Task ResultPayload_InARecordBuiltByUnprovedCode_IsVer008()
    {
        var errors = await Build(Declarations + """
            [Verifiable] public sealed record Holder(Result<Square, int> Item);
            public static class Shell
            {
                public static Holder Make(Result<Square?, int> r) => new Holder(r!);
            }
            """).ConfigureAwait(true);
        Assert.True(errors.Length == 1 && string.Equals(errors[0].Id, "VER008", StringComparison.Ordinal) && errors[0].Message.Contains("`Item.Value` is not null", StringComparison.Ordinal), Shown(errors));
    }

    /// <summary>A success's <c>Error</c> and a failure's <c>Value</c> are default, so the guard reads neither.</summary>
    [Theory]
    [InlineData("Result<Square, string>.Ok(new Square(3))", 3)]
    [InlineData("Result<Square, string>.Fail(\"no\")", 0)]
    [InlineData("default(Result<Square, string>)", 0)]
    public void ResultPayload_TheGuardPassesAValidResult(string value, int expected)
    {
        var run = Load(Emit(Compile(Reader("Result<Square, string>", ReadsSuccess, Passing(value)), Symbol)));
        Assert.Equal(expected, run());
    }

    /// <summary>
    /// A Result that is an element of a collection, the value of a <c>Nullable</c> or the payload of another Result: the
    /// prover assumes of its <c>Value</c> only what it assumes of a success's, and nothing of its <c>Error</c>.
    /// </summary>
    [Theory]
    [InlineData("ImmutableArray<Result<Square, int>>", "return !r.IsDefault && r.Length > 0 ? r[0].Value.Size : 0;")]
    [InlineData("ImmutableArray<Result<int, Square>>", "return !r.IsDefault && r.Length > 0 && !r[0].IsSuccess ? r[0].Error.Size : 0;")]
    [InlineData("Result<Square, int>?", "return r.HasValue ? r.Value.Value.Size : 0;")]
    [InlineData("Result<Result<Square, int>, int>", "return r.IsSuccess ? r.Value.Value.Size : 0;")]
    public async Task ResultPayload_InsideAWrapper_IsAssumedOnlyOfASuccess(string type, string body)
    {
        var errors = await Build(Reader(type, body)).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal) && e.Message.Contains("null", StringComparison.Ordinal)), "PROVED: " + Shown(errors));
    }

    [Theory]
    [InlineData("ImmutableArray<Result<Square, int>>", "return !r.IsDefault && r.Length > 0 && r[0].IsSuccess ? r[0].Value.Size : 0;")]
    [InlineData("Result<Square, int>?", "return r.HasValue && r.Value.IsSuccess ? r.Value.Value.Size : 0;")]
    [InlineData("Result<Result<Square, int>, int>", "return r.IsSuccess && r.Value.IsSuccess ? r.Value.Value.Size : 0;")]
    public async Task ResultPayload_InsideAWrapper_OfASuccess_IsProved(string type, string body)
    {
        var errors = await Build(Reader(type, body)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    private static string Nested(string leaf, int depth) => new string('(', depth) + leaf + string.Concat(Enumerable.Repeat(", int)", depth));

    private static string ItemPath(int depth) => string.Concat(Enumerable.Repeat(".Item1", depth));

    /// <summary>#402, the witness: a null leaf nine tuples deep reaches a reader of it only if the build passes it.</summary>
    [Fact]
    public async Task TupleLeafNineDeep_TheReaderIsNotProved_AndTheGuardThrows()
    {
        var source = Reader(Nested("Square", 9), $"return r{ItemPath(9)}.Size;", $$"""
            public static class Probe
            {
                public static int Run() { {{Nested("Square?", 9)}} t = default; return Target.Read(t!); }
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal) && e.Message.Contains("null", StringComparison.Ordinal)), "PROVED: " + Shown(errors));

        var thrown = Assert.Throws<PreconditionViolationException>(() => Load(Emit(Compile(source, Symbol)))());
        Assert.Contains("is not null", thrown.Because, StringComparison.Ordinal);
    }

    /// <summary>
    /// Depth is counted from the parameter through every wrapper: an element of a collection, or a value behind a
    /// <c>Nullable</c>, does not start again at zero.
    /// </summary>
    [Theory]
    [InlineData("ImmutableArray<{0}>", 8, "return !r.IsDefault && r.Length > 0 ? r[0]{1}.Size : 0;")]
    [InlineData("{0}?", 8, "return r.HasValue ? r.Value{1}.Size : 0;")]
    [InlineData("Result<{0}, int>", 8, "return r.IsSuccess ? r.Value{1}.Size : 0;")]
    public async Task APartPastTheEntryDepth_UnderAWrapper_IsNotAssumedNotNull(string wrapper, int depth, string body)
    {
        var type = string.Format(CultureInfo.InvariantCulture, wrapper, Nested("Square", depth));
        var errors = await Build(Reader(type, body.Replace("{1}", ItemPath(depth), StringComparison.Ordinal))).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal) && e.Message.Contains("null", StringComparison.Ordinal)), "PROVED: " + Shown(errors));
    }
}
