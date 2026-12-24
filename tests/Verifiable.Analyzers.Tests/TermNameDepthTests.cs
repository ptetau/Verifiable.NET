using System;
using System.Collections.Generic;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#409: how deep a word of a term was read, and the refusal for a name of a term that has no recorded depth.</summary>
public class TermNameDepthTests
{
    private static readonly Dictionary<string, int> Recorded = new(StringComparer.Ordinal) { ["ssa_1_x"] = 3 };

    [Theory]
    [InlineData("ssa_1_x", 3)]
    [InlineData("r", 0)]
    public void ARecordedNameAndAParameter_HaveADepth(string name, int down) => Assert.Equal(down, CfgSsaLowerer.PartsDownOfName(Recorded, name));

    [Fact]
    public void ANameOfATermWithNoRecordedDepth_Refuses()
    {
        var refusal = Assert.ThrowsAny<Exception>(() => CfgSsaLowerer.PartsDownOfName(Recorded, "ssa_2_y"));
        Assert.Contains("ssa_2_y", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("ContractLoweringException", refusal.GetType().Name);
    }
}
