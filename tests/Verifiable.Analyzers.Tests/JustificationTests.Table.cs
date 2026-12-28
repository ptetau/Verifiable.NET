using System.Collections.Generic;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests;

/// <summary>The rows of the justifications and the premise kinds.</summary>
public partial class JustificationTests
{
    /// <summary>A program with <c>{P}</c>: proved with <paramref name="Proof"/> in it, refused by <paramref name="Id"/> with <paramref name="Removed"/>.</summary>
    private sealed record Proof364(string Declarations, string Proof, string Removed, string Id, string Reason)
    {
        /// <summary>A second refusal that the same removal gives. Every error must be this one or the first, and both must be there.</summary>
        internal (string Id, string Reason)? Also { get; init; }
    }

    /// <summary>A fact no program can remove: a program that makes it, and the sweep class that backs it, with the text that shows it generates the construct.</summary>
    private sealed record Backing(string Declarations, string Sweep, string Files, string Token, bool Uncovered);

    /// <summary>How the kinds of one justification are shown, or why no kind has it.</summary>
    private sealed record JustificationRow(RowSort Sort, string? WhyNoKind = null);

    private enum RowSort
    {
        None,
        Removal,
        Backed,
        Never,
    }

    private static readonly Dictionary<Justification, JustificationRow> Justifications = new()
    {
        [Justification.EntryFact] = new(RowSort.Removal),
        [Justification.Construction] = new(RowSort.Removal, "The type rules are kept by construction and are EntryFact kinds in the ledger: the rows of TypeAlias and TypeInvariant cover them."),
        [Justification.TypeDomain] = new(RowSort.Backed),
        [Justification.Modelled] = new(RowSort.Backed),
        [Justification.CalleeGuarantee] = new(RowSort.Removal),
        [Justification.Definition] = new(RowSort.Removal),
        [Justification.LoopInvariant] = new(RowSort.None, "Loop invariants reach Z3 through the path condition, not as premises: the value source row 'loop-invariant' is their removal."),
        [Justification.QueryOnly] = new(RowSort.Never),
    };

    private static readonly Dictionary<PremiseKind, string> NeverInABuild = new()
    {
        [PremiseKind.QueryAssumption] = "The --assume of verifiable-query.",
    };

    private static string Class(string members) => "public static class P { " + members + " }";

    private static readonly Dictionary<PremiseKind, Proof364> Proofs = new()
    {
        [PremiseKind.Requires] = new(
            Class("public static int F(int x) { Spec.Requires(x > 0, \"positive\"); return 100 / x; } public static int Use() => F({P});"),
            "1", "0", "VER102", "positive"),
        [PremiseKind.NonNullReference] = new(
            "public sealed record Box(int Size); " + Class("public static int F(Box b) => b.Size; public static int Use() => F({P});"),
            "new Box(1)", "null!", "VER102", "is not null"),
        [PremiseKind.NonDefault] = new(
            Class("public static int F([NonDefault] ImmutableArray<int> items) => items.Length; public static int Use() => F({P});"),
            "ImmutableArray<int>.Empty", "default", "VER102", "default"),
        [PremiseKind.ClosedEnum] = new(
            "[Verifiable] public enum Color { Red = 1, Green = 2 } " +
            Class("public static int F(Color c) { Spec.Ensures<int>(r => r == 1 || r == 2, \"a member\"); return (int)c; } public static int Use() => F({P});"),
            "Color.Red", "(Color)7", "VER102", "Color"),
        [PremiseKind.TypeAlias] = new(
            "[TypeAlias<int>(\"Ids are positive.\")] public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; } " +
            Class("public static int F(Id id) { Spec.Ensures<int>(r => r > 0, \"positive\"); return id.Value; } public static int Use() => F({P});"),
            "new Id(1)", "new Id(0)", "VER102", "Ids are positive."),
        [PremiseKind.TypeInvariant] = new(
            "public sealed record Account(int Balance) { [Invariant(\"No debt.\")] public bool Ok => Balance >= 0; } " +
            Class("public static int F(Account a) { Spec.Ensures<int>(r => r >= 0, \"never negative\"); return a.Balance; } public static int Use() => F({P}).GetHashCode();"),
            "new Account(1)", "new Account(-1)", "VER102", "No debt"),
        [PremiseKind.CalleeEnsures] = new(
            Class("{P}static int Callee() { Spec.Ensures<int>(r => r == 7, \"seven\"); return 7; } public static int Use() { Spec.Ensures<int>(r => r == 7, \"s\"); return Callee(); }"),
            "", "[Unverifiable] ", "VER006", "Callee")
        { Also = ("VER101", "[Unverifiable]") },
        [PremiseKind.SameResult] = new(
            Class("static int Callee(int x) { var y = x; y = y > 5 ? 1 : 0; return y; } public static int Use(int x) { Spec.Requires(x > 0, \"positive\"); Spec.Ensures<int>(r => r == Callee(x), \"s\"); return Callee({P}); }"),
            "x", "x - 1", "VER102", "fails: s;"),
        [PremiseKind.NonNullCtor] = new(
            "public sealed record Box(int Size); " +
            Class("static int F(Box b) => b.Size; [Unverifiable] static Box Maybe() => null!; public static int Use() => F({P});"),
            "new Box(1)", "Maybe()", "VER006", "Maybe")
        { Also = ("VER101", "[Unverifiable]") },
        [PremiseKind.TypeParameterValue] = new(
            "public record Box(int Size); " + Class("static int F<T>(T v) where T : Box{P} => ((Box)v).Size; public static int Use() => F(new Box(1));"),
            "", "?", "VER102", "receiver is null"),
        [PremiseKind.SsaBinding] = new(
            Class("public static int Use() { Spec.Ensures<int>(r => r == 7, \"s\"); var l = ImmutableList<int>.Empty.Add({P}); return l[0]; }"),
            "7", "8", "VER102", "fails: s;"),
        [PremiseKind.HelperBody] = new(
            Class("static int H(int x) => x > 0 ? {P} : 7; public static int Use(int x) { Spec.Ensures<int>(r => r == 7, \"s\"); return H(x); }"),
            "7", "8", "VER102", "fails: s;"),
    };

    private static Backing Back(string members, string class_, string files, string token, bool uncovered = false) =>
        new(Class(members), class_, files, token, uncovered);

    private const string Properties = "TranslationValidationProperties";
    private const string Decimals = "TranslationValidationDecimalProperties";
    private const string Text = "TranslationValidationTextProperties";
    private const string Collections = "TranslationValidationCollectionProperties";
    private const string FloatMath = "TranslationValidationFloatMathProperties";
    private const string Loops = "TranslationValidationLoopProperties";

    private static readonly Dictionary<PremiseKind, Backing> Backed = new()
    {
        [PremiseKind.TypeRange] = Back("public static int F(byte b) { Spec.Ensures<int>(r => r < 256, \"s\"); return b; }",
            Properties, "TvGenerators.cs", "byte"),
        [PremiseKind.EnumRange] = Back("public enum E : byte { A, B } public static int F(E e) { Spec.Ensures<int>(r => r < 256, \"s\"); return (int)e; }",
            "TranslationValidationEnumProperties", "TvFlowGenerators.cs", "enum "),
        [PremiseKind.CollectionAxiom] = Back("public static int F(ImmutableList<int> l) { Spec.Ensures<int>(r => r >= 0, \"s\"); return l.Count; }",
            Collections, "TvColl*.cs", ".Count("),
        [PremiseKind.SpanAxiom] = Back("public static int F(ReadOnlySpan<char> s) { Spec.Ensures<int>(r => r >= 0, \"s\"); return s.Length; }",
            "TranslationValidationSpanProperties", "TvSpans.cs", "AsSpan"),
        [PremiseKind.StringAxiom] = Back("public static int F(string s) { Spec.Requires(s != null, \"made\"); Spec.Ensures<int>(r => r >= 0, \"s\"); return s.Length; }",
            Text, "TvText.cs", ".Length"),
        [PremiseKind.IndexRange] = Back("public static int F(Index i) { Spec.Ensures<int>(r => r >= 0 || r < 0, \"s\"); return i.Value; }",
            Properties, "TvGenerators.cs TvOracle.cs", "Index ", uncovered: true),
        [PremiseKind.CalendarAxiom] = Back("public static int F(DateOnly d) { Spec.Ensures<int>(r => r >= 1 && r <= 12, \"s\"); return d.Month; }",
            "TranslationValidationCalendarProperties", "TvCalendar.cs", "Month"),
        [PremiseKind.DecimalRound] = Back("public static decimal F(decimal d) { Spec.Requires(d >= 0m && d <= 1m, \"small\"); Spec.Ensures<decimal>(r => r >= 0m && r <= 1m, \"s\"); return decimal.Round(d, 2); }",
            Decimals, "TvDecimal.cs", "decimal.Round"),
        [PremiseKind.DecimalRounding] = Back("public static decimal F(decimal d) { Spec.Requires(d >= 1m && d <= 2m, \"small\"); Spec.Ensures<decimal>(r => r > 0m, \"s\"); return d / 3m; }",
            Decimals, "TvDecimal.cs", " / "),
        [PremiseKind.IntegerRounding] = Back("public static double F(Int128 x) { Spec.Requires(x >= 0 && x <= 10, \"small\"); Spec.Ensures<double>(r => r >= 0.0, \"s\"); return (double)x; }",
            "TranslationValidationWideNativeProperties", "TvWide.cs", "(double)"),
        [PremiseKind.FormatAxiom] = Back("public static int F(int x) { Spec.Ensures<int>(r => r > 0, \"s\"); return x.ToString(System.Globalization.CultureInfo.InvariantCulture).Length; }",
            Text, "TvText.cs", "ToString("),
        [PremiseKind.LinqCountAxiom] = Back("public static int F(ImmutableArray<int> a) { Spec.Requires(!a.IsDefault, \"made\"); Spec.Ensures<int>(r => r >= 0, \"s\"); return a.Count(x => x > 0); }",
            Collections, "TvColl*.cs", "Count"),
        [PremiseKind.SumUnfolding] = Back("public static long F() { Spec.Ensures<long>(r => r == 0L, \"s\"); return Spec.Sum(0, 0, i => i); }",
            Loops, "TvFlow*.cs", "Spec.Sum", uncovered: true),
        [PremiseKind.SumCongruence] = Back("public static int F(int n, int m) { Spec.Requires(n >= 0 && n <= 3 && m == n, \"small\"); Spec.Ensures<int>(r => Spec.Sum(0, n, k => (long)k) == Spec.Sum(0, m, k => (long)k), \"s\"); return n; }",
            Loops, "TvFlow*.cs", "Spec.Sum", uncovered: true),
        [PremiseKind.BitVecLink] = Back("public static int F(ImmutableList<int> x) { Spec.Ensures<int>(r => r >= 0 && r <= 32, \"s\"); return System.Numerics.BitOperations.PopCount((uint)x.Count); }",
            Properties, "TvGenerators.cs", "<<"),
        [PremiseKind.FloatMathFact] = Back("public static double F(double x) { Spec.Ensures<double>(r => !(r < 0.0), \"s\"); return Math.Exp(x); }",
            FloatMath, "TvFloat.cs", "Exp"),
        [PremiseKind.SqrtFact] = Back("public static double F(double x) { Spec.Requires(x >= 0.0, \"s\"); Spec.Ensures<double>(r => r >= 0.0, \"s\"); return Math.Sqrt(x); }",
            FloatMath, "TvFloat.cs", "Math.Sqrt"),
        [PremiseKind.GenericClampFact] = Back("public static double F(double x) { Spec.Requires(x >= 0.0 && x <= 1.0, \"s\"); Spec.Ensures<double>(r => r >= 0.0, \"s\"); return double.Clamp(x, 0.0, 1.0); }",
            FloatMath, "TvFloat.cs", "Clamp", uncovered: true),
        [PremiseKind.FloatRemainder] = Back("public static double F(double x) { Spec.Requires(x >= 0.0 && x <= 10.0, \"s\"); Spec.Ensures<double>(r => r >= 0.0, \"s\"); return x % 3.0; }",
            "TranslationValidationFloatRemainder", "TranslationValidationFloatProperties.cs", " % "),
        [PremiseKind.ParseAxiom] = Back("public static decimal F(string s) { Spec.Ensures<decimal>(r => r == 0m, \"s\"); return decimal.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var v) ? 0m : v; }",
            Text, "TvText.cs", "decimal.TryParse", uncovered: true),
        [PremiseKind.DecimalRange] = Back("public static decimal F(string s) { Spec.Ensures<decimal>(r => r <= decimal.MaxValue, \"s\"); return decimal.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m; }",
            Decimals, "TvDecimal.cs", ".TryParse(", uncovered: true),
        [PremiseKind.GuidRange] = Back("public static int F(string s) { Spec.Ensures<int>(r => r == 0 || r == 1, \"s\"); return Guid.TryParse(s, out var v) ? 1 : 0; }",
            Text, "TvText.cs", "Guid.TryParse", uncovered: true),
    };
}
