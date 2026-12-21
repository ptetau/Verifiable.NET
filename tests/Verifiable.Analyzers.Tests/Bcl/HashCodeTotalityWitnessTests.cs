using System.Linq;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// #391: the premise of listing the parameterless <c>GetHashCode()</c> of the basic value types as total. Over the edge values
/// of <see cref="HashCodeEdgeValues"/> (minimum, maximum, zero, both zeros, NaN with other payloads, infinities, <c>default</c>
/// structs) the call never throws. The manifest does not say that two calls agree: a hash is an unknown int to the prover
/// (a string's differs per process, and nothing here depends on a type's hash staying the same across runtimes). The same table
/// runs on .NET 8, 9, 10 and 11 in a console probe (see the pull request). The members are on value types, so no receiver is null,
/// and no culture or other global state is read or set.
/// </summary>
public class HashCodeTotalityWitnessTests
{
    [Fact]
    public void GetHashCodeOfEveryEdgeValue_DoesNotThrow()
    {
        var results = HashCodeEdgeValues.Run().ToList();
        Assert.True(results.Count > 80, "the edge table is not empty");
        Assert.DoesNotContain(results, r => r.Contains("THREW", System.StringComparison.Ordinal));
    }

    [Fact]
    public void TheSameValueHashedTwice_GivesTheSameIntInOneProcess()
    {
        Assert.DoesNotContain(HashCodeEdgeValues.Run(), r => r.Contains("UNSTABLE", System.StringComparison.Ordinal));
    }

    [Fact]
    public void TheEdgeTableCoversEveryListedType()
    {
        var types = HashCodeEdgeValues.All().Select(e => e.Type).Distinct(System.StringComparer.Ordinal).Order(System.StringComparer.Ordinal).ToArray();
        string[] expected = ["Guid", "Half", "Int128", "TimeOnly", "TimeSpan", "UInt128", "DateOnly", "DateTime", "DateTimeOffset", "bool", "byte", "char", "decimal", "double", "float", "int", "long", "nint", "nuint", "sbyte", "short", "uint", "ulong", "ushort"];
        Assert.Equal(expected.Order(System.StringComparer.Ordinal).ToArray(), types);
    }
}
