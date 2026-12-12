using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #332: the Verifiable generators are not trusted; their output is proved like the project's own code, except for one
/// short, reviewed list (<see cref="GeneratedCodeExemptions"/>). These tests hold that list fixed (a change to it must
/// change the test, so it is reviewed), check that every file a generator writes is classified by it, that the proved
/// output is analysed, and that no member of exempt output is ever recorded as <c>Checked</c> for other assemblies.
/// </summary>
public class GeneratedCodeExemptionTests
{
    /// <summary>A library that makes every Verifiable generator write every kind of file it writes.</summary>
    private const string EveryGenerator = """
        using System.Threading.Tasks;
        using Verifiable.Contracts;

        namespace Lib;

        [TypeAlias<int>("A slot is 0 to 7.")]
        public readonly partial record struct Slot
        {
            public static bool IsValid(int value) => value >= 0 && value < 8;
        }

        [Refined<string>("A name is not empty.")]
        public readonly partial record struct Name
        {
            public static bool IsValid(string value) => !string.IsNullOrEmpty(value);
        }

        public sealed record Order(int Id, int Qty);

        public static class Orders
        {
            [InboundPort]
            public static Order Accept(Order order) => order;
        }

        [Effects]
        public partial interface IMail
        {
            void Send(string to);
            Task FlushAsync();
        }

        [Verifiable]
        public sealed record Point(int X, int Y);

        [Verifiable]
        [MapTo(typeof(Point))]
        public sealed record PointDto(int X, int Y);

        [Verifiable]
        public static partial class Mapper
        {
            [MapTo]
            public static partial Point Map(PointDto dto);
        }

        [Verifiable]
        [ValueTable("2024-01-01", 10)]
        [ValueTable("2025-01-01", 12)]
        public static partial class Vat;

        [Verifiable]
        public static partial class Fees
        {
            [EffectiveFrom("2024-01-01", Rule = "Fee")]
            public static int Fee2024(int amount)
            {
                Spec.Requires(amount >= 0 && amount <= 1000, "small");
                Spec.Ensures<int>(r => r == amount, "flat");
                return amount;
            }

            [EffectiveFrom("2025-01-01", Rule = "Fee")]
            public static int Fee2025(int amount)
            {
                Spec.Requires(amount >= 0 && amount <= 1000, "small");
                Spec.Ensures<int>(r => r == amount + 1, "one more");
                return amount + 1;
            }
        }
        """;

    /// <summary>The reviewed list. Changing it widens or narrows what is trusted: change this test with it, and say why in the PR.</summary>
    [Fact]
    public void TheExemptList_IsTheReviewedOne()
    {
        var actual = GeneratedCodeExemptions.Exempt.Select(e => $"{e.HintSuffix} {e.Kind}").ToArray();
        Assert.Equal(
            [
                ".Refined.g.cs ConstrainedStructTemplate",
                ".TypeAlias.g.cs ConstrainedStructTemplate",
                ".InboundPort.g.cs Boundary",
                ".Gate.g.cs Boundary",
                ".Effects.g.cs Boundary",
            ],
            actual);
        Assert.Equal([".MapTo.g.cs", ".Dated.g.cs", ".ValueTable.g.cs"], GeneratedCodeExemptions.ProvedHintSuffixes.ToArray());
        Assert.Empty(GeneratedCodeExemptions.Exempt.Select(e => e.HintSuffix).Intersect(GeneratedCodeExemptions.ProvedHintSuffixes, StringComparer.Ordinal));
    }

    /// <summary>Every file a generator writes is stamped, at a generator's path, and either exempt, proved or metadata only.</summary>
    [Fact]
    public void EveryGeneratedFile_IsClassified()
    {
        var generated = GeneratedTrees(out _);
        foreach (var suffix in new[] { ".Refined.g.cs", ".TypeAlias.g.cs", ".InboundPort.g.cs", ".Gate.g.cs", ".Effects.g.cs", ".MapTo.g.cs", ".Dated.g.cs", ".ValueTable.g.cs", ".ContractMetadata.g.cs" })
        {
            Assert.Contains(generated, t => t.FilePath.EndsWith(suffix, StringComparison.Ordinal));
        }

        foreach (var tree in generated)
        {
            Assert.True(VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree), $"{tree.FilePath} is not recognised as generator output.");
            var name = tree.FilePath;
            var classified = GeneratedCodeExemptions.Find(name) is not null ||
                GeneratedCodeExemptions.ProvedHintSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal)) ||
                name.EndsWith(GeneratedCodeExemptions.MetadataHintSuffix, StringComparison.Ordinal);
            Assert.True(classified, $"{name} is written by a generator, but the exempt list does not say whether it is proved.");
        }
    }

    /// <summary>The members of proved output are analysed; only the members of exempt output are left out.</summary>
    [Fact]
    public void ProvedOutput_IsAnalysed_ExemptOutputIsNot()
    {
        GeneratedTrees(out var compilation);
        IMethodSymbol Method(string type, string name) => compilation.GetTypeByMetadataName(type)!.GetMembers(name).OfType<IMethodSymbol>().First();

        Assert.False(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.PointDtoMappings", "ToPoint")));
        Assert.False(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.Mapper", "Map").PartialImplementationPart!));
        Assert.False(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.Vat", "For")));
        Assert.False(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.Fees", "Fee")));
        // A type the project declares a part of is analysed, whoever wrote its other parts.
        Assert.False(VerifiableSymbolHelpers.IsExemptGeneratedCode(compilation.GetTypeByMetadataName("Lib.Slot")!));

        Assert.True(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.Slot", "From")));
        Assert.True(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.Slot", "ReadUnchecked")));
        Assert.True(VerifiableSymbolHelpers.IsGeneratedConstrainedMember(Method("Lib.Slot", "From")));
        Assert.False(VerifiableSymbolHelpers.IsGeneratedConstrainedMember(Method("Lib.Slot", "IsValid")));
        Assert.True(VerifiableSymbolHelpers.IsExemptGeneratedCode(Method("Lib.OrdersPort", "Accept")));
    }

    /// <summary>No member of exempt output carries a <c>Checked</c> entry: other assemblies never take it as proved.</summary>
    [Fact]
    public void NoMemberOfExemptOutput_IsRecordedAsChecked()
    {
        GeneratedTrees(out var compilation);
        var checkedIds = Entries(compilation, CheckedCodeRules.CheckedKind);
        Assert.NotEmpty(checkedIds);
        var offenders = new List<string>();
        foreach (var id in checkedIds)
        {
            foreach (var symbol in DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation))
            {
                var exempt = symbol is IMethodSymbol method
                    ? !CheckedCodeRules.IsTrivialCompilerWritten(method) && VerifiableSymbolHelpers.GeneratedExemption(method) is not null
                    : symbol is INamedTypeSymbol && VerifiableSymbolHelpers.GeneratedExemption(symbol) is not null;
                if (exempt)
                {
                    offenders.Add(id);
                }
            }
        }

        Assert.Empty(offenders);
        Assert.DoesNotContain("T:Lib.Slot.SlotJsonConverter", checkedIds);

        // The proved output is recorded as checked, and the template's members as the generator's.
        Assert.Contains("M:Lib.PointDtoMappings.ToPoint(Lib.PointDto)", checkedIds);
        Assert.Contains("M:Lib.Vat.For(System.DateOnly)", checkedIds);
        var generatedIds = Entries(compilation, CheckedCodeRules.GeneratedKind);
        Assert.Contains("M:Lib.Slot.From(System.Int32)", generatedIds);
        Assert.Contains("M:Lib.Slot.TryFrom(System.Int32,Lib.Slot@)", generatedIds);
        Assert.Contains("M:Lib.Slot.#ctor(System.Int32)", generatedIds);
        Assert.DoesNotContain("M:Lib.Slot.TryFrom(System.Int32,Lib.Slot@)", checkedIds);
        Assert.DoesNotContain("M:Lib.Slot.#ctor(System.Int32)", checkedIds);
    }

    /// <summary>The library compiles with all of it, and a proved file fails the build when its code does not prove.</summary>
    [Fact]
    public async Task TheLibrary_Proves()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(EveryGenerator, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error);
    }

    private static List<SyntaxTree> GeneratedTrees(out Compilation compilation)
    {
        compilation = AnalyzerTestHarness.LibraryCompilation(EveryGenerator, "ExemptLib", buildProperties: null, generators: null, extraReferences: null);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return compilation.SyntaxTrees.Where(t => VerifiableSymbolHelpers.HasVerifiableGeneratorPath(t.FilePath)).ToList();
    }

    private static HashSet<string> Entries(Compilation compilation, string kind)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && attribute.ConstructorArguments.Length >= 3 &&
                attribute.ConstructorArguments[1].Value as string == kind && attribute.ConstructorArguments[0].Value is string id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }
}
