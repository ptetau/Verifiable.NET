using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #131, step A4: the manifest and the lowerer agree. Each test lowers a probe call of every manifest entry (the
/// probe of <see cref="BclMemberProbe"/>, no solver) and compares what the lowerer did with what the entry says:
/// its model (an opaque entry is a fresh value, every other one is modelled, none is refused) and its throws (a call
/// emits an obligation of each listed kind). Entries the probe's call shape cannot meet (<see cref="BclManifestTests.ShapeOnly"/>)
/// are checked on the programs of <see cref="BclTrustTests.GatedShapes"/> that meet their gate.
/// </summary>
public class BclAgreementTests
{
    private static string SnapshotPath([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "bcl-trusted-today.txt");

    private sealed record Row(string Gatekeeper, string Lowerer, string Constants)
    {
        public bool Accepted => Gatekeeper == "accepted" || Gatekeeper.EndsWith("/literals:accepted", StringComparison.Ordinal);

        public string Effective(string column) => column == "same" ? Lowerer : column;

        /// <summary>Modelled with the probe's call shape or with literals.</summary>
        public bool Modelled => Lowerer == "modelled" || Effective(Constants) == "modelled";

        public bool Opaque => Lowerer == "opaque" || Effective(Constants) == "opaque";

        public bool Refused => Lowerer == "refused" || Effective(Constants) == "refused";
    }

    private static Dictionary<string, Row> ReadSnapshot() =>
        File.ReadAllLines(SnapshotPath()).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t'))
            .ToDictionary(c => c[0], c => new Row(c[1], c[2], c[3]), StringComparer.Ordinal);

    private static readonly Lazy<Dictionary<string, BclMemberProbe.Detail>> Details = new(() =>
    {
        var details = new Dictionary<string, BclMemberProbe.Detail>(StringComparer.Ordinal);
        BclMemberProbe.RunWithDetails(details);
        return details;
    });

    private static readonly string[] ThrowKinds = ["Precondition", "Overflow", "DivisionByZero", "CollectionBounds"];

    /// <summary>The obligation kinds a probe emits beyond those of its empty-body baseline (the parameters alone).</summary>
    private static HashSet<string> MemberKinds(BclMemberProbe.Detail d)
    {
        var baseline = d.Baseline?.ObligationKinds ?? [];
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var l in new[] { d.Plain, d.Constants })
        {
            if (l is null) continue;
            foreach (var k in l.ObligationKinds.Distinct()) kinds.Add(k);
        }

        kinds.ExceptWith(baseline);
        return kinds;
    }

    // ------------------------------------------------------------------------------------------------------------
    // The shape-only entries are lowered from the programs that meet their gate.

    private static readonly Lazy<Dictionary<string, BclMemberProbe.Lowering>> ShapeLowerings = new(() =>
    {
        var result = new Dictionary<string, BclMemberProbe.Lowering>(StringComparer.Ordinal);
        foreach (var row in BclTrustTests.GatedShapes())
        {
            var docId = (string)row[0];
            var source = (string)row[1];
            var version = (LanguageVersion)row[3];
            var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(version));
            var compilation = CSharpCompilation.Create("Shape", [tree], AnalyzerTestHarness.CollectDefaultReferences(null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var model = compilation.GetSemanticModel(tree);
            var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "M");
            result[docId] = BclMemberProbe.Lower(compilation, model, method);
        }

        return result;
    });

    /// <summary>
    /// The obligation kinds the lowerer emits for each witness (<see cref="BclThrow.Witness"/>), the statements that throw:
    /// the call with the argument that makes it throw (a null receiver needs a nullable one, which the probe's parameter is not).
    /// </summary>
    private static readonly Lazy<Dictionary<BclThrow, BclMemberProbe.Lowering>> WitnessLowerings = new(() =>
    {
        var throws = BclManifest.Entries.SelectMany(e => e.Throws).ToList();
        var sb = new System.Text.StringBuilder("#nullable enable\n#pragma warning disable\nusing System; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using System.Text.RegularExpressions;\nusing Verifiable.Contracts;\n[Verifiable]\npublic static class Witnesses {\n");
        for (var i = 0; i < throws.Count; i++) sb.Append("  public static void W").Append(i).Append("() { ").Append(throws[i].Witness).Append(" }\n");
        sb.Append("}\n");
        var tree = CSharpSyntaxTree.ParseText(sb.ToString(), new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create("WitnessLowering", [tree], BclMemberProbe.LoadReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var model = compilation.GetSemanticModel(tree);
        var methods = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().ToDictionary(m => m.Identifier.Text);
        var result = new Dictionary<BclThrow, BclMemberProbe.Lowering>();
        for (var i = 0; i < throws.Count; i++) result[throws[i]] = BclMemberProbe.Lower(compilation, model, methods["W" + i]);
        return result;
    });

    /// <summary>
    /// Per entry: the kinds a probe call emits (the member's own, beyond its parameters), and for each throw the kinds the
    /// lowerer emits for its witness.
    /// </summary>
    private sealed record Lowered(BclEntry Entry, HashSet<string> Kinds, string? ShapeVerdict);

    private static IEnumerable<Lowered> LoweredEntries()
    {
        foreach (var entry in BclManifest.Entries)
        {
            if (BclManifestTests.ShapeOnly.ContainsKey(entry.DocId))
            {
                var l = ShapeLowerings.Value[entry.DocId];
                yield return new Lowered(entry, l.ObligationKinds.ToHashSet(StringComparer.Ordinal), l.Verdict);
            }
            else if (Details.Value.TryGetValue(entry.DocId, out var d) && (d.Plain is not null || d.Constants is not null))
            {
                yield return new Lowered(entry, MemberKinds(d), null);
            }
            else
            {
                yield return new Lowered(entry, [], null);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryEntry_IsLoweredAsItsModelSays()
    {
        var snapshot = ReadSnapshot();
        var problems = new List<string>();
        var modelled = 0;
        var opaque = 0;
        foreach (var entry in BclManifest.Entries)
        {
            if (BclManifestTests.ShapeOnly.ContainsKey(entry.DocId))
            {
                var l = ShapeLowerings.Value[entry.DocId];
                if (l.Verdict != "modelled") problems.Add($"{entry.DocId} (shape program): {l.Verdict} {string.Join("; ", l.Errors)}");
                else modelled++;
                continue;
            }

            if (!snapshot.TryGetValue(entry.DocId, out var row)) { problems.Add($"{entry.DocId}: not in the snapshot"); continue; }
            // A call shape that breaks the entry's argument gate is refused (VER101); the other shape (literals) is the modelled one.
            if (!row.Modelled && !row.Opaque || row.Lowerer == "refused" && entry.ArgumentGate is null)
                problems.Add($"{entry.DocId}: the lowerer refuses it ({row.Lowerer}/{row.Constants})");
            if (entry.Model == BclModel.Opaque)
            {
                opaque++;
                if (!row.Opaque || row.Modelled) problems.Add($"{entry.DocId}: Opaque in the manifest, lowered {row.Lowerer}/{row.Constants}");
            }
            else
            {
                modelled++;
                if (!row.Modelled) problems.Add($"{entry.DocId}: {entry.Model} in the manifest, lowered {row.Lowerer}/{row.Constants}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // Not vacuous.
        Assert.True(modelled >= 400, $"only {modelled} modelled entries");
        Assert.True(opaque >= 20, $"only {opaque} opaque entries");
    }

    [Fact]
    public void EveryThrow_IsMetByAnObligationOfItsKind()
    {
        var problems = new List<string>();
        var checkedThrows = 0;
        foreach (var (entry, kinds, _) in LoweredEntries())
        {
            foreach (var t in entry.Throws)
            {
                if (t.Obligation is BclObligationKind.None or BclObligationKind.Gate) continue;
                checkedThrows++;
                var lowered = WitnessLowerings.Value[t];
                var witness = lowered.ObligationKinds;
                if (!kinds.Contains(t.Obligation.ToString()) && !witness.Contains(t.Obligation.ToString()))
                    problems.Add($"{entry.DocId}: throws {t.ClrException} as {t.Obligation}, but a call emits [{string.Join(", ", kinds.OrderBy(k => k, StringComparer.Ordinal))}] and its witness [{string.Join(", ", witness.Distinct().OrderBy(k => k, StringComparer.Ordinal))}] ({lowered.Verdict} {string.Join("; ", lowered.Errors)}): {t.Witness}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.True(checkedThrows >= 100, $"only {checkedThrows} throws checked");
    }

    /// <summary>
    /// The throw obligation kinds a probe call emits that the entry does not list, per entry. Not checked for a gated entry (the
    /// obligation on the constants its gate allows is trivially proved) or a shape-only entry (its program also has specifications,
    /// which emit their own null checks).
    /// </summary>
    private static Dictionary<string, string> UnlistedKinds()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (entry, kinds, _) in LoweredEntries())
        {
            if (entry.ArgumentGate is not null || BclManifestTests.ShapeOnly.ContainsKey(entry.DocId)) continue;
            var listed = entry.Throws.Select(t => t.Obligation.ToString()).ToHashSet(StringComparer.Ordinal);
            var extra = kinds.Where(k => ThrowKinds.Contains(k) && !listed.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (extra.Count > 0) result[entry.DocId] = string.Join("+", extra);
        }

        return result;
    }

    private const string EnumerableReason =
        "the probe's source is a default ImmutableArray, which the model treats as throwing at the call (a boxed default array throws or not when it is enumerated); the entry lists the null source (a nullable ImmutableList), which is the throw of the Enumerable method itself";

    /// <summary>
    /// Entries whose probe call emits a throw obligation that the entry does not list: the model throws where the member does not
    /// (or where the probe's receiver is not the one the entry's witness uses), which costs precision and is not unsound. Each
    /// has the kinds it emits and the reason. The list must not grow silently, and an entry that stops doing it must leave.
    /// </summary>
    internal static readonly Dictionary<string, (string Kinds, string Reason)> ConservativeObligations = new(StringComparer.Ordinal)
    {
        ["M:System.TimeSpan.#ctor(System.Int64)"] = ("Overflow", "TimeSpan is a count of ticks in a long: the constructor never throws, the model checks the calendar range"),
        ["M:System.TimeSpan.FromTicks(System.Int64)"] = ("Overflow", "TimeSpan is a count of ticks in a long: FromTicks never throws, the model checks the calendar range"),
        ["M:System.TimeSpan.op_Division(System.TimeSpan,System.TimeSpan)"] = ("DivisionByZero", "the quotient is a double (t1.Ticks / (double)t2.Ticks), so a zero divisor gives infinity or NaN, not an exception; the model requires a non-zero divisor"),
        ["M:System.Linq.Enumerable.All``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Select``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})"] = ("CollectionBounds", EnumerableReason),
        ["M:System.Linq.Enumerable.Where``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})"] = ("CollectionBounds", EnumerableReason),
    };

    [Fact]
    public void AnEntryWithNoThrows_EmitsNoThrowObligation_ExceptTheConservativeOnes()
    {
        var unlisted = UnlistedKinds();
        var problems = BclManifest.Entries.Where(e => e.Throws.Length == 0 && unlisted.ContainsKey(e.DocId) && !ConservativeObligations.ContainsKey(e.DocId))
            .Select(e => $"{e.DocId}: lists no throw, but a call emits {unlisted[e.DocId]}").ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AnEntry_EmitsNoThrowObligationItDoesNotList_ExceptTheConservativeOnes()
    {
        var actual = UnlistedKinds();
        var problems = new List<string>();
        foreach (var (docId, kinds) in actual)
        {
            if (!ConservativeObligations.TryGetValue(docId, out var known)) problems.Add($"{docId}: emits {kinds}, which it does not list");
            else if (known.Kinds != kinds) problems.Add($"{docId}: emits {kinds}, the known list says {known.Kinds}");
        }

        foreach (var docId in ConservativeObligations.Keys.Where(k => !actual.ContainsKey(k))) problems.Add($"{docId}: listed as conservative, but it no longer is");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.All(ConservativeObligations, e => Assert.False(string.IsNullOrWhiteSpace(e.Value.Reason), e.Key));
    }

    /// <summary>
    /// Members the lowerer models (the snapshot's lowerer column) that the gatekeeper refuses, so code cannot reach the
    /// model: each is a model kept from before the manifest, with the reason it is not trusted. The list must not grow
    /// silently; a member that becomes trusted must leave it.
    /// </summary>
    internal static readonly Dictionary<string, string> ModelledButRefused = Reasons(
        ("System.Half cannot be used in a [Verifiable] cage (VER006: the prover has no model of it), so no member of it is reachable from code; the lowerer's float handler models its conversions and operators all the same",
            [
                "M:System.Half.Equals(System.Half)",
                "M:System.Half.op_Addition(System.Half,System.Half)",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Byte",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Char",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Int128",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Int16",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Int32",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.Int64",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.IntPtr",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.SByte",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.UInt128",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.UInt16",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.UInt32",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.UInt64",
                "M:System.Half.op_CheckedExplicit(System.Half)~System.UIntPtr",
                "M:System.Half.op_Decrement(System.Half)",
                "M:System.Half.op_Division(System.Half,System.Half)",
                "M:System.Half.op_Equality(System.Half,System.Half)",
                "M:System.Half.op_Explicit(System.Char)~System.Half",
                "M:System.Half.op_Explicit(System.Decimal)~System.Half",
                "M:System.Half.op_Explicit(System.Double)~System.Half",
                "M:System.Half.op_Explicit(System.Half)~System.Byte",
                "M:System.Half.op_Explicit(System.Half)~System.Char",
                "M:System.Half.op_Explicit(System.Half)~System.Decimal",
                "M:System.Half.op_Explicit(System.Half)~System.Double",
                "M:System.Half.op_Explicit(System.Half)~System.Int128",
                "M:System.Half.op_Explicit(System.Half)~System.Int16",
                "M:System.Half.op_Explicit(System.Half)~System.Int32",
                "M:System.Half.op_Explicit(System.Half)~System.Int64",
                "M:System.Half.op_Explicit(System.Half)~System.IntPtr",
                "M:System.Half.op_Explicit(System.Half)~System.SByte",
                "M:System.Half.op_Explicit(System.Half)~System.Single",
                "M:System.Half.op_Explicit(System.Half)~System.UInt128",
                "M:System.Half.op_Explicit(System.Half)~System.UInt16",
                "M:System.Half.op_Explicit(System.Half)~System.UInt32",
                "M:System.Half.op_Explicit(System.Half)~System.UInt64",
                "M:System.Half.op_Explicit(System.Half)~System.UIntPtr",
                "M:System.Half.op_Explicit(System.Int16)~System.Half",
                "M:System.Half.op_Explicit(System.Int32)~System.Half",
                "M:System.Half.op_Explicit(System.Int64)~System.Half",
                "M:System.Half.op_Explicit(System.IntPtr)~System.Half",
                "M:System.Half.op_Explicit(System.Single)~System.Half",
                "M:System.Half.op_Explicit(System.UInt16)~System.Half",
                "M:System.Half.op_Explicit(System.UInt32)~System.Half",
                "M:System.Half.op_Explicit(System.UInt64)~System.Half",
                "M:System.Half.op_Explicit(System.UIntPtr)~System.Half",
                "M:System.Half.op_GreaterThan(System.Half,System.Half)",
                "M:System.Half.op_GreaterThanOrEqual(System.Half,System.Half)",
                "M:System.Half.op_Implicit(System.Byte)~System.Half",
                "M:System.Half.op_Implicit(System.SByte)~System.Half",
                "M:System.Half.op_Increment(System.Half)",
                "M:System.Half.op_Inequality(System.Half,System.Half)",
                "M:System.Half.op_LessThan(System.Half,System.Half)",
                "M:System.Half.op_LessThanOrEqual(System.Half,System.Half)",
                "M:System.Half.op_Modulus(System.Half,System.Half)",
                "M:System.Half.op_Multiply(System.Half,System.Half)",
                "M:System.Half.op_Subtraction(System.Half,System.Half)",
                "M:System.Half.op_UnaryNegation(System.Half)",
                "M:System.Half.op_UnaryPlus(System.Half)",
                "M:System.Int128.op_Explicit(System.Int128)~System.Half",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Half"
            ]),
        ("System.Int128 and UInt128 cannot be used in a [Verifiable] cage (VER006: the prover has no model of them), so no member of them is reachable from code; the lowerer's integer handlers model them all the same",
            [
                "M:System.Int128.Equals(System.Int128)",
                "M:System.Int128.op_Addition(System.Int128,System.Int128)",
                "M:System.Int128.op_BitwiseAnd(System.Int128,System.Int128)",
                "M:System.Int128.op_BitwiseOr(System.Int128,System.Int128)",
                "M:System.Int128.op_CheckedAddition(System.Int128,System.Int128)",
                "M:System.Int128.op_CheckedDecrement(System.Int128)",
                "M:System.Int128.op_CheckedDivision(System.Int128,System.Int128)",
                "M:System.Int128.op_CheckedExplicit(System.Double)~System.Int128",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.Byte",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.Char",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int16",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int32",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int64",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.IntPtr",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.SByte",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt128",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt16",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt32",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt64",
                "M:System.Int128.op_CheckedExplicit(System.Int128)~System.UIntPtr",
                "M:System.Int128.op_CheckedExplicit(System.Single)~System.Int128",
                "M:System.Int128.op_CheckedIncrement(System.Int128)",
                "M:System.Int128.op_CheckedMultiply(System.Int128,System.Int128)",
                "M:System.Int128.op_CheckedSubtraction(System.Int128,System.Int128)",
                "M:System.Int128.op_CheckedUnaryNegation(System.Int128)",
                "M:System.Int128.op_Decrement(System.Int128)",
                "M:System.Int128.op_Division(System.Int128,System.Int128)",
                "M:System.Int128.op_Equality(System.Int128,System.Int128)",
                "M:System.Int128.op_Explicit(System.Decimal)~System.Int128",
                "M:System.Int128.op_Explicit(System.Double)~System.Int128",
                "M:System.Int128.op_Explicit(System.Int128)~System.Byte",
                "M:System.Int128.op_Explicit(System.Int128)~System.Char",
                "M:System.Int128.op_Explicit(System.Int128)~System.Decimal",
                "M:System.Int128.op_Explicit(System.Int128)~System.Double",
                "M:System.Int128.op_Explicit(System.Int128)~System.Int16",
                "M:System.Int128.op_Explicit(System.Int128)~System.Int32",
                "M:System.Int128.op_Explicit(System.Int128)~System.Int64",
                "M:System.Int128.op_Explicit(System.Int128)~System.IntPtr",
                "M:System.Int128.op_Explicit(System.Int128)~System.SByte",
                "M:System.Int128.op_Explicit(System.Int128)~System.Single",
                "M:System.Int128.op_Explicit(System.Int128)~System.UInt128",
                "M:System.Int128.op_Explicit(System.Int128)~System.UInt16",
                "M:System.Int128.op_Explicit(System.Int128)~System.UInt32",
                "M:System.Int128.op_Explicit(System.Int128)~System.UInt64",
                "M:System.Int128.op_Explicit(System.Int128)~System.UIntPtr",
                "M:System.Int128.op_Explicit(System.Single)~System.Int128",
                "M:System.Int128.op_GreaterThan(System.Int128,System.Int128)",
                "M:System.Int128.op_GreaterThanOrEqual(System.Int128,System.Int128)",
                "M:System.Int128.op_Implicit(System.Byte)~System.Int128",
                "M:System.Int128.op_Implicit(System.Char)~System.Int128",
                "M:System.Int128.op_Implicit(System.Int16)~System.Int128",
                "M:System.Int128.op_Implicit(System.Int32)~System.Int128",
                "M:System.Int128.op_Implicit(System.Int64)~System.Int128",
                "M:System.Int128.op_Implicit(System.IntPtr)~System.Int128",
                "M:System.Int128.op_Implicit(System.SByte)~System.Int128",
                "M:System.Int128.op_Implicit(System.UInt16)~System.Int128",
                "M:System.Int128.op_Implicit(System.UInt32)~System.Int128",
                "M:System.Int128.op_Implicit(System.UInt64)~System.Int128",
                "M:System.Int128.op_Implicit(System.UIntPtr)~System.Int128",
                "M:System.Int128.op_Increment(System.Int128)",
                "M:System.Int128.op_Inequality(System.Int128,System.Int128)",
                "M:System.Int128.op_LessThan(System.Int128,System.Int128)",
                "M:System.Int128.op_LessThanOrEqual(System.Int128,System.Int128)",
                "M:System.Int128.op_Modulus(System.Int128,System.Int128)",
                "M:System.Int128.op_Multiply(System.Int128,System.Int128)",
                "M:System.Int128.op_Subtraction(System.Int128,System.Int128)",
                "M:System.Int128.op_UnaryNegation(System.Int128)",
                "M:System.Int128.op_UnaryPlus(System.Int128)",
                "M:System.UInt128.Equals(System.UInt128)",
                "M:System.UInt128.op_Addition(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_BitwiseAnd(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_BitwiseOr(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_CheckedAddition(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_CheckedDecrement(System.UInt128)",
                "M:System.UInt128.op_CheckedDivision(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_CheckedExplicit(System.Double)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.Int16)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.Int32)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.Int64)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.IntPtr)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.SByte)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.Single)~System.UInt128",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Byte",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Char",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int128",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int16",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int32",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int64",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.IntPtr",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.SByte",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt16",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt32",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt64",
                "M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UIntPtr",
                "M:System.UInt128.op_CheckedIncrement(System.UInt128)",
                "M:System.UInt128.op_CheckedMultiply(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_CheckedSubtraction(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_CheckedUnaryNegation(System.UInt128)",
                "M:System.UInt128.op_Decrement(System.UInt128)",
                "M:System.UInt128.op_Division(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Equality(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Explicit(System.Decimal)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.Double)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.Int16)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.Int32)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.Int64)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.IntPtr)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.SByte)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.Single)~System.UInt128",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Byte",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Char",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Decimal",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Double",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Int128",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Int16",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Int32",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Int64",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.IntPtr",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.SByte",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.Single",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.UInt16",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.UInt32",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.UInt64",
                "M:System.UInt128.op_Explicit(System.UInt128)~System.UIntPtr",
                "M:System.UInt128.op_GreaterThan(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_GreaterThanOrEqual(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Implicit(System.Byte)~System.UInt128",
                "M:System.UInt128.op_Implicit(System.Char)~System.UInt128",
                "M:System.UInt128.op_Implicit(System.UInt16)~System.UInt128",
                "M:System.UInt128.op_Implicit(System.UInt32)~System.UInt128",
                "M:System.UInt128.op_Implicit(System.UInt64)~System.UInt128",
                "M:System.UInt128.op_Implicit(System.UIntPtr)~System.UInt128",
                "M:System.UInt128.op_Increment(System.UInt128)",
                "M:System.UInt128.op_Inequality(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_LessThan(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_LessThanOrEqual(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Modulus(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Multiply(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_Subtraction(System.UInt128,System.UInt128)",
                "M:System.UInt128.op_UnaryNegation(System.UInt128)",
                "M:System.UInt128.op_UnaryPlus(System.UInt128)"
            ]),
        ("nint and nuint: the manifest has no entry for Math.Abs, Clamp, Max, Min and Sign of them (A2a left them on the old path); the gatekeeper refuses the type, the lowerer models them as 64-bit integers",
            [
                "M:System.Math.Abs(System.IntPtr)",
                "M:System.Math.Clamp(System.IntPtr,System.IntPtr,System.IntPtr)",
                "M:System.Math.Clamp(System.UIntPtr,System.UIntPtr,System.UIntPtr)",
                "M:System.Math.Max(System.IntPtr,System.IntPtr)",
                "M:System.Math.Max(System.UIntPtr,System.UIntPtr)",
                "M:System.Math.Min(System.IntPtr,System.IntPtr)",
                "M:System.Math.Min(System.UIntPtr,System.UIntPtr)",
                "M:System.Math.Sign(System.IntPtr)"
            ]),
        ("the static int.DivRem and long.DivRem that return a tuple have no entry (the manifest lists Math.DivRem); the lowerer models the tuple result",
            [
                "M:System.Int32.DivRem(System.Int32,System.Int32)",
                "M:System.Int64.DivRem(System.Int64,System.Int64)"
            ]),
        ("the instance Equals(T) of a primitive, string or TimeOnly has no entry (code writes ==, or calls object.Equals through an entry of its own); the lowerer models it as equality",
            [
                "M:System.Boolean.Equals(System.Boolean)",
                "M:System.Byte.Equals(System.Byte)",
                "M:System.Char.Equals(System.Char)",
                "M:System.Decimal.Equals(System.Decimal)",
                "M:System.Int16.Equals(System.Int16)",
                "M:System.Int32.Equals(System.Int32)",
                "M:System.Int64.Equals(System.Int64)",
                "M:System.SByte.Equals(System.SByte)",
                "M:System.String.Equals(System.String)",
                "M:System.TimeOnly.Equals(System.TimeOnly)",
                "M:System.UInt16.Equals(System.UInt16)",
                "M:System.UInt32.Equals(System.UInt32)",
                "M:System.UInt64.Equals(System.UInt64)"
            ]),
        ("Nullable<T>.GetValueOrDefault() has no entry; the lowerer models it by name",
            [
                "M:System.Nullable`1.GetValueOrDefault"
            ]),
        ("the parameterless Create of ImmutableDictionary and ImmutableHashSet has no entry (only the ImmutableArray and ImmutableList factories do); the lowerer models it as the empty collection",
            [
                "M:System.Collections.Immutable.ImmutableDictionary.Create``2",
                "M:System.Collections.Immutable.ImmutableHashSet.Create``1"
            ]),
        ("the ReadOnlySpan<char> overloads of Regex.IsMatch have no entry; the lowerer models them for a constant pattern",
            [
                "M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String)",
                "M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String,System.Text.RegularExpressions.RegexOptions)"
            ]));

    private static Dictionary<string, string> Reasons(params (string Reason, string[] DocIds)[] groups)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (reason, docIds) in groups)
        {
            foreach (var id in docIds) result.Add(id, reason);
        }

        return result;
    }

    [Fact]
    public void EveryModelledMemberTheGatekeeperRefuses_IsListedWithAReason()
    {
        var snapshot = ReadSnapshot();
        var refused = snapshot.Where(kv => !kv.Value.Accepted && kv.Value.Modelled && !BclManifest.TryGet(kv.Key, out _))
            .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var unlisted = refused.Where(k => !ModelledButRefused.ContainsKey(k)).ToList();
        var stale = ModelledButRefused.Keys.Where(k => !refused.Contains(k)).ToList();
        Assert.True(unlisted.Count == 0, "Modelled by the lowerer, refused by the gatekeeper, not listed:\n" + string.Join("\n", unlisted.Select(k => $"[\"{k}\"] = \"\",")));
        Assert.True(stale.Count == 0, "Listed, but no longer modelled and refused:\n" + string.Join("\n", stale));
        Assert.All(ModelledButRefused, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));
    }
}
