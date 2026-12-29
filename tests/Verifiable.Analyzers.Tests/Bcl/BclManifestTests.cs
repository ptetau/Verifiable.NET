using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Bcl;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #131, step A1: the manifest of the framework members the analyzers model (<c>src/Verifiable.Analyzers/Bcl/BclManifest.cs</c>)
/// agrees with the reference assemblies, with the A0 snapshot (<c>bcl-trusted-today.txt</c>), and with the runtime: every
/// <c>Throws</c> witness throws what it says, and the analyzer rejects it unless the entry says the lowerer checks nothing.
/// Set <c>VERIFIABLE_BCL_WITNESS_DIR</c> to a folder to also write the witnesses as a program (<c>witnesses.dll</c>) that can be run
/// on another runtime: <c>dotnet exec --runtimeconfig witnesses.runtimeconfig.json --fx-version 11.0.0 witnesses.dll</c>.
/// </summary>
public class BclManifestTests
{
    /// <summary>
    /// Members the snapshot marks as accepted by the gatekeeper and modelled (or opaque) by the lowerer that the manifest leaves out.
    /// Each needs a reason. There are none: the manifest lists every one of them (members that are modelled wrongly or throw
    /// unchecked are listed with a <see cref="BclObligationKind.None"/> throw, not left out).
    /// </summary>
    private static readonly Dictionary<string, string> Exclusions = new(StringComparer.Ordinal);

    /// <summary>
    /// Entries whose argument gate the probe's call shape cannot meet (a receiver from a static readonly field, items written
    /// out, groups consumed by Any or All, a comparison with default, an out local, a boxed
    /// argument of a known type), so the snapshot shows them refused. Each has its own program in
    /// <see cref="BclTrustTests.GatedShapes"/> that meets the gate (accepted and proved) and one that does not (VER006).
    /// </summary>
    internal static readonly Dictionary<string, string> ShapeOnly = new(StringComparer.Ordinal)
    {
        ["M:System.Text.RegularExpressions.Regex.IsMatch(System.String)"] = "the receiver is a static readonly field or a [GeneratedRegex]",
        ["M:System.String.Join(System.String,System.String[])"] = "items written out",
        ["M:System.String.Join(System.String,System.ReadOnlySpan{System.String})"] = "items written out",
        ["M:System.String.Join(System.String,System.Collections.Generic.IEnumerable{System.String})"] = "items written out",
        ["M:System.String.Join(System.Char,System.String[])"] = "items written out",
        ["M:System.String.Join(System.Char,System.ReadOnlySpan{System.String})"] = "items written out",
        ["M:System.Collections.Immutable.ImmutableArray.Create``1(``0[])"] = "items written out",
        ["M:System.Collections.Immutable.ImmutableArray.Create``1(System.ReadOnlySpan{``0})"] = "items written out",
        ["M:System.Collections.Immutable.ImmutableList.Create``1(``0[])"] = "items written out",
        ["M:System.Collections.Immutable.ImmutableList.Create``1(System.ReadOnlySpan{``0})"] = "items written out",
        ["M:System.Collections.Immutable.ImmutableArray`1.op_Equality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})"] = "compared with default",
        ["M:System.Collections.Immutable.ImmutableArray`1.op_Inequality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})"] = "compared with default",
        ["M:System.DateOnly.Equals(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.DateOnly.CompareTo(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.DateTime.Equals(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.DateTime.CompareTo(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.DateTimeOffset.Equals(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.TimeSpan.Equals(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.TimeSpan.CompareTo(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.TimeOnly.Equals(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.TimeOnly.CompareTo(System.Object)"] = "a boxed value of a known type, or null",
        ["M:System.ValueType.Equals(System.Object)"] = "the receiver is a struct, not ValueType",
        ["M:System.IEquatable`1.Equals(`0)"] = "the receiver is a type parameter, not IEquatable<T>",
        ["M:System.Collections.Generic.EqualityComparer`1.Equals(`0,`0)"] = "the receiver is EqualityComparer<T>.Default",
        ["M:System.Linq.Enumerable.GroupBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})"] = "the groups consumed by Any or All",
        ["M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Generic.IEnumerable{`0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableList`1.AddRange(System.Collections.Generic.IEnumerable{`0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableList.IndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableList.LastIndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableArray.CreateRange``1(System.Collections.Generic.IEnumerable{``0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableList.CreateRange``1(System.Collections.Generic.IEnumerable{``0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableArray.ToImmutableArray``1(System.Collections.Generic.IEnumerable{``0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableList.ToImmutableList``1(System.Collections.Generic.IEnumerable{``0})"] = "an immutable collection argument",
        ["M:System.Linq.Enumerable.Concat``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``0})"] = "an immutable second sequence",
        ["M:System.Linq.Enumerable.Zip``2(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``1})"] = "an immutable second sequence",
        ["M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0)"] = "an immutable dictionary",
        ["M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0,``1)"] = "an immutable dictionary",
        ["M:System.Collections.Immutable.ImmutableDictionary`2.SetItems(System.Collections.Generic.IEnumerable{System.Collections.Generic.KeyValuePair{`0,`1}})"] = "an immutable dictionary argument",
        ["M:System.Collections.Immutable.ImmutableDictionary`2.RemoveRange(System.Collections.Generic.IEnumerable{`0})"] = "an immutable collection argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.Union(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.Intersect(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.Except(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.SymmetricExcept(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.IsSubsetOf(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.IsSupersetOf(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSubsetOf(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSupersetOf(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.Overlaps(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.Collections.Immutable.ImmutableHashSet`1.SetEquals(System.Collections.Generic.IEnumerable{`0})"] = "an immutable set argument",
        ["M:System.String.Concat(System.String[])"] = "items written out",
        ["M:System.String.Concat(System.ReadOnlySpan{System.String})"] = "items written out",
        ["M:System.Byte.TryParse(System.String,System.IFormatProvider,System.Byte@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Byte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Byte@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.Int16.TryParse(System.String,System.IFormatProvider,System.Int16@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int16@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.Int32.TryParse(System.String,System.IFormatProvider,System.Int32@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int32@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.Int64.TryParse(System.String,System.IFormatProvider,System.Int64@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int64@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.SByte.TryParse(System.String,System.IFormatProvider,System.SByte@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.SByte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.SByte@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.UInt16.TryParse(System.String,System.IFormatProvider,System.UInt16@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt16@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.UInt32.TryParse(System.String,System.IFormatProvider,System.UInt32@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt32@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.UInt64.TryParse(System.String,System.IFormatProvider,System.UInt64@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt64@)"] = "the provider is CultureInfo.InvariantCulture and the style NumberStyles.Integer",
        ["M:System.Decimal.TryParse(System.String,System.IFormatProvider,System.Decimal@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Decimal.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Decimal@)"] = "the provider is CultureInfo.InvariantCulture and NumberStyles.Integer/Number",
        ["M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.DateOnly@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@)"] = "the provider is CultureInfo.InvariantCulture and DateTimeStyles.None",
        ["M:System.DateOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@)"] = "supported exact format, CultureInfo.InvariantCulture, and DateTimeStyles.None",
        ["M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.TimeOnly@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@)"] = "the provider is CultureInfo.InvariantCulture and DateTimeStyles.None",
        ["M:System.TimeOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@)"] = "supported exact format, CultureInfo.InvariantCulture, and DateTimeStyles.None",
        ["M:System.DateTime.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@)"] = "CultureInfo.InvariantCulture and universal no-current-date styles",
        ["M:System.DateTime.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@)"] = "supported exact format, CultureInfo.InvariantCulture, and DateTimeStyles.None",
        ["M:System.DateTimeOffset.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTimeOffset@)"] = "supported exact format, CultureInfo.InvariantCulture, and DateTimeStyles.None",
        ["M:System.TimeSpan.TryParse(System.String,System.IFormatProvider,System.TimeSpan@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.TimeSpan@)"] = "supported exact format and CultureInfo.InvariantCulture",
        ["M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.TimeSpanStyles,System.TimeSpan@)"] = "supported exact format, CultureInfo.InvariantCulture, and TimeSpanStyles.None",
        ["M:System.Guid.TryParse(System.String,System.IFormatProvider,System.Guid@)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Guid.TryParseExact(System.String,System.String,System.Guid@)"] = "supported constant Guid format",
        ["M:System.Boolean.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Byte.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.SByte.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int16.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt16.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int32.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt32.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int64.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt64.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.IntPtr.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UIntPtr.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Int128.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.UInt128.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Decimal.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.Decimal.ToString(System.String,System.IFormatProvider)"] = "fixed precision format and CultureInfo.InvariantCulture",
        ["M:System.DateOnly.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.DateOnly.ToString(System.String,System.IFormatProvider)"] = "supported constant format and CultureInfo.InvariantCulture",
        ["M:System.TimeOnly.ToString(System.IFormatProvider)"] = "the provider is CultureInfo.InvariantCulture",
        ["M:System.TimeOnly.ToString(System.String,System.IFormatProvider)"] = "supported constant format and CultureInfo.InvariantCulture",
        ["M:System.DateTime.ToString(System.String,System.IFormatProvider)"] = "Kind-independent constant format and CultureInfo.InvariantCulture",
        ["M:System.DateTimeOffset.ToString(System.String,System.IFormatProvider)"] = "supported constant format and CultureInfo.InvariantCulture",
        ["M:System.TimeSpan.ToString(System.String,System.IFormatProvider)"] = "supported constant format and CultureInfo.InvariantCulture",
        ["M:System.Guid.ToString(System.String)"] = "supported constant Guid format",
        ["M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})"] = "the comparer is StringComparer.Ordinal",
        ["M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})"] = "the comparer is StringComparer.Ordinal",
        ["M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})"] = "the comparer is StringComparer.Ordinal",
        ["M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})"] = "the comparer is StringComparer.Ordinal",
        ["M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})"] = "called on the OrderBy itself",
        ["M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})"] = "called on the OrderBy itself, with StringComparer.Ordinal",
        ["M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})"] = "called on the OrderBy itself",
        ["M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})"] = "called on the OrderBy itself, with StringComparer.Ordinal",
    };

    private sealed record SnapshotRow(string DocId, bool Accepted, bool Modelled, bool Opaque);

    private static string SnapshotPath([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "bcl-trusted-today.txt");

    private static List<SnapshotRow> ReadSnapshot()
    {
        var rows = new List<SnapshotRow>();
        foreach (var line in File.ReadAllLines(SnapshotPath()))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            var lowerer = c[2];
            var literal = c[3] == "same" ? lowerer : c[3];
            rows.Add(new SnapshotRow(c[0], c[1] == "accepted" || c[1].EndsWith("/literals:accepted", StringComparison.Ordinal), lowerer == "modelled" || literal == "modelled",
                lowerer == "opaque" || literal == "opaque"));
        }

        return rows;
    }

    private static CSharpCompilation ReferenceCompilation() => CSharpCompilation.Create("BclRefs", references: BclMemberProbe.LoadReferences(),
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    [Fact]
    public void EveryDocId_ResolvesToExactlyOneMember()
    {
        var compilation = ReferenceCompilation();
        var problems = new List<string>();
        foreach (var entry in BclManifest.Entries)
        {
            var found = BclMemberProbe.SymbolsForDocId(entry.DocId, compilation);
            if (found.Length == 1) continue;
            // A struct with no constructor of its own: `new S()` is the all-zero value; the ID names the struct's implicit constructor.
            if (found.Length == 0 && entry.DocId.EndsWith(".#ctor", StringComparison.Ordinal) &&
                DocumentationCommentId.GetSymbolsForDeclarationId("T:" + entry.DocId[2..^6], compilation) is [INamedTypeSymbol { IsValueType: true } type] &&
                BclManifest.KeyOfDefaultConstruction(type) == entry.DocId)
            {
                continue;
            }

            problems.Add($"{entry.DocId}: {found.Length} members");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void DocIds_AreUnique_AndKeyOfAgreesWithThem()
    {
        Assert.Equal(BclManifest.Entries.Count, BclManifest.Entries.Select(e => e.DocId).Distinct(StringComparer.Ordinal).Count());
        var compilation = ReferenceCompilation();
        foreach (var entry in BclManifest.Entries)
        {
            foreach (var symbol in BclMemberProbe.SymbolsForDocId(entry.DocId, compilation))
            {
                Assert.Equal(entry.DocId, BclManifest.KeyOf(symbol));
                Assert.Same(entry, BclManifest.Find(symbol));
                if (symbol is IPropertySymbol { GetMethod: { } getter })
                {
                    Assert.Equal(entry.DocId, BclManifest.KeyOf(getter));
                }
            }
        }
    }

    [Fact]
    public void KeyOf_UsesTheDefinition_OfAnExtensionCalledAsInstanceAndOfAConstructedMember()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using System.Collections.Immutable; using System.Linq;
            class C { bool M(ImmutableArray<int> a, ImmutableList<int> l) { var x = a.Any(); var y = l.Count; return x; } }
            """);
        var compilation = CSharpCompilation.Create("K", [tree], BclMemberProbe.LoadReferences());
        var model = compilation.GetSemanticModel(tree);
        var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Select(i => model.GetSymbolInfo(i).Symbol!).ToList();
        Assert.Equal("M:System.Linq.ImmutableArrayExtensions.Any``1(System.Collections.Immutable.ImmutableArray{``0})", BclManifest.KeyOf(calls.Single()));
        var count = tree.GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>().Single(m => m.Name.Identifier.Text == "Count");
        Assert.Equal("P:System.Collections.Immutable.ImmutableList`1.Count", BclManifest.KeyOf(model.GetSymbolInfo(count).Symbol!));
        Assert.Null(BclManifest.KeyOf(compilation.GetSpecialType(SpecialType.System_Int32)));
    }

    [Fact]
    public void Manifest_IsASubsetOfWhatTheSnapshotAccepts_AndModelsOrKeepsOpaque()
    {
        var snapshot = ReadSnapshot().ToDictionary(r => r.DocId, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var entry in BclManifest.Entries)
        {
            if (!snapshot.TryGetValue(entry.DocId, out var row)) { problems.Add($"{entry.DocId}: not in the snapshot"); continue; }
            if (ShapeOnly.ContainsKey(entry.DocId)) continue;
            if (!row.Accepted) problems.Add($"{entry.DocId}: the gatekeeper does not accept it");
            if (!row.Modelled && !row.Opaque) problems.Add($"{entry.DocId}: the lowerer neither models it nor keeps it opaque");
            if ((entry.Model == BclModel.Opaque) != (!row.Modelled && row.Opaque))
                problems.Add($"{entry.DocId}: {entry.Model}, but the snapshot says modelled={row.Modelled} opaque={row.Opaque}");
            if (entry.Model == BclModel.Opaque && (entry.Use != BclUse.Code || entry.Throws.Any(t => t.Obligation != BclObligationKind.None)))
                problems.Add($"{entry.DocId}: an opaque member is for code only, and total (or its throw is listed as unchecked)");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void EveryAcceptedAndModelledMember_IsInTheManifest_OrExcludedWithAReason()
    {
        var missing = ReadSnapshot()
            .Where(r => r.Accepted && (r.Modelled || r.Opaque) && !BclManifest.TryGet(r.DocId, out _) && !Exclusions.ContainsKey(r.DocId))
            .Select(r => r.DocId).ToList();
        Assert.True(missing.Count == 0, "Not in the manifest and not excluded:\n" + string.Join("\n", missing));
        Assert.All(Exclusions, e => Assert.False(string.IsNullOrWhiteSpace(e.Value)));
        Assert.All(Exclusions.Keys, k => Assert.False(BclManifest.TryGet(k, out _), $"{k} is excluded and listed"));
    }

    [Fact]
    public void EveryEntry_IsWellFormed()
    {
        foreach (var e in BclManifest.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Area), e.DocId);
            Assert.Contains(e.Use, new[] { BclUse.Code, BclUse.Spec, BclUse.Both });
            foreach (var t in e.Throws)
            {
                Assert.False(string.IsNullOrWhiteSpace(t.Witness), e.DocId);
                if (t.Obligation == BclObligationKind.Gate) Assert.False(string.IsNullOrWhiteSpace(e.ArgumentGate), $"{e.DocId} has a Gate throw but no ArgumentGate");
            }
        }
    }

    /// <summary>The modelled entries (not <see cref="BclModel.Opaque"/>) that have no registered edge sweep (#335).</summary>
    internal static List<string> EntriesWithoutSweep(IEnumerable<BclEntry> entries, IReadOnlyDictionary<string, BclEdgeSweep.Plan> plans) =>
        entries.Where(e => e.Model != BclModel.Opaque && !(plans.TryGetValue(e.DocId, out var plan) && IsRealSweep(plan)))
            .Select(e => e.DocId).ToList();

    /// <summary>A plan with calls, every value of every parameter in them, and no <c>default(T)</c> fallback for a type with no listed reason.</summary>
    private static bool IsRealSweep(BclEdgeSweep.Plan plan) =>
        plan.Cases.Count > 0 && plan.CoversEveryValue() && (plan.FallbackTypes ?? []).All(BclEdgeSweep.DefaultOnly.ContainsKey);

    private static string Why(string docId) =>
        BclEdgeSweep.Unplanned.GetValueOrDefault(docId) ?? "only default(" + string.Join(", ", BclEdgeSweep.Plans()[docId].FallbackTypes ?? []) + ") for a type with no listed reason";

    [Fact]
    public void EveryModelledEntry_HasAnEdgeSweep()
    {
        var missing = EntriesWithoutSweep(BclManifest.Entries, BclEdgeSweep.Plans());
        Assert.True(missing.Count == 0, $"{missing.Count} modelled entries have no edge sweep:\n" + string.Join('\n', missing.Take(20).Select(m => m + "  " + Why(m))));
    }

    [Fact]
    public void TheSweepEnforcement_FailsWhenAModelledEntryHasNoSweep_OrAnIncompleteOne()
    {
        var plans = BclEdgeSweep.Plans();
        var victim = BclManifest.Entries.First(e => e.Model == BclModel.IndexRangeMember);
        Assert.Empty(EntriesWithoutSweep(BclManifest.Entries, plans));

        // One entry's sweep is left out.
        var without = plans.Where(kv => !string.Equals(kv.Key, victim.DocId, StringComparison.Ordinal)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        Assert.Equal([victim.DocId], EntriesWithoutSweep(BclManifest.Entries, without), StringComparer.Ordinal);

        // A sweep with no call, and one that leaves a value of a parameter out, count as no sweep.
        var plan = plans.Values.First(p => p.Domains.Count > 0 && p.Domains.Any(d => d.Count > 1) && p.Cases.Count > 2);
        var empty = new Dictionary<string, BclEdgeSweep.Plan>(plans, StringComparer.Ordinal) { [plan.Entry.DocId] = plan with { Cases = [] } };
        Assert.Equal([plan.Entry.DocId], EntriesWithoutSweep(BclManifest.Entries, empty), StringComparer.Ordinal);
        var firstOnly = plan.Cases.Where(c => c.Args.Select((a, i) => string.Equals(a, plan.Domains[i][0], StringComparison.Ordinal)).All(same => same)).ToList();
        var partial = new Dictionary<string, BclEdgeSweep.Plan>(plans, StringComparer.Ordinal) { [plan.Entry.DocId] = plan with { Cases = firstOnly } };
        Assert.Equal([plan.Entry.DocId], EntriesWithoutSweep(BclManifest.Entries, partial), StringComparer.Ordinal);

        // A plan that only falls back to default(T) for a type with no listed reason is no sweep; with a reason it is one.
        var unlisted = plans.Values.First(p => p.FallbackTypes is { Count: > 0 });
        var invented = new Dictionary<string, BclEdgeSweep.Plan>(plans, StringComparer.Ordinal) { [plan.Entry.DocId] = plan with { FallbackTypes = ["global::Some.Type"] } };
        Assert.Equal([plan.Entry.DocId], EntriesWithoutSweep(BclManifest.Entries, invented), StringComparer.Ordinal);
        Assert.All(unlisted.FallbackTypes!, t => Assert.True(BclEdgeSweep.DefaultOnly.ContainsKey(t), t));
        Assert.All(BclEdgeSweep.DefaultOnly.Keys, t => Assert.Contains(plans.Values, p => p.FallbackTypes is { } f && f.Contains(t, StringComparer.Ordinal)));

        // An opaque member is total and has no model to sweep: it needs none.
        Assert.DoesNotContain(BclManifest.Entries.Where(e => e.Model == BclModel.Opaque), e => EntriesWithoutSweep([e], new Dictionary<string, BclEdgeSweep.Plan>(StringComparer.Ordinal)).Count > 0);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Witnesses

    private sealed record Witness(int Id, string DocId, BclThrow Throw);

    private static List<Witness> Witnesses() =>
        BclManifest.Entries.SelectMany(e => e.Throws.Select(t => (e, t))).Select((p, i) => new Witness(i, p.e.DocId, p.t)).ToList();

    /// <summary>
    /// Whether the heavy witnesses (<see cref="BclThrow.Heavy"/>: a string or array past the CLR's size limit, #272) run too. They
    /// need gigabytes at run time and the whole Z3 budget in the analyzer, so they run only when asked for.
    /// </summary>
    private static bool RunHeavyWitnesses => string.Equals(Environment.GetEnvironmentVariable("VERIFIABLE_BCL_HEAVY_WITNESSES"), "1", StringComparison.Ordinal);

    private static List<Witness> WitnessesToRun() => Witnesses().Where(w => w.Throw.Heavy is null || RunHeavyWitnesses).ToList();

    private const string Usings = "using System; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using System.Text.RegularExpressions;\n";

    private static string RuntimeSource(List<Witness> witnesses)
    {
        var sb = new StringBuilder(Usings);
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine("public static class Witnesses {");
        foreach (var w in witnesses) sb.AppendLine($"  public static void W{w.Id}() {{ {w.Throw.Witness} }}");
        sb.AppendLine("  public static int Main(string[] args) {");
        sb.AppendLine("    var failures = 0;");
        sb.AppendLine("    foreach (var m in typeof(Witnesses).GetMethods().Where(m => m.Name.StartsWith(\"W\") && m.GetParameters().Length == 0)) {");
        sb.AppendLine("      string result = \"none\";");
        sb.AppendLine("      try { m.Invoke(null, null); } catch (System.Reflection.TargetInvocationException e) { result = e.InnerException.GetType().FullName; } catch (Exception e) { result = e.GetType().FullName; }");
        sb.AppendLine("      Console.WriteLine(m.Name + \"\\t\" + result);");
        sb.AppendLine("    }");
        sb.AppendLine("    return failures;");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static byte[] CompileWitnesses(List<Witness> witnesses)
    {
        var compilation = CSharpCompilation.Create("witnesses", [CSharpSyntaxTree.ParseText(RuntimeSource(witnesses))],
            BclMemberProbe.LoadReferences(), new CSharpCompilationOptions(OutputKind.ConsoleApplication, allowUnsafe: false));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d =>
            $"{d.GetMessage()}  [{witnesses.ElementAtOrDefault(Math.Max(0, d.Location.GetLineSpan().StartLinePosition.Line - 3))?.DocId}]")));
        return stream.ToArray();
    }

    [Fact]
    public void EveryWitness_ThrowsTheNamedException_OnTheTestRuntime()
    {
        var witnesses = Witnesses();
        var bytes = CompileWitnesses(witnesses);
        var toRun = WitnessesToRun();

        if (Environment.GetEnvironmentVariable("VERIFIABLE_BCL_WITNESS_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "witnesses.dll"), bytes);
            File.WriteAllText(Path.Combine(dir, "witnesses.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net8.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"8.0.0\"},\"rollForward\":\"Major\"}}");
        }

        var assembly = Assembly.Load(bytes);
        var type = assembly.GetType("Witnesses")!;
        var problems = new List<string>();
        foreach (var w in toRun)
        {
            string actual = "none";
            try { type.GetMethod("W" + w.Id)!.Invoke(null, null); }
            catch (TargetInvocationException e) { actual = e.InnerException!.GetType().FullName!; }
            var expected = Type.GetType(w.Throw.ClrException + ", System.Private.CoreLib") ?? Type.GetType(w.Throw.ClrException + ", System.Collections")
                ?? Type.GetType(w.Throw.ClrException)!;
            var thrown = actual == "none" ? null : Type.GetType(actual + ", System.Private.CoreLib") ?? Type.GetType(actual + ", System.Text.RegularExpressions") ?? Type.GetType(actual);
            var ok = w.Throw.SizeLimit
                ? actual is "System.OutOfMemoryException" or "System.OverflowException"
                : thrown is not null && expected.IsAssignableFrom(thrown);
            if (!ok)
                problems.Add($"{w.DocId}: expected {w.Throw.ClrException}, got {actual}: {w.Throw.Witness}");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} of {toRun.Count} witnesses:\n" + string.Join('\n', problems));
    }

    [Fact]
    public void EveryHeavyWitness_SaysWhy_AndIsASizeLimitThrow()
    {
        var heavy = Witnesses().Where(w => w.Throw.Heavy is not null).ToList();
        Assert.NotEmpty(heavy);
        Assert.All(heavy, w =>
        {
            Assert.False(string.IsNullOrWhiteSpace(w.Throw.Heavy), w.DocId);
            Assert.True(w.Throw.SizeLimit, w.DocId);
        });
    }

    /// <summary>
    /// #272: past the size limit the runtime throws OutOfMemoryException, or OverflowException on some OSes and sizes (macOS,
    /// for <c>"ab".PadRight(int.MaxValue)</c>). So a size-limit throw names their base type and is a precondition, which the
    /// lowerer checks whatever the type, and its witness must throw one of the two (not any SystemException).
    /// </summary>
    [Fact]
    public void EverySizeLimitThrow_NamesTheBaseOfBothExceptions_AndIsAPrecondition()
    {
        var sizeLimits = Witnesses().Where(w => w.Throw.SizeLimit).ToList();
        Assert.NotEmpty(sizeLimits);
        Assert.All(sizeLimits, w =>
        {
            Assert.Equal("System.SystemException", w.Throw.ClrException);
            Assert.Equal(BclObligationKind.Precondition, w.Throw.Obligation);
        });
        Assert.True(typeof(SystemException).IsAssignableFrom(typeof(OutOfMemoryException)));
        Assert.True(typeof(SystemException).IsAssignableFrom(typeof(OverflowException)));
    }

    /// <summary>
    /// A witness the analyzer cannot even set up (VER006 for the value it needs, such as <c>Int128.MaxValue</c>, or VER101 for a null it
    /// cannot model) is rejected, but not for the throw. Such a witness shows nothing about the obligation, so it only has to be rejected.
    /// </summary>
    private static bool Inconclusive(IEnumerable<string> ids) => ids.All(i => i is "VER006" or "VER101");

    [Fact]
    public async Task TheAnalyzerRejectsEveryWitness_ExceptWhereTheEntrySaysItChecksNothing()
    {
        var witnesses = WitnessesToRun();
        var sb = new StringBuilder(Usings).AppendLine("using Verifiable.Contracts;\n[Verifiable]\npublic static class Witnesses {");
        foreach (var w in witnesses) sb.AppendLine($"  public static void W{w.Id}() {{ {w.Throw.Witness} }}");
        sb.AppendLine("}");
        var source = sb.ToString();

        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new Smt.VerifiableSmtAnalyzer());
        var tree = CSharpSyntaxTree.ParseText(source);
        var methods = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().ToDictionary(m => m.Identifier.Text);
        var rejected = new HashSet<int>();
        var ids = new Dictionary<int, SortedSet<string>>();
        foreach (var d in diags.Where(d => (d.Severity == DiagnosticSeverity.Error || d.Id == "VER101") && d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Id != "VER104"))
        {
            var line = d.Location.GetLineSpan().StartLinePosition.Line;
            var text = source.Split('\n')[line];
            var name = text.Trim().Split('(')[0].Split(' ').Last();
            if (name.StartsWith('W') && int.TryParse(name[1..], out var id)) { rejected.Add(id); (ids.TryGetValue(id, out var set) ? set : ids[id] = new SortedSet<string>()).Add(d.Id); }
        }

        var report = Environment.GetEnvironmentVariable("VERIFIABLE_BCL_REPORT");
        if (report is { Length: > 0 })
        {
            File.WriteAllLines(report, witnesses.Select(w => $"{(rejected.Contains(w.Id) ? "rejected:" + string.Join(",", ids[w.Id]) : "ACCEPTED")}\t{w.Throw.Obligation}\t{w.DocId}\t{w.Throw.Witness}")
                .Concat(diags.Select(d => "DIAG\t" + d.Id + "\t" + d.Severity + "\t" + d.Location.GetLineSpan().StartLinePosition.Line + "\t" + d.GetMessage())));
        }

        var problems = new List<string>();
        foreach (var w in witnesses)
        {
            var isRejected = rejected.Contains(w.Id);
            var proved = isRejected && ids[w.Id].Overlaps(new[] { "VER102", "VER103" });
            if (w.Throw.Obligation == BclObligationKind.None && isRejected)
                problems.Add($"{w.DocId}: marked as unchecked (None) but the analyzer now rejects it ({string.Join(",", ids[w.Id])}); mark it with the obligation: {w.Throw.Witness}");
            if (w.Throw.Obligation != BclObligationKind.None && !isRejected)
                problems.Add($"{w.DocId}: says {w.Throw.Obligation} but the analyzer accepts a call that throws {w.Throw.ClrException}: {w.Throw.Witness}");
            if (w.Throw.Obligation is not (BclObligationKind.None or BclObligationKind.Gate) && isRejected && !proved && !Inconclusive(ids[w.Id]))
                problems.Add($"{w.DocId}: says {w.Throw.Obligation} but the analyzer rejects it as {string.Join(",", ids[w.Id])}, not as a failed obligation (VER102): {w.Throw.Witness}");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} of {witnesses.Count}:\n" + string.Join("\n", problems));
    }
}
