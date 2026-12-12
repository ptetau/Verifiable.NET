using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #321 (#332): a <c>[MapTo]</c> projection was skipped by the analyzers as generator output and recorded as checked, so
/// a target constructor's <c>Spec.Requires</c> was never checked, and a null source or a null member reached a target that
/// promises none. The projection is now proved like the project's own code, and the generator refuses (<c>VER203</c>) a
/// source that may be null where the target's may not, at any depth.
/// </summary>
public class MapToObligationTests
{
    private static Task<ImmutableArray<Diagnostic>> Analyze(string source) =>
        AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id is "AD0001" || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture,
                $"{d.Id} {d.Location.SourceTree?.FilePath} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static void AssertProves(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error), Show(diags));

    private static void AssertRefusedByTheGenerator(ImmutableArray<Diagnostic> diags, string fragment) =>
        Assert.True(diags.Any(d => d.Id == "VER203" && d.GetMessage(CultureInfo.InvariantCulture).Contains(fragment, StringComparison.Ordinal)), Show(diags));

    /// <summary>#321.1: the projection calls <c>new Target(source.X)</c>, whose precondition is checked in the projection.</summary>
    [Fact]
    public async Task TargetConstructorPrecondition_IsCheckedInTheProjection()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable]
            public sealed record Target
            {
                public int Q { get; }
                public Target(int x)
                {
                    Spec.Requires(x > 0, "x must be positive");
                    Q = 100 / x;
                }
            }
            [Verifiable]
            [MapTo(typeof(Target))]
            public sealed record Source(int X);
            [Verifiable]
            public static class Caller
            {
                public static int Boom()
                {
                    Spec.Ensures<int>(r => r >= 0, "non-negative");
                    return new Source(0).ToTarget().Q;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.Severity == DiagnosticSeverity.Error &&
                                   d.GetMessage(CultureInfo.InvariantCulture).Contains("x must be positive", StringComparison.Ordinal) &&
                                   d.Location.SourceTree?.FilePath.EndsWith(".MapTo.g.cs", StringComparison.Ordinal) == true),
            Show(diags));
    }

    /// <summary>Control: where the source's type says the precondition holds, the projection proves.</summary>
    [Fact]
    public async Task TargetConstructorPrecondition_ThatTheSourceMeets_Proves()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace Sample;
            [TypeAlias<int>("A positive number.")]
            public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }
            [Verifiable]
            public sealed record Target
            {
                public int Q { get; }
                public Target(Pos x)
                {
                    Spec.Requires(x.Value > 0, "x must be positive");
                    Q = 100 / x.Value;
                }
            }
            [Verifiable]
            [MapTo(typeof(Target))]
            public sealed record Source(Pos X);
            [Verifiable]
            public static class Caller
            {
                public static int Q(Source s)
                {
                    Spec.Ensures<int>(r => r == r, "any");
                    return s.ToTarget().Q;
                }
            }
            """;
        AssertProves(await Analyze(source));
    }

    /// <summary>#321.2: a nullable source parameter, and one declared where nullable annotations are off.</summary>
    [Theory]
    [InlineData("public static partial Dst Map(Src? s);", "takes a nullable source")]
    [InlineData("#nullable disable\n    public static partial Dst Map(Src s);\n#nullable restore", "in a context without nullable annotations")]
    public async Task SourceParameterThatMayBeNull_IsRefused(string declaration, string fragment)
    {
        var source = $$"""
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable] public sealed record Src(int X);
            [Verifiable] public sealed record Dst(int X);
            [Verifiable]
            public static partial class Mapper
            {
                [MapTo]
                {{declaration}}
            }
            """;
        AssertRefusedByTheGenerator(await Analyze(source), fragment);
    }

    [Fact]
    public async Task NonNullableSourceParameter_Proves()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable] public sealed record Src(int X);
            [Verifiable] public sealed record Dst(int X);
            [Verifiable]
            public static partial class Mapper
            {
                [MapTo]
                public static partial Dst Map(Src s);

                public static int X(Src s)
                {
                    Spec.Ensures<int>(r => r == s.X, "the same");
                    return Map(s).X;
                }
            }
            """;
        AssertProves(await Analyze(source));
    }

    /// <summary>#321.3: a member that may hold a null, at the top level or inside, mapped to one that may not.</summary>
    [Theory]
    [InlineData("#nullable disable\npublic sealed class Dto { public Square S { get; set; } }\n#nullable restore", "Square S", "declared without nullable annotations")]
    [InlineData("public sealed class Dto { public Square? S { get; set; } }", "Square S", "may be null")]
    [InlineData("public sealed class Dto { public ImmutableList<Square?> S { get; set; } = ImmutableList<Square?>.Empty; }", "ImmutableList<Square> S", "may be null")]
    [InlineData("public sealed class Dto { public Box<Square?> S { get; set; } = new(null); }", "Box<Square> S", "may be null")]
    [InlineData("public sealed class Dto { public Square?[] S { get; set; } = []; }", "Square[] S", "may be null")]
    [InlineData("public sealed class Dto { public (Square?, int) S { get; set; } }", "(Square, int) S", "may be null")]
    [InlineData("public sealed class Dto { public int? S { get; set; } }", "object S", "boxes to null")]
    [InlineData("public sealed class Dto { public int? S { get; set; } }", "System.IComparable S", "boxes to null")]
    public async Task MemberThatMayHoldANull_IsRefused(string dto, string targetMember, string fragment)
    {
        var source = $$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable] public sealed record Square(int Side);
            public sealed record Box<T>(T Item);
            [MapTo(typeof(Target))]
            {{dto}}
            [Verifiable] public sealed record Target({{targetMember}});
            """;
        AssertRefusedByTheGenerator(await Analyze(source), fragment);
    }

    /// <summary>Controls: the same members where the target may hold the null too, or the source may not hold one.</summary>
    [Theory]
    [InlineData("public sealed class Dto { public Square? S { get; set; } }", "Square? S")]
    [InlineData("public sealed class Dto { public Square S { get; set; } = new(1); }", "Square? S")]
    [InlineData("public sealed class Dto { public ImmutableList<Square> S { get; set; } = ImmutableList<Square>.Empty; }", "ImmutableList<Square> S")]
    [InlineData("public sealed class Dto { public ImmutableList<Square?> S { get; set; } = ImmutableList<Square?>.Empty; }", "ImmutableList<Square?> S")]
    public async Task MemberThatTheTargetAccepts_IsMapped(string dto, string targetMember)
    {
        var source = $$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable] public sealed record Square(int Side);
            [MapTo(typeof(Target))]
            {{dto}}
            [Verifiable] public sealed record Target({{targetMember}});
            """;
        var diags = await Analyze(source);
        Assert.DoesNotContain(diags, d => d.Id == "VER203");
        AssertProves(diags);
    }
}
