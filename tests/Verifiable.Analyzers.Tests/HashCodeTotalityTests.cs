using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #391 (slice 1): the parameterless <c>GetHashCode()</c> of the basic value types is total (it never throws, witness:
/// <c>Bcl/HashCodeTotalityWitnessTests</c>) and its result is an int the prover knows nothing about: not a constant, not equal
/// for equal values, not different for different values. Records whose fields are these types run exactly these members in their
/// compiler-written <c>GetHashCode</c>, so the generator can record that member as checked once it asks the manifest.
/// </summary>
public class HashCodeTotalityTests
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

    public static TheoryData<string> Listed() =>
    [
        "sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong", "nint", "nuint", "Int128", "UInt128",
        "float", "double", "decimal", "Half", "bool", "char", "DateOnly", "TimeOnly", "DateTime", "DateTimeOffset", "TimeSpan", "Guid",
    ];

    public static TheoryData<string, string> StaysRefused() => new()
    {
        // Not a type of the list: its own member is not modelled.
        { "BigInteger", "x.GetHashCode()" },
        { "System.Collections.Immutable.ImmutableArray<int>", "x.GetHashCode()" },
        { "(int, string)", "x.GetHashCode()" },
        { "int?", "x.GetHashCode()" },
        { "System.IO.FileInfo", "x.GetHashCode()" },
        // Through a supertype: the call runs the runtime type's GetHashCode, which may be anything.
        { "object", "x.GetHashCode()" },
        { "IComparable", "x.GetHashCode()" },
    };

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task GetHashCodeOfABasicType_IsAccepted(string type)
    {
        var source = Wrap($$"""
                public static int Hash({{type}} x)
                {
                    Spec.Ensures<int>(r => r >= int.MinValue, "any int");
                    return x.GetHashCode();
                }
            """);

        Assert.Empty(await Errors(source));
    }

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task TheHashCode_IsAnUnknownInt(string type)
    {
        var zero = Wrap($$"""
                public static int Hash({{type}} x)
                {
                    Spec.Ensures<int>(r => r == 0, "False hope: the hash is a constant.");
                    return x.GetHashCode();
                }
            """);
        var nonZero = Wrap($$"""
                public static int Hash({{type}} x)
                {
                    Spec.Ensures<int>(r => r != 0, "False hope: the hash is never zero.");
                    return x.GetHashCode();
                }
            """);

        Assert.Contains(await Errors(zero), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
        Assert.Contains(await Errors(nonZero), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Listed))]
    public async Task TheHashCodesOfTwoValues_AreNeitherKnownEqualNorKnownDifferent(string type)
    {
        var equal = Wrap($$"""
                public static bool Same({{type}} a, {{type}} b)
                {
                    Spec.Requires(!a.Equals(b), "different values");
                    Spec.Ensures<bool>(r => r, "False hope: different values have equal hashes.");
                    return a.GetHashCode() == b.GetHashCode();
                }
            """);
        var differ = Wrap($$"""
                public static bool Differ({{type}} a, {{type}} b)
                {
                    Spec.Requires(a.Equals(b), "equal values");
                    Spec.Ensures<bool>(r => r, "False hope: equal values have different hashes.");
                    return a.GetHashCode() != b.GetHashCode();
                }
            """);

        Assert.Contains(await Errors(equal), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
        Assert.Contains(await Errors(differ), d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(StaysRefused))]
    public async Task GetHashCodeOfOtherTypes_StaysRefused(string type, string expression)
    {
        var source = Wrap($$"""
                public static int Hash({{type}} x) => {{expression}};
            """);

        Assert.Contains(await Errors(source), d => d.Id is "VER006" or "VER101");
    }

    [Fact]
    public async Task GetHashCodeThroughAGenericParameter_StaysRefused()
    {
        var source = Wrap("""
                public static int Hash<T>(T x) where T : struct => x.GetHashCode();
            """);

        Assert.Contains(await Errors(source), d => d.Id is "VER006" or "VER101");
    }

    [Fact]
    public async Task GetHashCodeOfAStringAndOfAnEnum_AreNotChanged()
    {
        // A string's hash differs per process and an enum's is Enum.GetHashCode: neither is in the list.
        var text = Wrap("public static int Hash(string x) => x.GetHashCode();");
        var enumeration = Wrap("""
                public enum Small : byte { A = 1 }
                public static int Hash(Small x) => x.GetHashCode();
            """);

        Assert.Contains(await Errors(text), d => d.Id is "VER006" or "VER101");
        Assert.Contains(await Errors(enumeration), d => d.Id is "VER006" or "VER101");
    }

    private static async Task<Diagnostic[]> Errors(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || string.Equals(d.Id, "VER104", StringComparison.Ordinal));
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
    }
}
