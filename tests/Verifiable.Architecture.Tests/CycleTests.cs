using ArchUnitNET.Fluent.Slices;
using ArchUnitNET.xUnit;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>No dependency cycle between the namespaces of one assembly.</summary>
public sealed class CycleTests
{
    [Theory]
    [InlineData("Verifiable.Analyzers.(*)..")]
    [InlineData("Verifiable.Query.(*)..")]
    public void Namespaces_are_free_of_cycles(string pattern) =>
        SliceRuleDefinition.Slices().Matching(pattern).Should().BeFreeOfCycles().Check(ArchitectureModel.Loaded);
}
