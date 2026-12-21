using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #356: the parameterless <c>ToString()</c> of the six unsigned integer types (<c>byte</c>, <c>ushort</c>, <c>uint</c>,
/// <c>ulong</c>, <c>nuint</c>, <c>UInt128</c>) is total: it never throws, and its result is not null, with its text otherwise
/// unconstrained. The owner's choice (#378): only these six. The signed integers, the floating point types, <c>decimal</c>,
/// <c>Half</c>, <c>BigInteger</c> and the date and time types stay refused, because a <c>CultureInfo</c> subclass
/// whose <c>NumberFormat</c> throws or returns null makes them throw (witness:
/// <c>Bcl/NumberToStringCultureWitnessTests</c>, and the console probe in the pull request, on .NET 8, 9, 10 and 11).
/// </summary>
public class NumberToStringTotalityTests
{
    private static string Wrap(string body) => $$"""
        using System;
        using System.Numerics;
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public static class Ops
        {
        {{body}}
        }
        """;

    public static TheoryData<string> UnsignedTypes() => ["byte", "ushort", "uint", "ulong", "nuint", "UInt128"];

    public static TheoryData<string, string> RefusedExpressions() => new()
    {
        // The witness: each of these throws under a CultureInfo subclass whose NumberFormat getter throws or returns null.
        { "sbyte", "x.ToString()" },
        { "short", "x.ToString()" },
        { "int", "x.ToString()" },
        { "long", "x.ToString()" },
        { "nint", "x.ToString()" },
        { "Int128", "x.ToString()" },
        { "BigInteger", "x.ToString()" },
        { "float", "x.ToString()" },
        { "double", "x.ToString()" },
        { "decimal", "x.ToString()" },
        { "Half", "x.ToString()" },
        // Date and time types read the current culture's patterns (#343).
        { "DateTime", "x.ToString()" },
        { "DateTimeOffset", "x.ToString()" },
        { "DateOnly", "x.ToString()" },
        { "TimeOnly", "x.ToString()" },
    };

    [Theory]
    [MemberData(nameof(UnsignedTypes))]
    public async Task ParameterlessToStringOfAnUnsignedInteger_IsAcceptedAndNonNull(string type)
    {
        var source = Wrap($$"""
                public static string Show({{type}} x)
                {
                    Spec.Ensures<string>(r => r != null, "the text exists");
                    return x.ToString();
                }
            """);

        Assert.Empty(await Errors(source));
    }

    [Theory]
    [MemberData(nameof(UnsignedTypes))]
    public async Task TheTextOfAnUnsignedToString_IsOtherwiseUnconstrained(string type)
    {
        var exact = Wrap($$"""
                public static string Show({{type}} x)
                {
                    Spec.Requires(x == 5, "five");
                    Spec.Ensures<string>(r => r == "5", "the text of five");
                    return x.ToString();
                }
            """);
        var length = Wrap($$"""
                public static string Show({{type}} x)
                {
                    Spec.Ensures<string>(r => r.Length == 1, "one character");
                    return x.ToString();
                }
            """);

        Assert.Contains(await Errors(exact), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
        Assert.Contains(await Errors(length), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(RefusedExpressions))]
    public async Task ParameterlessToStringOfOtherTypes_StaysRefused(string type, string expression)
    {
        var source = Wrap($$"""
                public static string Show({{type}} x) => {{expression}};
            """);

        Assert.Contains(await Errors(source), d => d.Id is "VER006" or "VER101");
    }

    [Fact]
    public async Task ToStringOfACharAndOfAnEnum_IsNotChangedBySixTypeLift()
    {
        // char.ToString() was already modelled before #356 (StringIntrinsic). An enum's ToString() is Enum.ToString, a different
        // member, so a list of the six number types does not reach it.
        var enumSource = Wrap("""
                public enum Small : byte { A = 1 }
                public static string Show(Small x) => x.ToString();
            """);
        var enumSignedSource = Wrap("""
                public enum Signed : int { A = 1 }
                public static string Show(Signed x) => x.ToString();
            """);

        Assert.Contains(await Errors(enumSource), d => d.Id is "VER006" or "VER101");
        Assert.Contains(await Errors(enumSignedSource), d => d.Id is "VER006" or "VER101");
    }

    private static async Task<Diagnostic[]> Errors(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || string.Equals(d.Id, "VER104", StringComparison.Ordinal));
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
    }
}
