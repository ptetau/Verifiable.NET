using System;
using System.Collections.Generic;
using System.Linq;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Tests.Bcl;

internal static partial class BclEdgeSweep
{
    /// <summary>
    /// The entries whose call the prover accepts only in one written shape (<see cref="BclManifestTests.ShapeOnly"/>: a receiver from a
    /// static readonly field, a generic receiver, a comparison of groups), so the signature cannot drive the call. The shape is written here,
    /// with the values it is swept over. Null for any other entry.
    /// </summary>
    private static Plan? HandShape(BclEntry entry, int candidate)
    {
        List<Case>? cases = entry.DocId switch
        {
            "M:System.Text.RegularExpressions.Regex.IsMatch(System.String)" =>
                new[] { "null", "\"\"", "\"a\"", "\"aa\"", "\"ab\"", "\"\\uD83D\\uDE00\"" }.Select(v => Hand(entry, $"IsMatch({v})", $"return Rxs§.Only.IsMatch({v});", "bool",
                    outside: "public static class Rxs§ { public static readonly Regex Only = new Regex(\"^a+\\\\z\"); }")).ToList(),
            "M:System.IEquatable`1.Equals(`0)" =>
                Pairs(["int.MinValue", "-1", "0", "1", "int.MaxValue"]).Select(p => Hand(entry, $"Equals({p.A}, {p.B})", $"return GE§({p.A}, {p.B});", "bool",
                    support: "static bool GE§<TKey>(TKey x, TKey y) where TKey : struct, IEquatable<TKey> => x.Equals(y);")).ToList(),
            "M:System.Collections.Generic.EqualityComparer`1.Equals(`0,`0)" =>
                Pairs(["double.NaN", "0.0", "double.NegativeZero", "1.0", "double.PositiveInfinity"]).Select(p => Hand(entry, $"Equals({p.A}, {p.B})",
                    $"return global::System.Collections.Generic.EqualityComparer<double>.Default.Equals({p.A}, {p.B});", "bool")).ToList(),
            "M:System.ValueType.Equals(System.Object)" =>
                Pairs(["int.MinValue", "0", "1", "int.MaxValue"]).Select(p => Hand(entry, $"Equals({p.A}, {p.B})", $"return new Pt§(1, {p.A}).Equals(new Pt§(1, {p.B}));", "bool",
                    outside: "[Verifiable] public readonly struct Pt§ { public readonly int X; public readonly int Y; public Pt§(int x, int y) { X = x; Y = y; } }")).ToList(),
            "M:System.Linq.Enumerable.GroupBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})" =>
                new[] { "default(ImmutableArray<int>)", "ImmutableArray<int>.Empty", "ImmutableArray.Create<int>(1)", "ImmutableArray.Create<int>(1, 1)", "ImmutableArray.Create<int>(int.MinValue, int.MaxValue)" }
                    .Select(v => Hand(entry, $"GroupBy({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.GroupBy(x => x).Any(g => g.Count() > 1);", "bool")).ToList(),
            "M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})" =>
                SortedValues.Select(v => Hand(entry, $"OrderBy({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderBy(x => x < 0 ? \"a\" : \"b\", StringComparer.Ordinal).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})" =>
                SortedValues.Select(v => Hand(entry, $"OrderByDescending({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderByDescending(x => x < 0 ? \"a\" : \"b\", StringComparer.Ordinal).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})" =>
                SortedValues.Select(v => Hand(entry, $"ThenBy({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderBy(x => 0).ThenBy(x => x).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})" =>
                SortedValues.Select(v => Hand(entry, $"ThenBy({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderBy(x => 0).ThenBy(x => x < 0 ? \"a\" : \"b\", StringComparer.Ordinal).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})" =>
                SortedValues.Select(v => Hand(entry, $"ThenByDescending({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderBy(x => 0).ThenByDescending(x => x).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})" =>
                SortedValues.Select(v => Hand(entry, $"ThenByDescending({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.OrderBy(x => 0).ThenByDescending(x => x < 0 ? \"a\" : \"b\", StringComparer.Ordinal).LastOrDefault();", "int")).ToList(),
            "M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})" =>
                SortedValues.Select(v => Hand(entry, $"Order({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.Select(x => x < 0 ? \"a\" : \"B\").Order(StringComparer.Ordinal).Count(t => t == \"a\");", "int")).ToList(),
            "M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})" =>
                SortedValues.Select(v => Hand(entry, $"OrderDescending({v})", $"ImmutableArray<int> xs = {v};\nreturn xs.Select(x => x < 0 ? \"a\" : \"B\").OrderDescending(StringComparer.Ordinal).Count(t => t == \"a\");", "int")).ToList(),
            _ => null,
        };

        return cases is null ? null : new Plan(entry, candidate, [cases.Select(c => c.Describe).ToList()], cases);
    }

    private static readonly string[] SortedValues =
        ["default(ImmutableArray<int>)", "ImmutableArray<int>.Empty", "ImmutableArray.Create<int>(1)", "ImmutableArray.Create<int>(1, -1)", "ImmutableArray.Create<int>(int.MaxValue, 0, int.MinValue)"];

    private static Case Hand(BclEntry entry, string describe, string body, string resultType, string support = "", string outside = "") =>
        new(entry.DocId, describe, body, body, resultType, [describe], support, outside);

    private static IEnumerable<(string A, string B)> Pairs(string[] values) =>
        values.SelectMany(a => values.Select(b => (a, b)));
}
