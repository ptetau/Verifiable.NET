using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #131, step A2a: the lowerer reaches the math, numeric and decimal members through the registry
/// (<c>Smt/CfgSsaLowerer.Bcl.cs</c>), by their manifest entry.
/// </summary>
public class BclRegistryTests
{
    private static readonly BclModel[] Moved =
    [
        BclModel.NumericAbs, BclModel.NumericMinMax, BclModel.NumericClampSign, BclModel.IntegerDivRem, BclModel.CheckedConversion,
        BclModel.FloatIntrinsic, BclModel.FloatOperator, BclModel.DecimalArithmetic, BclModel.DecimalOperator, BclModel.DecimalRounding,
        BclModel.DecimalConversion,
    ];

    [Fact]
    public void TheRegistryServesExactlyTheMovedModels()
    {
        Assert.Equal(Moved.OrderBy(m => m), BclRegistry.Models.OrderBy(m => m));
    }

    [Fact]
    public void EveryEntryOfAMovedModel_IsServedByTheRegistry_WithItsOwnHandler()
    {
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var problems = new List<string>();
        var count = 0;
        foreach (var entry in BclManifest.Entries.Where(e => Moved.Contains(e.Model)))
        {
            count++;
            var symbols = DocumentationCommentId.GetSymbolsForDeclarationId(entry.DocId, compilation);
            if (symbols.Length != 1) { problems.Add($"{entry.DocId}: {symbols.Length} members"); continue; }
            if (!BclRegistry.TryResolve(symbols[0], out var found, out var handler)) { problems.Add($"{entry.DocId}: not served"); continue; }
            if (!ReferenceEquals(found, entry)) problems.Add($"{entry.DocId}: resolved to another entry");
            if (handler != BclRegistry.HandlerFor(entry.Model)) problems.Add($"{entry.DocId}: the handler of another model");
        }

        Assert.True(count > 200, $"only {count} entries");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AnEntryOfAnotherModel_IsNotServed()
    {
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var entry in BclManifest.Entries.Where(e => !Moved.Contains(e.Model)))
        {
            foreach (var symbol in DocumentationCommentId.GetSymbolsForDeclarationId(entry.DocId, compilation))
            {
                Assert.False(BclRegistry.TryResolve(symbol, out _, out _), entry.DocId);
            }
        }
    }

    [Fact]
    public void AHandlerRefusesASiteWithNoEntry_OrAnEntryOfAnotherModel()
    {
        var anAbs = BclManifest.Entries.First(e => e.Model == BclModel.NumericAbs);
        var aRound = BclManifest.Entries.First(e => e.Model == BclModel.DecimalRounding);
        Assert.Same(anAbs, BclRegistry.Require(new BclSite { Entry = anAbs }, BclModel.NumericAbs));
        Assert.Contains("without a manifest entry", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite(), BclModel.NumericAbs)).Message);
        Assert.Contains("DecimalRounding", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = aRound }, BclModel.NumericAbs)).Message);
    }

    [Fact]
    public void TheOperatorKeysAgreeWithTheManifest()
    {
        var kinds = Enum.GetValues<BinaryOperatorKind>();
        var unary = new[] { UnaryOperatorKind.Minus, UnaryOperatorKind.Plus };
        var types = new[] { SpecialType.System_Decimal, SpecialType.System_Double, SpecialType.System_Single };
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in types)
        {
            foreach (var k in kinds) if (BclRegistry.BinaryOperatorDocId(t, k) is { } id) keys.Add(id);
            foreach (var k in unary) if (BclRegistry.UnaryOperatorDocId(t, k) is { } id) keys.Add(id);
        }

        // Every operator entry of the moved models, except ++, -- and the conversions (found by their operator method), has a key; every key that is a manifest member is of a moved model.
        foreach (var entry in BclManifest.Entries.Where(e => e.Model is BclModel.DecimalArithmetic or BclModel.DecimalOperator or BclModel.FloatOperator && e.DocId.Contains(".op_")))
        {
            if (entry.DocId.Contains("op_Increment") || entry.DocId.Contains("op_Decrement")) continue;
            Assert.Contains(entry.DocId, keys);
        }

        foreach (var key in keys.Where(k => BclManifest.TryGet(k, out _)))
        {
            Assert.Contains(BclManifest.Entries.Single(e => e.DocId == key).Model, new[] { BclModel.DecimalArithmetic, BclModel.DecimalOperator, BclModel.FloatOperator });
        }
    }
}
