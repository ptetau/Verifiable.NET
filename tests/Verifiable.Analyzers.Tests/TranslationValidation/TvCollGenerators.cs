using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using GalaxyCheck;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// GalaxyCheck generators of small C# methods over <c>ImmutableArray&lt;int&gt;</c>, <c>ImmutableList&lt;int&gt;</c>,
/// <c>ImmutableDictionary&lt;int,int&gt;</c> and <c>ImmutableHashSet&lt;int&gt;</c>: construction, <c>Add</c>, <c>SetItem</c>, <c>RemoveAt</c>,
/// <c>Insert</c>, <c>Remove</c>, the indexer, <c>Count</c>/<c>Length</c>/<c>IsEmpty</c>, <c>Contains</c>/<c>ContainsKey</c>, and LINQ
/// <c>Any</c>/<c>All</c>/<c>Count</c> over <c>Where</c>/<c>Select</c>. Indexes and keys are drawn from a range slightly wider than the
/// collections, so many programs throw. Collection parameters may be <c>?</c>-annotated (null) or, for an array, <c>default</c>.
/// </summary>
internal static class TvCollGenerators
{
    private static readonly TvCollKind[] AllKinds = [TvCollKind.Array, TvCollKind.List, TvCollKind.Dict, TvCollKind.Set];
    private static readonly TvCollKind[] Indexable = [TvCollKind.Array, TvCollKind.List, TvCollKind.Dict];
    private static readonly TvCollKind[] Queryable = [TvCollKind.Array, TvCollKind.List];
    private static readonly TvCollKind[] Searchable = [TvCollKind.Array, TvCollKind.List, TvCollKind.Dict, TvCollKind.Set];
    private static readonly TvCollKind[] CanBeEmpty = [TvCollKind.Array, TvCollKind.List, TvCollKind.Dict, TvCollKind.Set];
    private static readonly string[] SetAlgebra = ["Union", "Intersect", "Except", "SymmetricExcept"];
    private static readonly string[] SetComparisons = ["IsSubsetOf", "IsSupersetOf", "IsProperSubsetOf", "IsProperSupersetOf", "Overlaps", "SetEquals"];
    private static readonly TvCollKind[] BoxKinds = [TvCollKind.List, TvCollKind.Dict, TvCollKind.Set];
    private static readonly string[] CmpOps = ["<", "<=", ">", ">=", "==", "!="];
    private static readonly string[] MapOps = ["+", "-", "*"];

    /// <summary>A refusal the analyzer must keep: a member it does not model, or a comparer.</summary>
    private static readonly string[] Refused =
    [
        "ImmutableList.Create<int>(1, 2).IndexOf(2, 0, 2, EqualityComparer<int>.Default)",
        "((ImmutableHashSet<int>)[1, 2]).Count",
        "(ImmutableDictionary<int, int>.Empty.ContainsValue(1) ? 1 : 0)",
        "(new BoxA(ImmutableArray<int>.Empty) == new BoxA(ImmutableArray<int>.Empty) ? 1 : 0)",
        "ImmutableList<int>.Empty.Add(3).Reverse(0, 1).Count",
        "ImmutableList<int>.Empty.Add(3).Sort().Count",
        "ImmutableHashSet.Create<int>(EqualityComparer<int>.Default, 1).Count",
        "ImmutableDictionary<int, int>.Empty.Add(1, 2).Keys.Count()",
        "ImmutableArray.Create<int>(3, 1).Sort().Length",
        "(ImmutableList.Create<int>(1, 2).BinarySearch(2) >= 0 ? 1 : 0)",
        "ImmutableList.Create<int>(1, 2).Remove(2, EqualityComparer<int>.Default).Count",
        "(ImmutableArray.Create<int>(1).Contains(1, EqualityComparer<int>.Default) ? 1 : 0)",
        "ImmutableArray.Create<int>(1, 2).RemoveRange(ImmutableArray.Create<int>(2)).Length",
        "ImmutableList.Create<int>(1, 2).InsertRange(0, ImmutableList.Create<int>(3)).Count",
        "ImmutableHashSet<int>.Empty.Add(1).Count(v => v > 0)",
    ];

    /// <summary>A collection the generator may use: a parameter or a local, and whether it may be null (or a default array).</summary>
    private sealed record CVar(string Name, TvCollKind Kind, bool MaybeNull);

    private sealed record Scope(string[] Ints, ImmutableArray<CVar> Colls)
    {
        public Scope With(CVar v) => this with { Colls = Colls.Add(v) };

        /// <summary>The same scope after a test that rules out null (or a default array) for <paramref name="name"/>.</summary>
        public Scope Safe(string name) => this with { Colls = Colls.Select(c => c.Name == name ? c with { MaybeNull = false } : c).ToImmutableArray() };
    }

    // ----- Inputs ---------------------------------------------------------------------------------------------------

    private static IGen<int> Small() => Gen.Int32().Between(-2, 5);

    private static IGen<TvCollArg> Arg(TvCollParam p) =>
        from shape in p.Kind == TvCollKind.Array
            ? Gen.Choose((Gen.Constant(TvCollShape.Items), 4), (Gen.Constant(TvCollShape.Default), 1))
            : p.Nullable
                ? Gen.Choose((Gen.Constant(TvCollShape.Items), 3), (Gen.Constant(TvCollShape.Null), 1))
                : Gen.Constant(TvCollShape.Items)
        from n in Gen.Int32().Between(0, 3)
        from keys in Small().ListOf().WithCount(n)
        from vals in Small().ListOf().WithCount(n)
        let ks = (p.Kind is TvCollKind.Set or TvCollKind.Dict ? keys.Distinct() : keys).ToImmutableArray()
        select shape == TvCollShape.Items
            ? new TvCollArg(shape, ks, p.Kind == TvCollKind.Dict ? vals.Take(ks.Length).ToImmutableArray() : [])
            : shape == TvCollShape.Null ? TvCollArg.Null : TvCollArg.Default;

    public static IGen<IReadOnlyList<TvCollInput>> Inputs(ImmutableArray<TvCollParam> ps, int count)
    {
        var one =
            from x in Small()
            from y in Small()
            from b in Gen.Boolean()
            from args in ArgsOf(ps)
            select new TvCollInput(x, y, b, args);
        return one.ListOf().WithCount(count).Select(l => (IReadOnlyList<TvCollInput>)l.ToList());
    }

    private static IGen<ImmutableArray<TvCollArg>> ArgsOf(ImmutableArray<TvCollParam> ps)
    {
        var acc = Gen.Constant(ImmutableArray<TvCollArg>.Empty);
        foreach (var p in ps)
        {
            var prev = acc;
            acc = from a in prev from x in Arg(p) select a.Add(x);
        }

        return acc;
    }

    // ----- Expressions ----------------------------------------------------------------------------------------------

    private static IGen<TvExpr> Lit() => Gen.Int32().Between(-1, 4).Select(v => (TvExpr)new TvLit(v));

    private static IGen<TvExpr> Leaf(Scope s) =>
        Gen.Choose((Lit(), 3), (Gen.Element(s.Ints).Select(v => (TvExpr)new TvVar(v)), 3));

    /// <summary>An index or key: a small value, or one tied to a collection's size, to reach the edge of its range.</summary>
    private static IGen<TvExpr> Idx(Scope s)
    {
        var options = new List<(IGen<TvExpr>, int)> { (Leaf(s), 5) };
        var safe = s.Colls.Where(c => !c.MaybeNull).ToArray();
        if (safe.Length > 0)
        {
            options.Add((Gen.Element(safe).Select(c => (TvExpr)new TvCollSize(new TvCollVar(c.Kind, c.Name))), 2));
            options.Add((Gen.Element(safe).Select(c => (TvExpr)new TvBin("-", new TvCollSize(new TvCollVar(c.Kind, c.Name)), new TvLit(1))), 2));
        }

        return Gen.Choose(options.ToArray());
    }

    private static IGen<TvColl> CollOf(TvCollKind k, Scope s, int depth)
    {
        var options = new List<(IGen<TvColl>, int)> { (Gen.Constant((TvColl)new TvCollEmpty(k)), 1) };
        foreach (var v in s.Colls.Where(c => c.Kind == k))
        {
            options.Add((Gen.Constant((TvColl)new TvCollVar(k, v.Name)), v.MaybeNull ? 1 : 3));
        }

        if (k != TvCollKind.Dict)
        {
            // ImmutableHashSet.Create is not modelled (a set is built from Empty and Add, or a collection expression).
            if (k != TvCollKind.Set)
            {
                options.Add((
                    from n in Gen.Int32().Between(0, 3)
                    from items in Leaf(s).ListOf().WithCount(n)
                    select (TvColl)new TvCollCreate(k, items.ToImmutableArray()), 3));
            }
        }

        if (depth > 0)
        {
            IGen<TvColl> Op(string name, params IGen<TvExpr>[] args) =>
                from src in CollOf(k, s, depth - 1)
                from a in Sequence(args)
                select (TvColl)new TvCollOp(k, src, name, a);

            var ops = k switch
            {
                TvCollKind.Array or TvCollKind.List => new[]
                {
                    (Op("Add", Leaf(s)), 3), (Op("SetItem", Idx(s), Leaf(s)), 3), (Op("RemoveAt", Idx(s)), 3),
                    (Op("Insert", Idx(s), Leaf(s)), 3),
                    // #202: removal, ranges, Clear, concatenation and the conversions between the two kinds.
                    (Op("Remove", Leaf(s)), 2), (Op("RemoveRange", Idx(s), Idx(s)), 2),
                    (Op(k == TvCollKind.Array ? "Slice" : "GetRange", Idx(s), Idx(s)), 2), (Op("Clear"), 1),
                    (from src in CollOf(k, s, depth - 1)
                     from itemsKind in Gen.Element(Queryable)
                     from items in CollOf(itemsKind, s, depth - 1)
                     select (TvColl)new TvCollAddRange(k, src, items), 2),
                    (from srcKind in Gen.Element(Queryable)
                     from src in CollOf(srcKind, s, depth - 1)
                     from viaCreateRange in Gen.Boolean()
                     select (TvColl)new TvCollConvert(k, src, viaCreateRange), 2)
                },
                TvCollKind.Dict => new[]
                {
                    (Op("Add", Idx(s), Leaf(s)), 4), (Op("SetItem", Idx(s), Leaf(s)), 3), (Op("Remove", Idx(s)), 2), (Op("Clear"), 1),
                    (from src in CollOf(k, s, depth - 1) from other in CollOf(k, s, depth - 1) select (TvColl)new TvCollBulk(k, src, "SetItems", other), 2),
                    (from src in CollOf(k, s, depth - 1)
                     from keysKind in Gen.Element(new[] { TvCollKind.Array, TvCollKind.List, TvCollKind.Set })
                     from keys in CollOf(keysKind, s, depth - 1)
                     select (TvColl)new TvCollBulk(k, src, "RemoveRange", keys), 2)
                },
                _ => new[]
                {
                    (Op("Add", Leaf(s)), 4), (Op("Remove", Leaf(s)), 3), (Op("Clear"), 1),
                    (from src in CollOf(k, s, depth - 1)
                     from op in Gen.Element(SetAlgebra)
                     from other in CollOf(k, s, depth - 1)
                     select (TvColl)new TvCollBulk(k, src, op, other), 3)
                }
            };
            options.AddRange(ops);
            options.Add((
                from c in Bool(s, depth - 1)
                from a in CollOf(k, s, depth - 1)
                from e in CollOf(k, s, depth - 1)
                select (TvColl)new TvCollCond(k, c, a, e), 1));
        }

        return Gen.Choose(options.ToArray());
    }

    private static IGen<ImmutableArray<TvExpr>> Sequence(IGen<TvExpr>[] gens)
    {
        var acc = Gen.Constant(ImmutableArray<TvExpr>.Empty);
        foreach (var g in gens)
        {
            var prev = acc;
            acc = from a in prev from x in g select a.Add(x);
        }

        return acc;
    }

    private static IGen<TvLinqStep> Pred(Scope s) =>
        from op in Gen.Element(CmpOps)
        from k in Gen.Choose((Lit(), 4), (Gen.Element(new[] { "x", "y" }).Select(v => (TvExpr)new TvVar(v)), 2))
        select new TvLinqStep("Where", op, k);

    private static IGen<TvLinqStep> Map(Scope s) =>
        Gen.Choose(
            (Gen.Constant(new TvLinqStep("Select", "id", new TvLit(0))), 1),
            (from op in Gen.Element(MapOps)
             from k in Gen.Choose((Gen.Int32().Between(0, 3).Select(v => (TvExpr)new TvLit(v)), 4), (Gen.Element(new[] { "x", "y" }).Select(v => (TvExpr)new TvVar(v)), 2))
             select new TvLinqStep("Select", op, k), 4));

    /// <summary>A step that moves indexes (#202): it may only come before Where and Distinct.</summary>
    private static IGen<TvLinqStep> Move(Scope s) =>
        Gen.Choose(
            (from k in Leaf(s) select new TvLinqStep("Take", "value", k), 2),
            (from k in Leaf(s) select new TvLinqStep("Skip", "value", k), 2),
            (Gen.Constant(new TvLinqStep("Reverse", "none", new TvLit(0))), 1),
            (from k in Leaf(s) select new TvLinqStep("Append", "value", k), 1),
            (from k in Leaf(s) select new TvLinqStep("Prepend", "value", k), 1));

    private static readonly string[] IntTerminals =
        ["Count", "Count", "First", "Last", "Single", "FirstOrDefault", "LastOrDefault", "SingleOrDefault", "ElementAt", "ElementAtOrDefault", "Min", "Max", "Sum"];

    private static IGen<TvQuery> Query(Scope s, int depth, bool wantInt) =>
        from kind in Gen.Element(Queryable)
        from src in CollOf(kind, s, Math.Max(depth - 1, 0))
        from nMoves in Gen.Int32().Between(0, 1)
        from moves in Move(s).ListOf().WithCount(nMoves)
        from nSteps in Gen.Int32().Between(0, 2)
        from steps in Gen.Choose((Pred(s), 3), (Map(s), 2), (Gen.Constant(new TvLinqStep("Distinct", "none", new TvLit(0))), 1)).ListOf().WithCount(nSteps)
        let filtered = steps.Any(st => st.Name is "Where" or "Distinct")
        from terminal in wantInt
            ? Gen.Element(IntTerminals.Where(t => !filtered || t is not ("ElementAt" or "ElementAtOrDefault")).ToArray())
            : Gen.Element(new[] { "Any", "All" })
        from withPred in terminal == "All" ? Gen.Constant(true) : terminal is "Min" or "Max" or "Sum" or "ElementAt" or "ElementAtOrDefault" ? Gen.Constant(false) : Gen.Boolean()
        from pred in Pred(s)
        from index in Idx(s)
        select new TvQuery(src, moves.Concat(steps).ToImmutableArray(), terminal, withPred ? pred : null,
            terminal is "ElementAt" or "ElementAtOrDefault" ? index : null);

    private static IGen<TvExpr> Int(Scope s, int depth)
    {
        var options = new List<(IGen<TvExpr>, int)>
        {
            (Leaf(s), 4),
            (from k in Gen.Element(AllKinds) from c in CollOf(k, s, depth) select (TvExpr)new TvCollSize(c), 3),
            (from k in Gen.Element(Indexable) from c in CollOf(k, s, depth) from i in Idx(s) select (TvExpr)new TvCollIndex(c, i), 4),
            (Query(s, depth, true).Select(q => (TvExpr)new TvQueryInt(q)), 3),
            (from k in Gen.Element(Queryable)
             from c in CollOf(k, s, depth)
             from op in Gen.Element(new[] { "IndexOf", "LastIndexOf" })
             from i in Leaf(s)
             select (TvExpr)new TvCollSearch(c, op, i), 2),
            (from c in CollOf(TvCollKind.Dict, s, depth)
             from k in Idx(s)
             from n in Gen.Int32().Between(0, 999999)
             select (TvExpr)new TvDictTryGet(c, k, $"t{n}"), 2),
            (from queue in Gen.Boolean()
             from n in Gen.Int32().Between(0, 3)
             from pushes in Gen.Choose((Leaf(s).Select(e => (TvExpr?)e), 3), (Gen.Constant((TvExpr?)null), 2)).ListOf().WithCount(n)
             from readEmpty in Gen.Boolean()
             select (TvExpr)new TvStackQueue(queue, pushes.ToImmutableArray(), readEmpty), 1),
            (from n in Gen.Int32().Between(0, 3)
             from steps in (from add in Gen.Choose((Gen.Constant(true), 3), (Gen.Constant(false), 1)) from item in Leaf(s) select (add, item)).ListOf().WithCount(n)
             from terminal in Gen.Element(new[] { "Min", "Max", "Count" })
             select (TvExpr)new TvSortedSet(steps.ToImmutableArray(), terminal), 1)
        };
        if (depth > 0)
        {
            options.Add((
                from op in Gen.Element(new[] { "+", "-" })
                from l in Int(s, depth - 1)
                from r in Leaf(s)
                select (TvExpr)new TvBin(op, l, r), 1));
            options.Add((
                from c in Bool(s, depth - 1)
                from a in Int(s, depth - 1)
                from e in Int(s, depth - 1)
                select (TvExpr)new TvCond(c, a, e), 1));
        }

        // (l is null ? a : e): in the else branch the collection is known not to be null.
        foreach (var v in s.Colls.Where(c => c.MaybeNull))
        {
            options.Add((
                from a in Leaf(s)
                from e in Int(s.Safe(v.Name), Math.Min(depth, 1))
                select (TvExpr)new TvCond(new TvCollNullTest(v.Kind, v.Name), a, e), 2));
        }

        return Gen.Choose(options.ToArray());
    }

    private static IGen<TvBool> Bool(Scope s, int depth)
    {
        var options = new List<(IGen<TvBool>, int)>
        {
            (Gen.Constant((TvBool)new TvBoolVar("b")), 1),
            (from op in Gen.Element(CmpOps) from l in Int(s, Math.Max(depth - 1, 0)) from r in Leaf(s) select (TvBool)new TvCmp(op, l, r), 3),
            (from k in Gen.Element(CanBeEmpty) from c in CollOf(k, s, depth) select (TvBool)new TvCollIsEmpty(c), 2),
            (from k in Gen.Element(Searchable) from c in CollOf(k, s, depth) from i in Idx(s) select (TvBool)new TvCollContains(c, i), 3),
            (Query(s, depth, false).Select(q => (TvBool)new TvQueryBool(q)), 3),
            (from a in CollOf(TvCollKind.Set, s, depth)
             from op in Gen.Element(SetComparisons)
             from b in CollOf(TvCollKind.Set, s, depth)
             select (TvBool)new TvSetCompare(a, op, b), 2),
            // Collections compare by reference. Built apart they are different objects, even when they hold the same items.
            (from k in Gen.Element(BoxKinds)
             from op in Gen.Element(new[] { "==", "!=" })
             from l in CollOf(k, s, Math.Min(depth, 1))
             from r in CollOf(k, s, Math.Min(depth, 1))
             select (TvBool)new TvCollBoxEq(op, l, r), 2),
            (from k in Gen.Element(AllKinds)
             from op in Gen.Element(new[] { "==", "!=" })
             from l in CollOf(k, s, 0)
             from r in CollOf(k, s, 0)
             select (TvBool)new TvCollEq(op, l, r), 1)
        };
        foreach (var v in s.Colls.Where(c => c.MaybeNull))
        {
            options.Add((Gen.Constant((TvBool)new TvCollNullTest(v.Kind, v.Name)), 2));
        }

        if (depth > 0)
        {
            options.Add((Bool(s, depth - 1).Select(c => (TvBool)new TvNot(c)), 1));
        }

        return Gen.Choose(options.ToArray());
    }

    // ----- Programs -------------------------------------------------------------------------------------------------

    private static IGen<ImmutableArray<TvCollParam>> Params()
    {
        var one = (int i) =>
            from kind in Gen.Element(AllKinds)
            from nullable in Gen.Boolean()
            select new TvCollParam($"p{i}", kind, nullable);
        return
            from n in Gen.Choose((Gen.Constant(0), 1), (Gen.Constant(1), 4), (Gen.Constant(2), 2))
            from first in one(0)
            from second in one(1)
            select n == 0 ? ImmutableArray<TvCollParam>.Empty : n == 1 ? ImmutableArray.Create(first) : ImmutableArray.Create(first, second);
    }

    private static IGen<(ImmutableArray<TvStmt> Stmts, Scope Scope)> Body(Scope s, int remaining, int next)
    {
        if (remaining == 0)
        {
            return Gen.Constant((ImmutableArray<TvStmt>.Empty, s));
        }

        var intName = $"v{next}";
        var collName = $"c{next}";

        var intDecl =
            from init in Int(s, 2)
            from rest in Body(s with { Ints = s.Ints.Append(intName).ToArray() }, remaining - 1, next + 1)
            select (rest.Stmts.Insert(0, new TvDecl(intName, init)), rest.Scope);

        var collDecl =
            from kind in Gen.Element(AllKinds)
            from asLiteral in Gen.Choose((Gen.Constant(false), 4), (Gen.Constant(true), 1))
            from init in asLiteral && kind is TvCollKind.List or TvCollKind.Array
                ? from n in Gen.Int32().Between(0, 3)
                  from items in Leaf(s).ListOf().WithCount(n)
                  select (TvColl)new TvCollLiteral(kind, items.ToImmutableArray())
                : CollOf(kind, s, 2)
            from rest in Body(s.With(new CVar(collName, kind, false)), remaining - 1, next + 1)
            select (rest.Stmts.Insert(0, new TvCollDecl(collName, init)), rest.Scope);

        var ifReturn =
            from c in Bool(s, 1)
            from v in Int(s, 1)
            from rest in Body(s, remaining - 1, next)
            select (rest.Stmts.Insert(0, new TvIfReturn(c, v)), rest.Scope);

        var options = new List<(IGen<(ImmutableArray<TvStmt>, Scope)>, int)> { (intDecl, 2), (collDecl, 4), (ifReturn, 1) };
        foreach (var v in s.Colls.Where(c => c.MaybeNull))
        {
            // if (p is null) { return e; }  -- the rest of the method may use p.
            options.Add((
                from e in Int(s, 1)
                from rest in Body(s.Safe(v.Name), remaining - 1, next)
                select (rest.Stmts.Insert(0, new TvIfReturn(new TvCollNullTest(v.Kind, v.Name), e)), rest.Scope), 3));
        }

        return Gen.Choose(options.ToArray());
    }

    public static IGen<TvCollProgram> Program(TvArith arithmetic) =>
        from ps in Params()
        let first = new Scope(
            ["x", "y"],
            ps.Select(p => new CVar(p.Name, p.Kind, p.Kind == TvCollKind.Array || p.Nullable)).ToImmutableArray())
        from count in Gen.Int32().Between(1, 4)
        from body in Body(first, count, 0)
        from result in Int(body.Scope, 2)
        from refusal in Gen.Choose((Gen.Constant(false), 14), (Gen.Constant(true), 1))
        from raw in Gen.Element(Refused)
        select new TvCollProgram(
            arithmetic,
            ps,
            body.Stmts,
            refusal ? new TvBin("+", result, new TvRaw(raw)) : result,
            refusal);
}
