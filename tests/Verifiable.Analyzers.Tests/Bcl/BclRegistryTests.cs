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
/// Issue #131, steps A2a to A2d: the lowerer reaches every framework member the manifest lists (math, numeric, decimal, string, regex, calendar, immutable collection,
/// LINQ, construction, tuple items, Guid.Empty, Nullable, struct equality and ordering, opaque) through
/// the registry (<c>Smt/CfgSsaLowerer.Bcl.cs</c>), by their manifest entry.
/// </summary>
public class BclRegistryTests
{
    private static readonly BclModel[] Moved =
    [
        BclModel.NumericAbs, BclModel.NumericMinMax, BclModel.NumericClampSign, BclModel.IntegerDivRem, BclModel.IntegerBitOperation, BclModel.IntegerBigMul, BclModel.NativeIntegerLimit, BclModel.CheckedConversion,
        BclModel.FloatIntrinsic, BclModel.FloatOperator, BclModel.DecimalArithmetic, BclModel.DecimalOperator, BclModel.DecimalRounding,
        BclModel.DecimalConversion,
        BclModel.StringIntrinsic, BclModel.StringLength, BclModel.StringEquality, BclModel.StringConversion, BclModel.RegexIsMatch,
        BclModel.StringIndexer, BclModel.StringEmpty, BclModel.CharIntrinsic, BclModel.InvariantParse, BclModel.InvariantFormat,
        BclModel.CalendarConstruction, BclModel.CalendarStaticMember, BclModel.CalendarProperty, BclModel.CalendarComparison,
        BclModel.CalendarArithmetic, BclModel.CalendarConversion,
        BclModel.ImmutableEmpty, BclModel.ImmutableCreate, BclModel.ImmutableSequenceUpdate, BclModel.ImmutableSequenceProperty,
        BclModel.ImmutableIndexer, BclModel.ImmutableDictionaryOperation, BclModel.ImmutableSetOperation, BclModel.ImmutableSequenceOperation, BclModel.ImmutableSetAlgebra, BclModel.ImmutableStackQueue, BclModel.LinqQuery,
        BclModel.Opaque, BclModel.DefaultConstruction, BclModel.CompositeConstruction, BclModel.TupleItem, BclModel.GuidEmpty,
        BclModel.NullableOperation, BclModel.StructEquality, BclModel.StructOrdering,
        BclModel.WideInteger, BclModel.HalfArithmetic, BclModel.HalfConversion,
        BclModel.SpanMember, BclModel.IndexRangeMember, BclModel.DefaultEquality,
    ];

    private static readonly BclModel[] LastGroup =
    [
        BclModel.Opaque, BclModel.DefaultConstruction, BclModel.CompositeConstruction, BclModel.TupleItem, BclModel.GuidEmpty,
        BclModel.NullableOperation, BclModel.StructEquality, BclModel.StructOrdering,
    ];

    private static readonly BclModel[] Collections =
    [
        BclModel.ImmutableEmpty, BclModel.ImmutableCreate, BclModel.ImmutableSequenceUpdate, BclModel.ImmutableSequenceProperty,
        BclModel.ImmutableIndexer, BclModel.ImmutableDictionaryOperation, BclModel.ImmutableSetOperation, BclModel.ImmutableSequenceOperation, BclModel.ImmutableSetAlgebra, BclModel.ImmutableStackQueue, BclModel.LinqQuery,
    ];

    [Fact]
    public void TheRegistryServesExactlyTheMovedModels()
    {
        Assert.Equal(Moved.OrderBy(m => m), BclRegistry.Models.OrderBy(m => m));
    }

    [Fact]
    public void EveryBclModel_HasAHandler()
    {
        // Nothing is left on a name-based path for a member the manifest lists: every model, with no exception, has a handler.
        foreach (var model in Enum.GetValues<BclModel>())
        {
            Assert.NotNull(BclRegistry.HandlerFor(model));
        }

        Assert.Equal(Enum.GetValues<BclModel>().OrderBy(m => m), BclRegistry.Models.OrderBy(m => m));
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
            var symbols = BclMemberProbe.SymbolsForDocId(entry.DocId, compilation);
            if (symbols.Length == 0 && entry.DocId.EndsWith(".#ctor", StringComparison.Ordinal) &&
                DocumentationCommentId.GetSymbolsForDeclarationId("T:" + entry.DocId[2..^6], compilation) is [INamedTypeSymbol { IsValueType: true } structType] &&
                BclManifest.KeyOfDefaultConstruction(structType) == entry.DocId)
            {
                // A struct's `new S()` has no constructor symbol: the lowerer finds its entry by the type's key.
                if (BclManifest.TryGet(entry.DocId, out var byType) && ReferenceEquals(byType, entry) && BclRegistry.HandlerFor(entry.Model) is not null) continue;
                problems.Add($"{entry.DocId}: not served by its type's key");
                continue;
            }

            if (symbols.Length != 1) { problems.Add($"{entry.DocId}: {symbols.Length} members"); continue; }
            if (!BclRegistry.TryResolve(symbols[0], out var found, out var handler)) { problems.Add($"{entry.DocId}: not served"); continue; }
            if (!ReferenceEquals(found, entry)) problems.Add($"{entry.DocId}: resolved to another entry");
            if (handler != BclRegistry.HandlerFor(entry.Model)) problems.Add($"{entry.DocId}: the handler of another model");
        }

        Assert.Equal(BclManifest.Entries.Count, count);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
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

        // Every operator entry of the moved models, except ++, --, the conversions and the operators of System.Half (found by their
        // operator method: Half has no SpecialType), has a key; every key that is a manifest member is of a moved model.
        foreach (var entry in BclManifest.Entries.Where(e => e.Model is BclModel.DecimalArithmetic or BclModel.DecimalOperator or BclModel.FloatOperator && e.DocId.Contains(".op_")))
        {
            if (entry.DocId.Contains("op_Increment") || entry.DocId.Contains("op_Decrement") || entry.DocId.StartsWith("M:System.Half.", StringComparison.Ordinal)) continue;
            Assert.Contains(entry.DocId, keys);
        }

        foreach (var key in keys.Where(k => BclManifest.TryGet(k, out _)))
        {
            Assert.Contains(BclManifest.Entries.Single(e => e.DocId == key).Model, new[] { BclModel.DecimalArithmetic, BclModel.DecimalOperator, BclModel.FloatOperator });
        }
    }

    [Fact]
    public void TheCalendarOperatorKeysAgreeWithTheManifest()
    {
        var kinds = new[] { CalendarTypeKind.DateOnly, CalendarTypeKind.DateTime, CalendarTypeKind.DateTimeOffset, CalendarTypeKind.TimeSpan, CalendarTypeKind.None };
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in Enum.GetValues<BinaryOperatorKind>())
        {
            foreach (var l in kinds)
            {
                foreach (var r in kinds)
                {
                    foreach (var (ld, rd) in new[] { (false, false), (true, false), (false, true) })
                    {
                        if (BclRegistry.CalendarBinaryOperatorDocId(k, l, r, ld, rd) is { } id && BclManifest.TryGet(id, out _)) keys.Add(id);
                    }
                }
            }
        }

        // Every binary operator of a calendar entry the lowerer reaches by its key (TimeOnly is not a calendar type of the model).
        foreach (var entry in BclManifest.Entries.Where(e => e.Model is BclModel.CalendarComparison or BclModel.CalendarArithmetic &&
                     e.DocId.Contains(".op_") && !e.DocId.Contains("op_Unary") && !e.DocId.StartsWith("M:System.TimeOnly.", StringComparison.Ordinal)))
        {
            Assert.Contains(entry.DocId, keys);
        }

        foreach (var key in keys)
        {
            Assert.Contains(BclManifest.Entries.Single(e => e.DocId == key).Model, new[] { BclModel.CalendarComparison, BclModel.CalendarArithmetic });
        }
    }

    [Fact]
    public void TheStringEqualityKeysAreTheManifestOperators()
    {
        Assert.Equal("M:System.String.op_Equality(System.String,System.String)", BclRegistry.BinaryOperatorDocId(SpecialType.System_String, BinaryOperatorKind.Equals));
        Assert.Equal("M:System.String.op_Inequality(System.String,System.String)", BclRegistry.BinaryOperatorDocId(SpecialType.System_String, BinaryOperatorKind.NotEquals));
        Assert.All(new[] { BclManifest.TryGet("M:System.String.op_Equality(System.String,System.String)", out var e1) ? e1 : null,
                           BclManifest.TryGet("M:System.String.op_Inequality(System.String,System.String)", out var e2) ? e2 : null },
            e => Assert.Equal(BclModel.StringEquality, e!.Model));
    }

    [Fact]
    public void ASiteOfTheNewModels_IsRefusedByTheHandlerOfAnotherModel()
    {
        var length = BclManifest.Entries.First(e => e.Model == BclModel.StringLength);
        var ticks = BclManifest.Entries.First(e => e.Model == BclModel.CalendarProperty);
        // The manifest lists no entry of CalendarConversion (the member is refused, so the A0 snapshot does not accept it).
        var conversion = new BclEntry("M:System.DateTimeOffset.op_Implicit(System.DateTime)~System.DateTimeOffset", BclModel.CalendarConversion, BclUse.Both, null, []);
        Assert.Same(length, BclRegistry.Require(new BclSite { Entry = length }, BclModel.StringLength));
        Assert.Contains("StringLength", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = length }, BclModel.CalendarProperty)).Message);
        Assert.Contains("CalendarProperty", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = ticks }, BclModel.StringLength)).Message);
        Assert.Contains("CalendarConversion", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = conversion }, BclModel.StringConversion)).Message);
    }

    [Fact]
    public void TheStringAndRegexEntriesKeepTheirArgumentGates()
    {
        // The gates the handlers enforce (the lowerer refuses, VER101, a call that does not meet them) stay in the manifest.
        foreach (var id in new[]
        {
            "M:System.String.Contains(System.String,System.StringComparison)",
            "M:System.String.EndsWith(System.String,System.StringComparison)",
            "M:System.String.StartsWith(System.String,System.StringComparison)",
            "M:System.Text.RegularExpressions.Regex.IsMatch(System.String,System.String)",
        })
        {
            Assert.True(BclManifest.TryGet(id, out var entry), id);
            Assert.NotNull(entry.ArgumentGate);
            Assert.True(BclRegistry.HandlerFor(entry.Model) is not null, id);
        }
    }

    [Fact]
    public void EveryCollectionAndLinqModel_HasEntries_AndAHandler()
    {
        foreach (var model in Collections)
        {
            Assert.Contains(BclManifest.Entries, e => e.Model == model);
            Assert.NotNull(BclRegistry.HandlerFor(model));
        }
    }

    [Fact]
    public void ACollectionHandlerRefusesASiteOfAnotherModel_OrWithNoEntry()
    {
        foreach (var model in Collections)
        {
            var other = BclManifest.Entries.First(e => e.Model == Collections.First(m => m != model));
            Assert.Contains("without a manifest entry", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite(), model)).Message);
            Assert.Contains(other.Model.ToString(), Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = other }, model)).Message);
        }
    }

    [Fact]
    public void TheImmutableAndLinqMembers_ResolveToTheirOwnModel()
    {
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var (id, model) in new[]
        {
            ("F:System.Collections.Immutable.ImmutableList`1.Empty", BclModel.ImmutableEmpty),
            ("M:System.Collections.Immutable.ImmutableArray.Create``1(``0)", BclModel.ImmutableCreate),
            ("M:System.Collections.Immutable.ImmutableList`1.Add(`0)", BclModel.ImmutableSequenceUpdate),
            ("P:System.Collections.Immutable.ImmutableArray`1.Length", BclModel.ImmutableSequenceProperty),
            ("P:System.Collections.Immutable.ImmutableDictionary`2.Item(`0)", BclModel.ImmutableIndexer),
            ("M:System.Collections.Immutable.ImmutableDictionary`2.ContainsKey(`0)", BclModel.ImmutableDictionaryOperation),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.Contains(`0)", BclModel.ImmutableSetOperation),
            ("M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery),
        })
        {
            var symbol = Assert.Single(DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation));
            Assert.True(BclRegistry.TryResolve(symbol, out var entry, out _), id);
            Assert.Equal(model, entry.Model);
        }
    }

        [Fact]
    public void TheParamsArrayCreateOverloads_ResolveToTheirEntry()
    {
        // The params array overloads of Create have an entry since A3 (gate: the items are written out at the call); GroupBy too.
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var id in new[] { "M:System.Collections.Immutable.ImmutableArray.Create``1(``0[])", "M:System.Collections.Immutable.ImmutableList.Create``1(``0[])" })
        {
            foreach (var symbol in DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation))
            {
                Assert.True(BclRegistry.TryResolve(symbol, out var entry, out _), id);
                Assert.Equal(id, entry.DocId);
            }
        }
    }

    [Fact]
    public void ALastGroupHandlerRefusesASiteOfAnotherModel_OrWithNoEntry()
    {
        foreach (var model in LastGroup)
        {
            var other = BclManifest.Entries.First(e => e.Model == LastGroup.First(m => m != model));
            Assert.Contains("without a manifest entry", Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite(), model)).Message);
            Assert.Contains(other.Model.ToString(), Assert.Throws<ContractLoweringException>(() => BclRegistry.Require(new BclSite { Entry = other }, model)).Message);
        }
    }

    [Fact]
    public void TheLastGroupMembers_ResolveToTheirOwnModel()
    {
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var (id, model) in new[]
        {
            ("M:System.Char.IsDigit(System.Char)", BclModel.CharIntrinsic),
            ("F:System.String.Empty", BclModel.StringEmpty),
            ("F:System.Boolean.TrueString", BclModel.Opaque),
            ("P:System.Collections.Generic.KeyValuePair`2.Key", BclModel.Opaque),
            ("M:System.ValueTuple`2.#ctor(`0,`1)", BclModel.CompositeConstruction),
            ("F:System.ValueTuple`2.Item1", BclModel.TupleItem),
            ("F:System.Guid.Empty", BclModel.GuidEmpty),
            ("M:System.Nullable`1.#ctor(`0)", BclModel.NullableOperation),
            ("P:System.Nullable`1.HasValue", BclModel.NullableOperation),
            ("P:System.Nullable`1.Value", BclModel.NullableOperation),
            ("M:System.Guid.Equals(System.Guid)", BclModel.StructEquality),
            ("M:System.Guid.op_LessThan(System.Guid,System.Guid)", BclModel.StructOrdering),
        })
        {
            var symbol = Assert.Single(DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation));
            Assert.True(BclRegistry.TryResolve(symbol, out var entry, out _), id);
            Assert.Equal(model, entry.Model);
        }
    }

    [Fact]
    public void TheStructOperatorKeys_AreTheManifestEntriesOfGuidAndTimeOnly()
    {
        var compilation = CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var guid = compilation.GetSpecialType(SpecialType.System_Int32);
        Assert.Null(BclRegistry.StructOperatorDocId(guid, BinaryOperatorKind.Equals));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var typeId in new[] { "T:System.Guid", "T:System.TimeOnly" })
        {
            var type = (ITypeSymbol)Assert.Single(DocumentationCommentId.GetSymbolsForDeclarationId(typeId, compilation));
            foreach (var kind in Enum.GetValues<BinaryOperatorKind>())
            {
                if (BclRegistry.StructOperatorDocId(type, kind) is { } id)
                {
                    Assert.True(BclManifest.TryGet(id, out var entry), id);
                    Assert.Equal(kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals ? BclModel.StructEquality : BclModel.StructOrdering, entry.Model);
                    keys.Add(id);
                }
            }
        }

        // Every operator entry of the two models is reached by its key.
        foreach (var entry in BclManifest.Entries.Where(e => e.Model is BclModel.StructEquality or BclModel.StructOrdering && e.DocId.Contains(".op_")))
        {
            Assert.Contains(entry.DocId, keys);
        }
    }

    [Fact]
    public void TheNullableKeys_AreTheManifestEntries()
    {
        foreach (var id in new[]
        {
            BclRegistry.NullableConversionDocId(unwrapping: true), BclRegistry.NullableConversionDocId(unwrapping: false),
            BclRegistry.NullableConstructorDocId(0), BclRegistry.NullableConstructorDocId(1), BclRegistry.NullableHasValueDocId,
        })
        {
            Assert.True(BclManifest.TryGet(id, out var entry), id);
            Assert.Equal(BclModel.NullableOperation, entry.Model);
        }
    }
}
