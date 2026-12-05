using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Bcl;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #131, step A3: the gatekeeper decides framework (BCL) trust from the manifest and nothing else. For every manifest entry
/// it accepts the member in the contexts the entry's <c>Use</c> allows and refuses it otherwise; every framework member it accepts
/// is in the manifest (no trust by namespace, type or name); and the argument gates hold where the probe cannot show them.
/// </summary>
public class BclTrustTests
{
    private static string SnapshotPath([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "bcl-trusted-today.txt");

    /// <summary>The gatekeeper column of the snapshot: accepted with the probe's arguments, or with literal ones.</summary>
    private static Dictionary<string, string> SnapshotGatekeeper() =>
        File.ReadAllLines(SnapshotPath()).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t'))
            .ToDictionary(c => c[0], c => c[1], StringComparer.Ordinal);

    private static bool Accepted(string verdict) =>
        verdict == "accepted" || verdict.EndsWith("/literals:accepted", StringComparison.Ordinal);

    [Fact]
    public void EveryArgumentGate_IsOneTheGatekeeperChecks()
    {
        var unknown = BclManifest.Entries.Where(e => e.ArgumentGate is { } g && !BclTrust.KnownGates.Contains(g))
            .Select(e => $"{e.DocId}: '{e.ArgumentGate}'").ToList();
        Assert.True(unknown.Count == 0, "A gate BclTrust.GateHolds does not check (it fails closed):\n" + string.Join("\n", unknown));
    }

    [Fact]
    public void InCode_TheGatekeeperAcceptsEveryEntry_AndNothingElse()
    {
        var snapshot = SnapshotGatekeeper();
        var problems = new List<string>();
        foreach (var entry in BclManifest.Entries)
        {
            if (BclManifestTests.ShapeOnly.ContainsKey(entry.DocId)) continue;
            if (!snapshot.TryGetValue(entry.DocId, out var verdict)) problems.Add($"{entry.DocId}: not probed");
            else if (!Accepted(verdict)) problems.Add($"{entry.DocId} ({entry.Use}): refused in code ({verdict})");
        }

        // Every probed member of the trusted types and namespaces (System.Math, string, the calendar types, ValueTuple,
        // KeyValuePair, IComparable<T>, System.Collections.Immutable, LINQ, ...) that the manifest does not list is refused.
        foreach (var (docId, verdict) in snapshot)
        {
            if (Accepted(verdict) && !BclManifest.TryGet(docId, out _)) problems.Add($"{docId}: accepted but not in the manifest");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void InSpecifications_TheGatekeeperFollowsTheUseOfEachEntry()
    {
        var results = BclMemberProbe.Run(specification: true).ToDictionary(r => r.DocId, r => r.Gatekeeper, StringComparer.Ordinal);
        var problems = new List<string>();
        var probed = new Dictionary<BclUse, int>();
        foreach (var entry in BclManifest.Entries)
        {
            if (!results.TryGetValue(entry.DocId, out var verdict) || verdict.StartsWith("unprobed", StringComparison.Ordinal)) continue;
            probed[entry.Use] = probed.GetValueOrDefault(entry.Use) + 1;
            var allowed = BclTrust.UseAllows(entry.Use, BclUse.Spec);
            if (allowed && !Accepted(verdict) && !BclManifestTests.ShapeOnly.ContainsKey(entry.DocId))
                problems.Add($"{entry.DocId} ({entry.Use}): refused in a specification ({verdict})");
            if (!allowed && Accepted(verdict))
                problems.Add($"{entry.DocId} ({entry.Use}): accepted in a specification, which its Use does not allow");
        }

        foreach (var (docId, verdict) in results)
        {
            if (Accepted(verdict) && !BclManifest.TryGet(docId, out _)) problems.Add($"{docId}: accepted in a specification but not in the manifest");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // Not vacuous: most entries are probed in a specification, the code-only ones too.
        Assert.True(probed.GetValueOrDefault(BclUse.Both) >= 400, $"only {probed.GetValueOrDefault(BclUse.Both)} Both entries probed");
        Assert.True(probed.GetValueOrDefault(BclUse.Code) >= 20, $"only {probed.GetValueOrDefault(BclUse.Code)} Code entries probed");
    }

    // ------------------------------------------------------------------------------------------------------------
    // Entries whose argument gate the probe's call shape does not meet (BclManifestTests.ShapeOnly): one program that meets
    // the gate (accepted, and the contract proved) and one that does not (VER006).

    private const string Usings = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Text.RegularExpressions;
        using Verifiable.Contracts;

        """;

    private static string Verified(string members, string outside = "") =>
        Usings + outside + "\n[Verifiable]\npublic static class T\n{\n" + members + "\n}\n";

    public static TheoryData<string, string, string, LanguageVersion> GatedShapes()
    {
        var data = new TheoryData<string, string, string, LanguageVersion>
        {
        {
            "M:System.Text.RegularExpressions.Regex.IsMatch(System.String)",
            Verified("""public static bool M(string s) { Spec.Requires(s != null, "in"); Spec.Ensures<bool>(r => r == (s == "a"), "only a"); return Patterns.OnlyA.IsMatch(s); }""",
                """public static class Patterns { public static readonly Regex OnlyA = new Regex("^a\\z"); }"""),
            Verified("""public static bool M(string s) { Spec.Requires(s != null, "in"); return new Regex("^a\\z").IsMatch(s); }"""),
            LanguageVersion.Preview
        },
        {
            "M:System.String.Join(System.String,System.String[])",
            Verified("""public static string M(string a, string b) { Spec.Requires(a != null && b != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + b.Length + 1, "len"); return string.Join(",", a, b); }"""),
            Verified("""public static string M(string a, string b) { var v = new[] { a, b }; return string.Join(",", v); }"""),
            LanguageVersion.CSharp12
        },
        {
            "M:System.String.Join(System.String,System.ReadOnlySpan{System.String})",
            Verified("""public static string M(string a, string b) { Spec.Requires(a != null && b != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + b.Length + 1, "len"); return string.Join(",", a, b); }"""),
            Verified("""public static string M(ReadOnlySpan<string> v) => string.Join(",", v);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.String.Join(System.String,System.Collections.Generic.IEnumerable{System.String})",
            Verified("""public static string M(string a, string b) { Spec.Requires(a != null && b != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + b.Length + 1, "len"); return string.Join(",", ImmutableList.Create(a, b)); }"""),
            Verified("""public static string M(ImmutableList<string> v) => string.Join(",", v);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.String.Join(System.Char,System.String[])",
            Verified("""public static string M(string a, string b) { Spec.Requires(a != null && b != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + b.Length + 1, "len"); return string.Join(',', a, b); }"""),
            Verified("""public static string M(string a, string b) { var v = new[] { a, b }; return string.Join(',', v); }"""),
            LanguageVersion.CSharp12
        },
        {
            "M:System.String.Join(System.Char,System.ReadOnlySpan{System.String})",
            Verified("""public static string M(string a, string b) { Spec.Requires(a != null && b != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + b.Length + 1, "len"); return string.Join(',', a, b); }"""),
            Verified("""public static string M(ReadOnlySpan<string> v) => string.Join(',', v);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.Collections.Immutable.ImmutableArray.Create``1(``0[])",
            Verified("""public static ImmutableArray<int> M() { Spec.Ensures<ImmutableArray<int>>(r => r.Length == 5, "five"); return ImmutableArray.Create(1, 2, 3, 4, 5); }"""),
            Verified("""public static ImmutableArray<int> M() { var v = new[] { 1, 2, 3, 4, 5 }; return ImmutableArray.Create(v); }"""),
            LanguageVersion.CSharp12
        },
        {
            "M:System.Collections.Immutable.ImmutableArray.Create``1(System.ReadOnlySpan{``0})",
            Verified("""public static ImmutableArray<int> M() { Spec.Ensures<ImmutableArray<int>>(r => r.Length == 5, "five"); return ImmutableArray.Create(1, 2, 3, 4, 5); }"""),
            Verified("""public static ImmutableArray<int> M(ReadOnlySpan<int> v) => ImmutableArray.Create(v);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.Collections.Immutable.ImmutableList.Create``1(``0[])",
            Verified("""public static ImmutableList<int> M() { Spec.Ensures<ImmutableList<int>>(r => r.Count == 2, "two"); return ImmutableList.Create(1, 2); }"""),
            Verified("""public static ImmutableList<int> M() { var v = new[] { 1, 2 }; return ImmutableList.Create(v); }"""),
            LanguageVersion.CSharp12
        },
        {
            "M:System.Collections.Immutable.ImmutableList.Create``1(System.ReadOnlySpan{``0})",
            Verified("""public static ImmutableList<int> M() { Spec.Ensures<ImmutableList<int>>(r => r.Count == 2, "two"); return ImmutableList.Create(1, 2); }"""),
            Verified("""public static ImmutableList<int> M(ReadOnlySpan<int> v) => ImmutableList.Create(v);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.Collections.Immutable.ImmutableArray`1.op_Equality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})",
            Verified("""public static bool M(ImmutableArray<int> xs) { Spec.Ensures<bool>(r => r == xs.IsDefault, "unset"); return xs == default; }"""),
            Verified("""public static bool M(ImmutableArray<int> xs, ImmutableArray<int> ys) => xs == ys;"""),
            LanguageVersion.Preview
        },
        {
            "M:System.Collections.Immutable.ImmutableArray`1.op_Inequality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})",
            Verified("""public static bool M(ImmutableArray<int> xs) { Spec.Ensures<bool>(r => r == !xs.IsDefault, "set"); return xs != default; }"""),
            Verified("""public static bool M(ImmutableArray<int> xs, ImmutableArray<int> ys) => xs != ys;"""),
            LanguageVersion.Preview
        },
        {
            "M:System.ValueType.Equals(System.Object)",
            Verified("""public static bool M(int x, int y, int z) { Spec.Ensures<bool>(r => r == (y == z), "fields"); return new Pt(x, y).Equals(new Pt(x, z)); }""",
                """[Verifiable] public readonly struct Pt { public readonly int X; public readonly int Y; public Pt(int x, int y) { X = x; Y = y; } }"""),
            Verified("""public static bool M(ValueType v, object o) => v.Equals(o);"""),
            LanguageVersion.Preview
        },
        {
            "M:System.Linq.Enumerable.GroupBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})",
            Verified("""public static bool M(ImmutableArray<int> xs) { Spec.Requires(!xs.IsDefault && xs.Length == 2 && xs[0] == xs[1], "a pair"); Spec.Ensures<bool>(r => r, "a duplicate"); return xs.GroupBy(x => x).Any(g => g.Count() > 1); }"""),
            Verified("""public static int M(ImmutableArray<int> xs) => xs.GroupBy(x => x).Count();"""),
            LanguageVersion.Preview
        },
        };

        // #202: a member that takes a whole sequence is modelled when it is an ImmutableArray<T> or ImmutableList<T>.
        foreach (var (docId, meets, fails) in new[]
        {
            ("M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableArray<int> M(ImmutableList<int> b) { Spec.Ensures<ImmutableArray<int>>(r => r.Length == b.Count + 1, "one more"); return ImmutableArray.Create(1).AddRange(b); }""",
                """public static ImmutableArray<int> M(IEnumerable<int> b) => ImmutableArray.Create(1).AddRange(b);"""),
            ("M:System.Collections.Immutable.ImmutableList`1.AddRange(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableList<int> M(ImmutableList<int> a, ImmutableList<int> b) { Spec.Ensures<ImmutableList<int>>(r => r.Count == a.Count + b.Count, "both"); return a.AddRange(b); }""",
                """public static ImmutableList<int> M(ImmutableList<int> a, IEnumerable<int> b) => a.AddRange(b);"""),
            ("M:System.Collections.Immutable.ImmutableList.IndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)",
                """public static int M(ImmutableList<int> a) { Spec.Ensures<int>(r => r >= -1 && r < a.Count, "an index"); return ImmutableList.IndexOf(a, 3); }""",
                """public static int M(IImmutableList<int> a) => ImmutableList.IndexOf(a, 3);"""),
            ("M:System.Collections.Immutable.ImmutableList.LastIndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)",
                """public static int M(ImmutableList<int> a) { Spec.Ensures<int>(r => r >= -1 && r < a.Count, "an index"); return a.LastIndexOf(3); }""",
                """public static int M(IImmutableList<int> a) => a.LastIndexOf(3);"""),
            ("M:System.Collections.Immutable.ImmutableArray.CreateRange``1(System.Collections.Generic.IEnumerable{``0})",
                """public static ImmutableArray<int> M(ImmutableList<int> a) { Spec.Ensures<ImmutableArray<int>>(r => r.Length == a.Count, "same"); return ImmutableArray.CreateRange(a); }""",
                """public static ImmutableArray<int> M(IEnumerable<int> a) => ImmutableArray.CreateRange(a);"""),
            ("M:System.Collections.Immutable.ImmutableList.CreateRange``1(System.Collections.Generic.IEnumerable{``0})",
                """public static ImmutableList<int> M(ImmutableList<int> a) { Spec.Ensures<ImmutableList<int>>(r => r.Count == a.Count, "same"); return ImmutableList.CreateRange(a); }""",
                """public static ImmutableList<int> M(IEnumerable<int> a) => ImmutableList.CreateRange(a);"""),
            ("M:System.Collections.Immutable.ImmutableArray.ToImmutableArray``1(System.Collections.Generic.IEnumerable{``0})",
                """public static ImmutableArray<int> M(ImmutableList<int> a) { Spec.Ensures<ImmutableArray<int>>(r => r.Length == a.Count, "same"); return a.ToImmutableArray(); }""",
                """public static ImmutableArray<int> M(IEnumerable<int> a) => a.ToImmutableArray();"""),
            ("M:System.Collections.Immutable.ImmutableList.ToImmutableList``1(System.Collections.Generic.IEnumerable{``0})",
                """public static ImmutableList<int> M(ImmutableArray<int> a) { Spec.Requires(!a.IsDefault, "set"); Spec.Ensures<ImmutableList<int>>(r => r.Count == a.Length, "same"); return a.ToImmutableList(); }""",
                """public static ImmutableList<int> M(IEnumerable<int> a) => a.ToImmutableList();"""),
            ("M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0)",
                """public static int M(ImmutableDictionary<int, int> d) { Spec.Ensures<int>(r => r == (d.ContainsKey(1) ? d[1] : 0), "lookup"); return d.GetValueOrDefault(1); }""",
                """public static int M(IImmutableDictionary<int, int> d) => d.GetValueOrDefault(1);"""),
            ("M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0,``1)",
                """public static int M(ImmutableDictionary<int, int> d) { Spec.Ensures<int>(r => r == (d.ContainsKey(1) ? d[1] : 7), "lookup"); return d.GetValueOrDefault(1, 7); }""",
                """public static int M(IImmutableDictionary<int, int> d) => d.GetValueOrDefault(1, 7);"""),
            ("M:System.Collections.Immutable.ImmutableDictionary`2.SetItems(System.Collections.Generic.IEnumerable{System.Collections.Generic.KeyValuePair{`0,`1}})",
                """public static ImmutableDictionary<int, int> M(ImmutableDictionary<int, int> d, ImmutableDictionary<int, int> e) { Spec.Ensures<ImmutableDictionary<int, int>>(r => !e.ContainsKey(1) || r[1] == e[1], "set"); return d.SetItems(e); }""",
                """public static ImmutableDictionary<int, int> M(ImmutableDictionary<int, int> d, IEnumerable<KeyValuePair<int, int>> e) => d.SetItems(e);"""),
            ("M:System.Collections.Immutable.ImmutableDictionary`2.RemoveRange(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableDictionary<int, int> M(ImmutableDictionary<int, int> d) { Spec.Ensures<ImmutableDictionary<int, int>>(r => !r.ContainsKey(1), "gone"); return d.RemoveRange(ImmutableList.Create(1, 2)); }""",
                """public static ImmutableDictionary<int, int> M(ImmutableDictionary<int, int> d, IEnumerable<int> k) => d.RemoveRange(k);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.Union(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<ImmutableHashSet<int>>(r => r.Contains(1) || !a.Contains(1), "members"); return a.Union(b); }""",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.Union(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.Intersect(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<ImmutableHashSet<int>>(r => !r.Contains(1) || b.Contains(1), "members"); return a.Intersect(b); }""",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.Intersect(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.Except(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<ImmutableHashSet<int>>(r => !r.Contains(1) || !b.Contains(1), "members"); return a.Except(b); }""",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.Except(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.SymmetricExcept(System.Collections.Generic.IEnumerable{`0})",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<ImmutableHashSet<int>>(r => !r.Contains(1) || a.Contains(1) != b.Contains(1), "members"); return a.SymmetricExcept(b); }""",
                """public static ImmutableHashSet<int> M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.SymmetricExcept(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.IsSubsetOf(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => !r || !a.Contains(1) || b.Contains(1), "members"); return a.IsSubsetOf(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.IsSubsetOf(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.IsSupersetOf(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => !r || !b.Contains(1) || a.Contains(1), "members"); return a.IsSupersetOf(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.IsSupersetOf(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSubsetOf(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => !r || !a.Contains(1) || b.Contains(1), "members"); return a.IsProperSubsetOf(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.IsProperSubsetOf(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSupersetOf(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => !r || !b.Contains(1) || a.Contains(1), "members"); return a.IsProperSupersetOf(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.IsProperSupersetOf(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.Overlaps(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => r || !a.Contains(1) || !b.Contains(1), "members"); return a.Overlaps(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.Overlaps(b);"""),
            ("M:System.Collections.Immutable.ImmutableHashSet`1.SetEquals(System.Collections.Generic.IEnumerable{`0})",
                """public static bool M(ImmutableHashSet<int> a, ImmutableHashSet<int> b) { Spec.Ensures<bool>(r => !r || a.Contains(1) == b.Contains(1), "members"); return a.SetEquals(b); }""",
                """public static bool M(ImmutableHashSet<int> a, IEnumerable<int> b) => a.SetEquals(b);"""),
            ("M:System.Linq.Enumerable.Concat``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``0})",
                """public static int M(ImmutableList<int> a, ImmutableArray<int> b) { Spec.Requires(!b.IsDefault, "set"); Spec.Ensures<int>(r => r == a.Count + b.Length, "both"); return a.Concat(b).Count(); }""",
                """public static int M(ImmutableList<int> a, IEnumerable<int> b) => a.Concat(b).Count();"""),
            ("M:System.Linq.Enumerable.Zip``2(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``1})",
                """public static int M(ImmutableList<int> a, ImmutableList<int> b) { Spec.Ensures<int>(r => r <= a.Count && r <= b.Count, "the shorter"); return a.Zip(b).Count(); }""",
                """public static int M(ImmutableList<int> a, IEnumerable<int> b) => a.Zip(b).Count();"""),
        })
        {
            data.Add(docId, Verified(meets), Verified(fails), LanguageVersion.Preview);
        }

        // string.Concat of the strings written out (#201).
        data.Add("M:System.String.Concat(System.String[])",
            Verified("""public static string M(string a) { Spec.Requires(a != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + 4, "len"); return string.Concat(a, "b", null, "c", "de"); }"""),
            Verified("""public static string M(string[] v) => string.Concat(v);"""),
            LanguageVersion.CSharp12);
        data.Add("M:System.String.Concat(System.ReadOnlySpan{System.String})",
            Verified("""public static string M(string a) { Spec.Requires(a != null, "in"); Spec.Ensures<string>(r => r.Length == a.Length + 4, "len"); return string.Concat(a, "b", null, "c", "de"); }"""),
            Verified("""public static string M(ReadOnlySpan<string> v) => string.Concat(v);"""),
            LanguageVersion.Preview);

        // TryParse with the invariant culture and an out local (#201): a provider that is not CultureInfo.InvariantCulture is refused.
        foreach (var (clr, cs) in new[] { ("Byte", "byte"), ("Int16", "short"), ("Int32", "int"), ("Int64", "long"), ("SByte", "sbyte"), ("UInt16", "ushort"), ("UInt32", "uint"), ("UInt64", "ulong") })
        {
            data.Add($"M:System.{clr}.TryParse(System.String,System.IFormatProvider,System.{clr}@)",
                Verified($$"""public static bool M() { Spec.Ensures<bool>(r => r, "parses"); return {{cs}}.TryParse(" +12 ", System.Globalization.CultureInfo.InvariantCulture, out var v) && v == 12; }"""),
                Verified($$"""public static bool M(string s, IFormatProvider p) => {{cs}}.TryParse(s, p, out var v);"""),
                LanguageVersion.Preview);
            data.Add($"M:System.{clr}.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.{clr}@)",
                Verified($$"""public static bool M() { Spec.Ensures<bool>(r => r, "parses"); return {{cs}}.TryParse("12", System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) && v == 12; }"""),
                Verified($$"""public static bool M(string s) => {{cs}}.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v);"""),
                LanguageVersion.Preview);
        }

        // Equals(object) and CompareTo(object) of the calendar types: modelled for a boxed value of the same type or null.
        foreach (var type in new[] { "DateOnly", "DateTime", "DateTimeOffset", "TimeSpan", "TimeOnly" })
        {
            data.Add($"M:System.{type}.Equals(System.Object)",
                Verified($$"""public static bool M({{type}} a, {{type}} b) { Spec.Ensures<bool>(r => r == a.Equals(b), "typed"); return a.Equals((object)b); }"""),
                Verified($$"""public static bool M({{type}} a, object o) => a.Equals(o);"""),
                LanguageVersion.Preview);
            if (type == "DateTimeOffset") continue; // its CompareTo(object) is an explicit interface implementation
            data.Add($"M:System.{type}.CompareTo(System.Object)",
                Verified($$"""public static int M({{type}} a) { Spec.Ensures<int>(r => r == 1, "after null"); return a.CompareTo(null); }"""),
                Verified($$"""public static int M({{type}} a, object o) => a.CompareTo(o);"""),
                LanguageVersion.Preview);
        }

        return data;
    }

    [Fact]
    public async Task OutLocalGate_ProvesInlineOutAndDiscard_AndRefusesFieldOrSpec()
    {
        var proved = Verified("""
            public static (int Q, int R, int QDiscard, long QL, long RL) M(int a, int b, long al, long bl)
            {
                Spec.Requires(a >= -1000 && a <= 1000 && b >= 1 && b <= 10, "small int");
                Spec.Requires(al >= -1000L && al <= 1000L && bl >= 1L && bl <= 10L, "small long");
                Spec.Ensures<(int Q, int R, int QDiscard, long QL, long RL)>(
                    r => r.Q == a / b && r.R == a % b && r.QDiscard == a / b && r.QL == al / bl && r.RL == al % bl,
                    "exact quotient and remainder");
                var q = Math.DivRem(a, b, out var rem);
                var qd = Math.DivRem(a, b, out _);
                long remL;
                var ql = Math.DivRem(al, bl, out remL);
                return (q, rem, qd, ql, remL);
            }
            """);
        var ok = await AnalyzerTestHarness.AnalyzeWithLanguageVersionAsync(proved, LanguageVersion.Preview, null, null, null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = ok.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) && (d.Severity == DiagnosticSeverity.Error || d.Id == "VER101")).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => d.Id + ": " + d.GetMessage())));

        var fieldTarget = Verified(
            "public static int M(int a, int b) { Spec.Requires(b >= 1, \"pos\"); var box = new Box(); return Math.DivRem(a, b, out box.R); }",
            "[Unverifiable] public struct Box { public int R; }");
        var refusedField = await AnalyzerTestHarness.AnalyzeWithLanguageVersionAsync(fieldTarget, LanguageVersion.Preview, null, null, null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.Contains(refusedField, d => d.Id == "VER006");
        Assert.Contains(refusedField, d => d.Id == "VER101");

        var inSpec = Verified(
            "public static int M(int a, int b) { Spec.Requires(b >= 1, \"pos\"); Spec.Ensures<int>(r => r == Math.DivRem(a, b, out var rem), \"spec\"); return a / b; }");
        var refusedSpec = await AnalyzerTestHarness.AnalyzeWithLanguageVersionAsync(inSpec, LanguageVersion.Preview, null, null, null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.Contains(refusedSpec, d => d.Id == "VER006");
        Assert.Contains(refusedSpec, d => d.Id == "VER101");
    }

    [Fact]
    public void EveryShapeOnlyEntry_HasAShapeTest()
    {
        var covered = GatedShapes().Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(BclManifestTests.ShapeOnly.Keys.OrderBy(k => k, StringComparer.Ordinal), covered.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(BclManifestTests.ShapeOnly.Keys, k => Assert.True(BclManifest.TryGet(k, out var e) && e.ArgumentGate is not null, k));
    }

    [Theory]
    [MemberData(nameof(GatedShapes))]
    public async Task AGatedEntry_IsAcceptedAndProvedWhereItsGateHolds_AndRefusedElsewhere(string docId, string meets, string fails, LanguageVersion version)
    {
        Assert.Contains(docId, CalledMembers(meets, version));
        var ok = await AnalyzerTestHarness.AnalyzeWithLanguageVersionAsync(meets, version, null, null, null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = ok.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) && (d.Severity == DiagnosticSeverity.Error || d.Id == "VER101")).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => d.Id + ": " + d.GetMessage())));

        Assert.Contains(docId, CalledMembers(fails, version));
        var refused = await AnalyzerTestHarness.AnalyzeWithLanguageVersionAsync(fails, version, null, null, null, new VerifiableGatekeeperAnalyzer());
        Assert.Contains(refused, d => d.Id == "VER006");
    }

    /// <summary>The documentation IDs (manifest keys) of the members <paramref name="source"/> calls.</summary>
    private static HashSet<string> CalledMembers(string source, LanguageVersion version)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(version));
        var compilation = CSharpCompilation.Create("Calls", [tree], AnalyzerTestHarness.CollectDefaultReferences(null));
        var model = compilation.GetSemanticModel(tree);
        return tree.GetRoot().DescendantNodes().Where(n => n is InvocationExpressionSyntax or BinaryExpressionSyntax)
            .Select(i => model.GetSymbolInfo(i).Symbol is { } s ? BclManifest.KeyOf(s) : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------
    // What the deleted namespace and type rules used to trust, and the manifest does not list: refused (VER006).

    [Theory]
    [InlineData("public static KeyValuePair<int, int> M() => KeyValuePair.Create(1, 2);")]
    [InlineData("public static string M((int, int) t) => t.ToString();")]
    [InlineData("public static int M((int, int) t, (int, int) u) => t.CompareTo(u);")]
    [InlineData("public static bool M((int, int) t, object o) => t.Equals(o);")]
    [InlineData("public static int M<TValue>(TValue a, TValue b) where TValue : IComparable<TValue> => a.CompareTo(b);")]
    [InlineData("public static DateTime M(DateTimeOffset d) => d.LocalDateTime;")]
    [InlineData("public static DateTime M(DateTime d) => d.ToLocalTime();")]
    [InlineData("public static DateTime M(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);")]
    [InlineData("public static bool M(DateTime d, object o) => d.Equals(o);")]
    [InlineData("public static int M(IReadOnlyList<int> xs) { Spec.Requires(xs.Count > 0, \"nonempty\"); return xs[0]; }")]
    [InlineData("public static DateTimeOffset M(DateTime d) => d;")]
    [InlineData("public static string M(Index i) => i.ToString();")]
    [InlineData("public static System.Numerics.BigInteger M(System.Numerics.BigInteger a) => a + a;")]
    [InlineData("public static double M(double x) => Math.Round(x, 16);")]
    [InlineData("public static bool M(string s) { Spec.Requires(s != null, \"in\"); return s.StartsWith(\"a\"); }")]
    [InlineData("public static bool M(bool b) => b == BitConverter.IsLittleEndian;")]
    [InlineData("public static int M(ImmutableArray<int> a) { var e = a.GetEnumerator(); return e.MoveNext() ? 1 : 0; }")]
    public async Task AMemberTheManifestDoesNotList_IsRefused(string member)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Verified(member), new VerifiableGatekeeperAnalyzer());
        Assert.True(diags.Any(d => d.Id == "VER006"), string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }

    [Theory]
    // Listed members whose argument gate does not hold at the call.
    [InlineData("public static bool M(string s, RegexOptions o) { Spec.Requires(s != null, \"in\"); return Regex.IsMatch(s, \"^a\\\\z\", o); }")]
    [InlineData("public static bool M(string s, string p) { Spec.Requires(s != null && p != null, \"in\"); return Regex.IsMatch(s, p); }")]
    [InlineData("public static bool M(string s, StringComparison c) { Spec.Requires(s != null, \"in\"); return s.StartsWith(\"a\", c); }")]
    [InlineData("public static decimal M(decimal d, int n) => Math.Round(d, n);")]
    [InlineData("public static decimal M(decimal d) => decimal.Round(d, 29);")]
    [InlineData("public static decimal M(decimal d, MidpointRounding m) => decimal.Round(d, 2, m);")]
    [InlineData("public static TimeOnly M(TimeOnly t, double h) => t.AddHours(h);")]
    [InlineData("public static TimeSpan M(double us) => TimeSpan.FromMicroseconds(us);")]
    [InlineData("public static DateTime M(DateTime d, double h) => d.AddHours(h);")]
    [InlineData("public static TimeSpan M(double s) => TimeSpan.FromSeconds(s);")]
    public async Task AListedMemberWhoseGateFails_IsRefused(string member)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Verified(member), new VerifiableGatekeeperAnalyzer());
        Assert.True(diags.Any(d => d.Id == "VER006"), string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }

    [Theory]
    [InlineData("public static decimal M(decimal d) => decimal.Round(d, 2, MidpointRounding.AwayFromZero);")]
    [InlineData("public static DateOnly M() => new DateOnly(2024, 2, 29);")]
    [InlineData("public static DateOnly M(int y) { Spec.Requires(y >= 1 && y <= 9999, \"a year\"); return new DateOnly(y, 1, 1); }")]
    [InlineData("public static DateTime M(DateTime d, int h) { Spec.Requires(d.Ticks < 1000, \"early\"); return d.AddHours(h); }")]
    [InlineData("public static bool M(string s) { Spec.Requires(s != null, \"in\"); return s.StartsWith(\"a\", StringComparison.Ordinal); }")]
    public async Task AListedMemberWhoseGateHolds_IsAccepted(string member)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Verified(member), new VerifiableGatekeeperAnalyzer());
        Assert.True(!diags.Any(d => d.Id == "VER006"), string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }

    /// <summary>
    /// <c>double.Round(x, mode)</c> and <c>float.Round(x, mode)</c> were refused before A3 (only <c>Math.Round</c> and
    /// <c>MathF.Round</c> with a mode were trusted, by name): the floating-point model handles a constant mode for all four,
    /// so the manifest lists them with the gate, and the result is proved.
    /// </summary>
    [Fact]
    public async Task FloatRoundWithAConstantMode_IsAcceptedAndProved()
    {
        var source = Verified("""
            public static double D() { Spec.Ensures<double>(r => r == 3.0, "away"); return double.Round(2.5, MidpointRounding.AwayFromZero); }
            public static float F() { Spec.Ensures<float>(r => r == 2f, "to even"); return float.Round(2.5f, MidpointRounding.ToEven); }
            public static double M() { Spec.Ensures<double>(r => r == 2.0, "toward zero"); return Math.Round(2.5, MidpointRounding.ToZero); }
            """);
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) && (d.Severity == DiagnosticSeverity.Error || d.Id == "VER101")).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => d.Id + ": " + d.GetMessage())));
    }

    [Theory]
    // Code-only entries (a fresh value) in a specification.
    [InlineData("public static bool M(string s) { Spec.Ensures<bool>(r => r == (s == bool.TrueString), \"true\"); return s == bool.TrueString; }")]
    [InlineData("public static bool M(string s) { Spec.Requires(bool.TryParse(s, out var b), \"parses\"); return bool.TryParse(s, out var c); }")]
    [InlineData("public static int M(KeyValuePair<int, int> p) { Spec.Ensures<int>(r => r == p.Key, \"key\"); return p.Key; }")]
    public async Task ACodeOnlyEntry_IsRefusedInASpecification(string member)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Verified(member), new VerifiableGatekeeperAnalyzer());
        var vers = diags.Where(d => d.Id == "VER006").ToList();
        Assert.True(vers.Count > 0, string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
        // Only the use inside the specification: the same member in code is fine.
        Assert.All(vers, d => Assert.Contains("Spec.", SpecLine(Verified(member), d)));
    }

    private static string SpecLine(string source, Diagnostic d) =>
        source.Split('\n')[d.Location.GetLineSpan().StartLinePosition.Line];

    [Theory]
    // Structural rules that stay: a tuple's element fields, constants (enum members, int.MaxValue), a tuple's == (no method).
    [InlineData("public static int M((int A, int B) t) => t.A + t.Item2;")]
    [InlineData("public static int M((int, int, int, int, int) t) => t.Item5;")]
    [InlineData("public static bool M(DayOfWeek d) => d == DayOfWeek.Monday;")]
    [InlineData("public static bool M(int x) => x < int.MaxValue;")]
    [InlineData("public static bool M((int, int) t, (int, int) u) => t == u;")]
    [InlineData("public static bool M(char c) => char.IsDigit(c);")]
    [InlineData("public static int M(KeyValuePair<int, int> p) => p.Key;")]
    public async Task WhatStaysTrusted_IsAccepted(string member)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Verified(member), new VerifiableGatekeeperAnalyzer());
        Assert.True(!diags.Any(d => d.Id == "VER006"), string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }
}
