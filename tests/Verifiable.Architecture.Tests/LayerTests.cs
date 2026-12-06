using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// Which Verifiable assembly may reference which. The analyzer-side assemblies (Analyzers, Generators, CodeFixes) are
/// loaded by the compiler on their own, so they reference no other Verifiable assembly. The trusted kernel (Core) sees
/// only Contracts. Each list is exactly what the assembly may reference: adding a reference is a deliberate change here.
/// </summary>
public sealed class LayerTests
{
    public static TheoryData<string, string[]> Allowed => new()
    {
        { "Verifiable.Contracts", [] },
        { "Verifiable.Core", ["Verifiable.Contracts"] },
        { "Verifiable.Analyzers", [] },
        { "Verifiable.Generators", [] },
        { "Verifiable.CodeFixes", [] },
        { "Verifiable.Testing", ["Verifiable.Contracts"] },
        { "Verifiable.Query", ["Verifiable.Analyzers", "Verifiable.CodeFixes", "Verifiable.Contracts", "Verifiable.Generators"] },
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Assembly_references_only_the_allowed_Verifiable_assemblies(string assembly, string[] allowed)
    {
        var extra = ArchitectureModel.VerifiableReferences(assembly).Except(allowed, StringComparer.Ordinal).ToArray();
        Assert.True(extra.Length == 0,
            $"{assembly} references {string.Join(", ", extra)}, which the layering does not allow. " +
            "Move the code to an assembly that may depend on it, or change the layering on purpose in LayerTests.");
    }

    [Fact]
    public void Every_shipped_assembly_has_a_layer_rule()
    {
        var covered = Allowed.Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ArchitectureModel.AssemblyNames.Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));
    }
}
