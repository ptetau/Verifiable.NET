using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using GalaxyCheck;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// GalaxyCheck generators of the flow programs (#205): helper calls, counted loops with exact invariants, and enums. The expressions are the
/// same integer fragment as the other generators (<c>+ - * / %</c>, comparisons, the ternary operator), so the analyzer's answer for each pinned
/// input is decidable and must equal the CLR's.
/// </summary>
internal static class TvFlowGenerators
{
    private static readonly string[] ArithOps = ["+", "-", "*", "/", "%"];
    private static readonly string[] CmpOps = ["<", "<=", ">", ">=", "==", "!="];

    /// <summary>Where an expression may draw its leaves from, and what extra alternatives a kind adds.</summary>
    private sealed record Scope(
        TvType T, string[] Vars, int Callable = 0, TvEnum? Enum = null, string[]? EnumVars = null, string[]? EnumHelpers = null, bool EnumInts = false);

    private static IGen<TvExpr> Lit(TvType t)
    {
        long min = t == TvType.Int ? int.MinValue : long.MinValue;
        long max = t == TvType.Int ? int.MaxValue : long.MaxValue;
        return Gen.Choose(
            (Gen.Int64().Between(-5, 9), 8),
            (Gen.Element(new[] { min, max, -1L, 0L, 1L }), 1)).Select(v => (TvExpr)new TvLit(v));
    }

    // ----- Inputs -------------------------------------------------------------------------------------------------

    private static IGen<long> Small(TvType t) =>
        Gen.Choose((Gen.Int64().Between(-2, 8), 6), (Gen.Element(new[] { -1L, 0L, 3L, 5L, 250L, 255L, 256L, 300L }), 2));

    /// <summary>Inputs small enough that a loop bounded by x runs a few times, with y either small or at an edge.</summary>
    public static IGen<IReadOnlyList<TvInput>> LoopInputs(TvType t, int count)
    {
        long min = t == TvType.Int ? int.MinValue : long.MinValue;
        long max = t == TvType.Int ? int.MaxValue : long.MaxValue;
        var one =
            from x in Gen.Choose((Gen.Int64().Between(0, 6), 8), (Gen.Element(new[] { -1L, 7L, 100L }), 1))
            from y in Gen.Choose((Gen.Int64().Between(-110, 110), 6), (Gen.Element(new[] { min, max, -1L, 0L }), 1))
            from b in Gen.Boolean()
            select new TvInput(x, y, b);
        return one.ListOf().WithCount(count).Select(l => (IReadOnlyList<TvInput>)l.ToList());
    }

    public static IGen<IReadOnlyList<TvInput>> EnumInputs(int count)
    {
        var one =
            from x in Small(TvType.Int)
            from y in Small(TvType.Int)
            from b in Gen.Boolean()
            select new TvInput(x, y, b);
        return one.ListOf().WithCount(count).Select(l => (IReadOnlyList<TvInput>)l.ToList());
    }

    // ----- Integer expressions -------------------------------------------------------------------------------------

    private static TvExpr Fix(string op, TvExpr l, TvExpr r, string anyVar)
    {
        // Two literals fold at compile time (and may not compile: 5 / 0, a constant that overflows), so one side is a variable.
        if (l is TvLit && r is TvLit)
        {
            l = new TvVar(anyVar);
        }

        // A literal zero divisor does not compile.
        if (op is "/" or "%" && r is TvLit { Value: 0 })
        {
            r = new TvLit(1);
        }

        return new TvBin(op, l, r);
    }

    private static IGen<TvExpr> Expr(Scope s, int depth)
    {
        var leaf = Gen.Choose((Gen.Element(s.Vars).Select(v => (TvExpr)new TvVar(v)), 4), (Lit(s.T), 2));
        if (depth == 0)
        {
            return leaf;
        }

        var bin =
            from op in Gen.Element(ArithOps)
            from l in Expr(s, depth - 1)
            from r in Expr(s, depth - 1)
            select Fix(op, l, r, s.Vars[0]);
        var cond =
            from c in Bool(s, depth - 1)
            from a in Expr(s, depth - 1)
            from e in Expr(s, depth - 1)
            select (TvExpr)new TvCond(c, a, e);
        var alternatives = new List<(IGen<TvExpr>, int)> { (leaf, 2), (bin, 5), (cond, 1) };
        if (s.Callable > 0)
        {
            alternatives.Add((
                from j in Gen.Int32().Between(0, s.Callable - 1)
                from a in Expr(s, depth - 1)
                from b in Expr(s, depth - 1)
                select (TvExpr)new TvCall($"H{j}", a, b), 4));
        }

        if (s.Enum is not null && s.EnumInts)
        {
            alternatives.Add((
                from e in Ev(s, depth - 1)
                select (TvExpr)new TvEvToInt(e), 3));
            alternatives.Add((
                from e in Ev(s, depth - 1)
                from sw in Switch(s, depth - 1, e)
                select sw, 3));
            if (s.EnumHelpers is { Length: > 0 })
            {
                alternatives.Add((
                    from h in Gen.Element(s.EnumHelpers)
                    from e in Ev(s, depth - 1)
                    from k in Expr(s, depth - 1)
                    select (TvExpr)new TvCallEnum(h, e, k), 4));
            }
        }

        return Gen.Choose(alternatives.ToArray());
    }

    private static IGen<TvBool> Bool(Scope s, int depth)
    {
        var cmp =
            from op in Gen.Element(CmpOps)
            from l in Expr(s, Math.Max(depth, 0))
            from r in Expr(s, Math.Max(depth, 0))
            select (TvBool)new TvCmp(op, l, FixCmp(l, r, s.Vars[0]).r);
        if (s.Enum is null || !s.EnumInts || s.EnumVars is not { Length: > 0 })
        {
            return cmp;
        }

        var evCmp =
            from op in Gen.Element(s.Enum.Flags ? new[] { "==", "!=" } : new[] { "==", "!=", "<", "<=", ">", ">=" })
            from l in Ev(s, Math.Max(depth - 1, 0))
            from r in Ev(s, Math.Max(depth - 1, 0))
            select (TvBool)new TvEvCmp(op, l, r);
        return Gen.Choose((cmp, 2), (evCmp, 3));
    }

    // A comparison of two literals is a constant: fine for the compiler, so nothing to fix.
    private static (TvExpr l, TvExpr r) FixCmp(TvExpr l, TvExpr r, string anyVar) => (l, r);

    // ----- Enum expressions ------------------------------------------------------------------------------------------

    private static IGen<TvEv> Ev(Scope s, int depth)
    {
        var e = s.Enum!;
        var member = Gen.Element(e.Members.Select(m => m.Name).ToArray()).Select(m => (TvEv)new TvEvMember(e, m));
        var leaves = new List<(IGen<TvEv>, int)> { (member, 3) };
        if (s.EnumVars is { Length: > 0 })
        {
            leaves.Add((Gen.Element(s.EnumVars).Select(v => (TvEv)new TvEvVar(v)), 3));
        }

        var leaf = Gen.Choose(leaves.ToArray());
        if (depth <= 0)
        {
            return leaf;
        }

        var cast = Expr(s with { EnumInts = false }, 1).Select(x => (TvEv)new TvEvCast(e, x));
        var alternatives = new List<(IGen<TvEv>, int)> { (leaf, 3), (cast, 4) };
        if (!e.Flags)
        {
            // Arithmetic on a variable only: on a constant it could overflow at compile time (Col.A - 2 of a byte enum), which does not compile.
            if (s.EnumVars is { Length: > 0 })
            {
                alternatives.Add((
                    from v in Gen.Element(s.EnumVars)
                    from op in Gen.Element(new[] { "+", "-" })
                    from k in Gen.Int32().Between(1, 3)
                    select (TvEv)new TvEvStep(new TvEvVar(v), op, k), 3));
            }
        }
        else
        {
            alternatives.Add((
                from a in Ev(s, depth - 1)
                from b in Ev(s, depth - 1)
                from op in Gen.Element(new[] { "|", "&", "^" })
                select (TvEv)new TvEvBit(op, a, b), 4));
        }

        alternatives.Add((
            from c in Bool(s, depth - 1)
            from a in Ev(s, depth - 1)
            from b in Ev(s, depth - 1)
            select (TvEv)new TvEvCond(c, a, b), 1));
        return Gen.Choose(alternatives.ToArray());
    }

    private static IGen<TvExpr> Switch(Scope s, int depth, TvEv operand)
    {
        var e = s.Enum!;
        var inner = s with { EnumInts = false };
        var values = e.Members.Select(_ => Expr(inner, Math.Min(depth, 1))).ToArray();
        IGen<ImmutableArray<TvExpr>> all = Gen.Constant(ImmutableArray<TvExpr>.Empty);
        foreach (var v in values)
        {
            var prev = all;
            all = from p in prev from x in v select p.Add(x);
        }

        // The arms for some members only, so a value that matches no arm throws (and the analyzer must say so).
        return from arms in all
               from count in Gen.Int32().Between(1, e.Members.Length)
               from discard in Gen.Choose((Gen.Constant<TvExpr?>(null), 2), (Expr(inner, 0).Select(x => (TvExpr?)x), 3))
               select (TvExpr)new TvEvSwitch(
                   operand,
                   e.Members.Take(count).Select((m, i) => (m.Name, arms[i])).ToImmutableArray(),
                   e, discard);
    }

    // ----- Calls ---------------------------------------------------------------------------------------------------

    public static IGen<TvFlowProgram> CallProgram(TvType t, TvArith arithmetic) =>
        from helperCount in Gen.Int32().Between(1, 3)
        from helpers in Helpers(t, helperCount)
        let scope = new Scope(t, ["x", "y"], helperCount)
        from declCount in Gen.Int32().Between(0, 2)
        from body in Decls(scope, declCount)
        from ret in Gen.Choose((Gen.Constant<(TvBool, TvExpr)?>(null), 3), (
            from c in Bool(scope with { Vars = AllVars(body) }, 1)
            from v in Expr(scope with { Vars = AllVars(body) }, 1)
            select ((TvBool, TvExpr)?)(c, v), 1))
        from result in Expr(scope with { Vars = AllVars(body) }, 2)
        let program = new TvFlowProgram(
            TvFlowKind.Calls, t, arithmetic,
            ret is { } r ? body.Add(new TvIfReturn(r.Item1, r.Item2)) : body,
            result, helpers)
        where InlinedSize(program) <= 150
        select program;

    /// <summary>
    /// The size of a statement or the result once every helper call is inlined, the way the analyzer substitutes a helper's body: a parameter that is used twice
    /// counts its argument twice, and an argument the helper never reads is still translated. Nested calls multiply, and a program whose inlined size runs into the thousands makes the analyzer run out of memory
    /// while translating it, so the generators keep the size below a limit.
    /// </summary>
    internal static int InlinedSize(TvFlowProgram p)
    {
        var helpers = p.HelperList.ToDictionary(h => h.Name, h => h.Body);
        int Walk(object? n, Dictionary<string, int> env) => n switch
        {
            TvVar v => env.TryGetValue(v.Name, out var size) ? size : 1,
            TvBin b => 1 + Walk(b.Left, env) + Walk(b.Right, env),
            TvCond c => 1 + Walk(c.Condition, env) + Walk(c.Then, env) + Walk(c.Else, env),
            TvCmp c => 1 + Walk(c.Left, env) + Walk(c.Right, env),
            TvNeg g => 1 + Walk(g.Operand, env),
            TvCall c => 1 + Walk(helpers[c.Name], new Dictionary<string, int> { ["a"] = Walk(c.A, env), ["b"] = Walk(c.B, env) }) + Walk(c.A, env) + Walk(c.B, env),
            TvDecl d => Walk(d.Init, env),
            TvIfReturn r => Walk(r.Condition, env) + Walk(r.Value, env),
            _ => 1,
        };

        var none = new Dictionary<string, int>();
        return Math.Max(p.Body.Select(s => Walk(s, none)).DefaultIfEmpty(0).Max(), Walk(p.Result, none));
    }

    private static string[] AllVars(ImmutableArray<TvStmt> body) =>
        new[] { "x", "y" }.Concat(body.OfType<TvDecl>().Select(d => d.Name)).ToArray();

    private static IGen<ImmutableArray<TvFlowHelper>> Helpers(TvType t, int count)
    {
        IGen<ImmutableArray<TvFlowHelper>> acc = Gen.Constant(ImmutableArray<TvFlowHelper>.Empty);
        for (var j = 0; j < count; j++)
        {
            var index = j;
            var prev = acc;
            acc = from p in prev
                  from body in Expr(new Scope(t, ["a", "b"], index), 2)
                  select p.Add(new TvFlowHelper($"H{index}", null, body));
        }

        return acc;
    }

    private static IGen<ImmutableArray<TvStmt>> Decls(Scope scope, int remaining, int next = 0)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<TvStmt>.Empty);
        }

        var name = $"v{next}";
        return from init in Expr(scope, 2)
               from rest in Decls(scope with { Vars = scope.Vars.Append(name).ToArray() }, remaining - 1, next + 1)
               select rest.Insert(0, new TvDecl(name, init));
    }

    // ----- Loops ---------------------------------------------------------------------------------------------------

    public static IGen<TvFlowProgram> LoopProgram(TvType t, TvArith arithmetic) =>
        from shape in Gen.Element(Enum.GetValues<TvLoopShape>())
        from a in Gen.Int64().Between(-9, 9)
        from stepFromY in Gen.Boolean()
        from kLit in Gen.Int64().Between(-5, 5)
        from minus in Gen.Boolean()
        from guardReturn in Gen.Int64().Between(-3, 3)
        let k = stepFromY ? (TvExpr)new TvVar("y") : new TvLit(kLit)
        let low = shape == TvLoopShape.DoWhile ? 1 : 0
        let scope = new Scope(t, ["x", "y", "acc"])
        from tail in Expr(scope, 1)
        from op in Gen.Element(ArithOps)
        from accFirst in Gen.Boolean()
        let guards = Guards(low, stepFromY, guardReturn)
        select new TvFlowProgram(
            TvFlowKind.Loops, t, arithmetic,
            guards.Add(new TvLoop(shape, a, k, minus)),
            op is "/" or "%" && tail is TvLit { Value: 0 } ? new TvVar("acc")
                : accFirst ? new TvBin(op, new TvVar("acc"), tail) : new TvBin(op, tail, new TvVar("acc")));

    private static ImmutableArray<TvStmt> Guards(int low, bool stepFromY, long returned)
    {
        var x = new TvIfReturn(new TvLogic("||", new TvCmp("<", new TvVar("x"), new TvLit(low)), new TvCmp(">", new TvVar("x"), new TvLit(6))), new TvLit(returned));
        var y = new TvIfReturn(new TvLogic("||", new TvCmp("<", new TvVar("y"), new TvLit(-100)), new TvCmp(">", new TvVar("y"), new TvLit(100))), new TvLit(returned));
        return stepFromY ? [x, y] : [x];
    }

    // ----- Enums ---------------------------------------------------------------------------------------------------

    private static readonly (string Under, bool Flags, long[] Values)[] EnumShapes =
    [
        ("int", false, [0, 1, 2]),
        ("int", false, [0, 3, 5]),
        ("int", false, [1, 2, 4]),
        ("int", false, [-1, 0, 1]),
        ("int", false, [10, 20, 30, 250]),
        ("byte", false, [0, 3, 5]),
        ("byte", false, [1, 200, 255]),
        ("int", true, [1, 2, 4]),
        ("byte", true, [1, 2, 4, 128]),
    ];

    private static readonly string[] MemberNames = ["A", "B", "C", "D"];

    private static IGen<TvEnum> EnumType() =>
        from shape in Gen.Element(EnumShapes)
        from closed in Gen.Boolean()
        select new TvEnum(
            "Col", shape.Under, closed && !shape.Flags, shape.Flags,
            shape.Values.Select((v, i) => (MemberNames[i], v)).ToImmutableArray());

    public static IGen<TvFlowProgram> EnumProgram(TvArith arithmetic) =>
        from e in EnumType()
        from helperCount in Gen.Int32().Between(0, 2)
        let helperNames = Enumerable.Range(0, helperCount).Select(j => $"H{j}").ToArray()
        from helpers in EnumHelpers(e, helperCount)
        let scope0 = new Scope(TvType.Int, ["x", "y"], 0, e, [], helperNames, EnumInts: true)
        from enumCount in Gen.Int32().Between(1, 2)
        from locals in EvDecls(scope0, e, enumCount)
        let scope = scope0 with { EnumVars = locals.OfType<TvEvDecl>().Select(d => d.Name).ToArray() }
        from result in Expr(scope, 3)
        select new TvFlowProgram(TvFlowKind.Enums, TvType.Int, arithmetic, locals, result, helpers, e);

    private static IGen<ImmutableArray<TvFlowHelper>> EnumHelpers(TvEnum e, int count)
    {
        // A helper reads its enum parameter as an integer or through a comparison; a switch in a helper is not summarised exactly, so it is left out.
        var scope = new Scope(TvType.Int, ["k"]);
        var asInt = (TvExpr)new TvEvToInt(new TvEvVar("c"));
        var one = Gen.Choose(
            (from op in Gen.Element(ArithOps)
             from r in Expr(scope, 1)
             select Fix(op, asInt, r, "k"), 3),
            (from op in Gen.Element(ArithOps)
             from l in Expr(scope, 1)
             select Fix(op, l, asInt, "k"), 2),
            (from cmp in Gen.Element(e.Flags ? new[] { "==", "!=" } : new[] { "==", "!=", "<", ">=" })
             from m in Gen.Element(e.Members.Select(x => x.Name).ToArray())
             from a in Expr(scope, 1)
             from b in Expr(scope, 1)
             select (TvExpr)new TvCond(new TvEvCmp(cmp, new TvEvVar("c"), new TvEvMember(e, m)), a, b), 3));
        IGen<ImmutableArray<TvFlowHelper>> acc = Gen.Constant(ImmutableArray<TvFlowHelper>.Empty);
        for (var j = 0; j < count; j++)
        {
            var index = j;
            var prev = acc;
            acc = from p in prev from body in one select p.Add(new TvFlowHelper($"H{index}", e, body));
        }

        return acc;
    }

    private static IGen<ImmutableArray<TvStmt>> EvDecls(Scope scope, TvEnum e, int remaining, int next = 0)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<TvStmt>.Empty);
        }

        var name = $"e{next}";
        return from init in Ev(scope, 2)
               from rest in EvDecls(scope with { EnumVars = (scope.EnumVars ?? []).Append(name).ToArray() }, e, remaining - 1, next + 1)
               select rest.Insert(0, new TvEvDecl(name, e, init));
    }
}
