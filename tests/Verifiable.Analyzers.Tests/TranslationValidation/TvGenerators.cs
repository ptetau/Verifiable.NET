using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using GalaxyCheck;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// GalaxyCheck generators of small C# methods over the integer fragment the analyzer supports:
/// <c>+ - * / %</c>, unary minus, comparisons, <c>&amp;&amp; || !</c>, the ternary operator, <c>Math.Abs/Min/Max</c>,
/// locals and if/else. Bit programs add <c>~ &amp; | ^ &lt;&lt; &gt;&gt;</c>, casts that wrap through a narrower type, and
/// compound assignments on narrow and unsigned locals. String programs add <c>Length</c>, <c>+</c>, <c>Contains</c>, <c>StartsWith</c> and
/// <c>==</c> on strings.
/// </summary>
internal static class TvGenerators
{
    private static readonly string[] ArithOps = ["+", "-", "*", "/", "%"];
    private static readonly string[] BitOps = ["&", "|", "^"];
    private static readonly string[] ShiftOps = ["<<", ">>"];
    private static readonly string[] StepOps = ["+", "-", "*", "&", "|", "^", "/", "%", "++", "--", "<<", ">>"];
    private static readonly string[] IntNarrow = ["byte", "sbyte", "short", "ushort", "char", "uint"];
    private static readonly string[] LongNarrow = ["byte", "sbyte", "short", "ushort", "char", "int", "uint", "ulong"];
    private static readonly string[] CmpOps = ["<", "<=", ">", ">=", "==", "!="];
    private static readonly string[] MinMax = ["Min", "Max"];
    private static readonly string[] LogicOps = ["&&", "||"];
    private static readonly string[] StrPreds = ["Contains", "StartsWith", "==", "Equals"];

    // Two letters are enough to make prefixes and substrings that do and do not match. Plain ASCII letters also keep
    // culture-sensitive StartsWith equal to the ordinal prefix test.
    private static readonly string[] Words = ["", "a", "b", "ab", "ba", "aab"];

    /// <summary>What an expression may use.</summary>
    private sealed record Scope(TvType T, string[] Vars, bool Strings, bool Bits = false, bool Nullables = false, TvRecord[]? Types = null, TvRecVar[]? Recs = null, bool Native = false, bool Numerics = false);

    /// <summary>Mostly small values, sometimes a value at or next to the edge of the type.</summary>
    public static IGen<long> Value(TvType t)
    {
        long min = t == TvType.Int ? int.MinValue : long.MinValue;
        long max = t == TvType.Int ? int.MaxValue : long.MaxValue;
        var edges = new[] { min, min + 1, -1L, 0L, 1L, max - 1, max };
        return Gen.Choose(
            (Gen.Int64().Between(-12, 12), 8),
            (Gen.Element(edges), 2));
    }

    /// <summary>An <c>int?</c> input: null about a third of the time, else an ordinary value.</summary>
    private static IGen<long?> NullableValue() =>
        Gen.Choose((Gen.Constant((long?)null), 3), (Value(TvType.Int).Select(v => (long?)v), 6));

    public static IGen<TvInput> Input(TvType t, bool strings, bool nullables = false) =>
        from x in Value(t)
        from y in Value(t)
        from b in Gen.Boolean()
        from s in strings ? Gen.Element(Words) : Gen.Constant("")
        from u in strings ? Gen.Element(Words) : Gen.Constant("")
        from n in nullables ? NullableValue() : Gen.Constant((long?)null)
        from m in nullables ? NullableValue() : Gen.Constant((long?)null)
        select new TvInput(x, y, b, s, u, n, m);

    public static IGen<IReadOnlyList<TvInput>> Inputs(TvType t, int count, bool strings = false, bool nullables = false) =>
        Input(t, strings, nullables).ListOf().WithCount(count).Select(l => (IReadOnlyList<TvInput>)l.ToList());

    public static IGen<TvProgram> Program(
        TvType t, TvArith arithmetic, bool strings = false, bool bits = false, bool nullables = false, bool native = false, bool numerics = false) =>
        from count in Gen.Int32().Between(0, 3)
        from body in Body(new Scope(t, ["x", "y"], strings, bits, nullables, Native: native, Numerics: numerics), count, 0)
        from result in Expr(new Scope(t, AllVars(body), strings, bits, nullables, Native: native, Numerics: numerics))
        select new TvProgram(t, arithmetic, body, result, strings, bits, nullables);

    /// <summary>
    /// A program over one or two small positional records: it builds them, reads fields, copies with <c>with</c>, compares them and
    /// deconstructs them. The signature is the nullable one, so <c>n</c> and <c>m</c> feed <c>int?</c> fields. A small share of the
    /// records have a shape the analyzer must refuse.
    /// </summary>
    public static IGen<TvProgram> RecordProgram(TvArith arithmetic) =>
        from types in RecordTypes()
        let baseScope = new Scope(TvType.Int, ["x", "y"], false, false, true, types, [])
        from initArgs in ArgsListGen(types, baseScope)
        let initial = types.Select((t, i) => (TvStmt)new TvRecDecl($"q{i}", new TvRecNew(t, initArgs[i]))).ToImmutableArray()
        let recs = types.Select((t, i) => new TvRecVar(t, $"q{i}")).ToArray()
        from count in Gen.Int32().Between(2, 4)
        from body in Body(baseScope with { Recs = recs }, count, 0)
        let scope = baseScope with { Vars = AllVars(body), Recs = recs.Concat(body.OfType<TvRecDecl>().Select(d => new TvRecVar(d.Init.Type, d.Name))).ToArray() }
        from plainResult in Expr(scope)
        from recCond in RecordBoolLeaf(scope, Expr(scope))!
        from a in Expr(scope)
        from e in Expr(scope)
        from useCond in Gen.Boolean()
        let result = useCond ? new TvCond(recCond, a, e) : plainResult
        select new TvProgram(TvType.Int, arithmetic, initial.AddRange(body), result, false, false, true, types.ToImmutableArray());

    private static IGen<ImmutableArray<object>[]> ArgsListGen(TvRecord[] types, Scope scope)
    {
        var plain = Gen.Choose(
            (Gen.Element(scope.Vars).Select(v => (TvExpr)new TvVar(v)), 3),
            (Value(TvType.Int).Select(v => (TvExpr)new TvLit(v)), 2));
        var acc = Gen.Constant(Array.Empty<ImmutableArray<object>>());
        foreach (var t in types)
        {
            var prev = acc;
            acc = from a in prev from args in ArgsGen(t, plain, scope with { Recs = null }) select a.Append(args).ToArray();
        }

        return acc;
    }

    private static IGen<TvExpr> SmallExpr(Scope scope) =>
        Gen.Choose(
            (Leaf(scope), 4),
            (from op in Gen.Element(new[] { "+", "-", "*" })
             from l in Leaf(scope)
             from r in Leaf(scope)
             select (TvExpr)new TvBin(op, l, r), 1));

    private static string[] AllVars(ImmutableArray<TvStmt> body) =>
        new[] { "x", "y" }.Concat(body.OfType<TvDecl>().Select(d => d.Name)).Concat(body.OfType<TvNarrowStep>().Select(d => d.Name)).Concat(body.OfType<TvDeconstruct>().SelectMany(d => d.Names.Where(n => n is not null).Select(n => n!))).ToArray();

    private static IGen<ImmutableArray<TvStmt>> Body(Scope scope, int remaining, int nextLocal)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<TvStmt>.Empty);
        }

        var name = $"v{nextLocal}";
        var locals = scope.Vars.Where(v => v.StartsWith('v')).ToArray();

        var decl =
            from init in Expr(scope)
            from rest in Body(scope with { Vars = scope.Vars.Append(name).ToArray() }, remaining - 1, nextLocal + 1)
            select rest.Insert(0, new TvDecl(name, init));

        var ifReturn =
            from c in Bool(scope, Expr(scope), depth: 1)
            from v in Expr(scope)
            from rest in Body(scope, remaining - 1, nextLocal)
            select rest.Insert(0, new TvIfReturn(c, v));

        var narrowStep =
            from narrow in Gen.Element(scope.T == TvType.Int ? IntNarrow : LongNarrow)
            from init in Expr(scope)
            from op in Gen.Element(StepOps)
            from operand in Expr(scope)
            from count in Gen.Int32().Between(0, 9)
            from rest in Body(scope with { Vars = scope.Vars.Append(name).ToArray() }, remaining - 1, nextLocal + 1)
            select rest.Insert(0, new TvNarrowStep(name, narrow, init, op, operand, count));

        var choices = new List<(IGen<ImmutableArray<TvStmt>>, int)> { (decl, locals.Length == 0 ? 3 : 2), (ifReturn, 1) };
        if (locals.Length > 0)
        {
            var ifAssign =
                from target in Gen.Element(locals)
                from c in Bool(scope, Expr(scope), depth: 1)
                from a in Expr(scope)
                from e in Expr(scope)
                from rest in Body(scope, remaining - 1, nextLocal)
                select rest.Insert(0, new TvIfAssign(c, target, a, e));
            choices.Add((ifAssign, 2));
        }

        if (scope.Bits)
        {
            choices.Add((narrowStep, 3));
        }

        if (scope.Types is { Length: > 0 })
        {
            var rname = $"r{nextLocal}";
            var recDecl =
                from type in Gen.Element(scope.Types)
                from init in RecOf(scope, type, Expr(scope), 1, preferWith: true)
                from rest in Body(scope with { Recs = scope.Recs!.Append(new TvRecVar(type, rname)).ToArray() }, remaining - 1, nextLocal + 1)
                select rest.Insert(0, new TvRecDecl(rname, init));
            choices.Add((recDecl, 4));

            var decons = scope.Recs!.Where(r => r.Of.Fields.Length >= 2 && r.Of.Fields.Any(f => f.Type == "int")).ToArray();
            if (decons.Length > 0)
            {
                var deconstruct =
                    from src in Gen.Element(decons)
                    let names = src.Of.Fields.Select((f, i) => f.Type == "int" ? $"d{nextLocal}_{i}" : null).ToImmutableArray()
                    from rest in Body(scope with { Vars = scope.Vars.Concat(names.Where(n => n is not null).Select(n => n!)).ToArray() }, remaining - 1, nextLocal + 1)
                    select rest.Insert(0, new TvDeconstruct(src, names));
                choices.Add((deconstruct, 3));
            }
        }

        return Gen.Choose(choices.ToArray());
    }

    // ----- Records --------------------------------------------------------------------------------------------------

    private static readonly string[] FieldNames = ["A", "B", "C"];
    private static readonly string[] EqOps = ["==", "!=", "Equals"];

    private static IGen<TvRecord> RecordType(int index) =>
        from isStruct in Gen.Choose((Gen.Constant(false), 7), (Gen.Constant(true), 3))
        from shape in isStruct
            ? Gen.Constant(TvRecordShape.Plain)
            : Gen.Choose((Gen.Constant(TvRecordShape.Plain), 17), (Gen.Constant(TvRecordShape.Unsealed), 2), (Gen.Constant(TvRecordShape.CustomEquals), 2))
        from count in Gen.Int32().Between(1, 3)
        from types in Gen.Choose((Gen.Constant("int"), 5), (Gen.Constant("bool"), 2), (Gen.Constant("int?"), 3)).ListOf().WithCount(count)
        select new TvRecord($"R{index}", isStruct, shape, types.Select((t, i) => (FieldNames[i], t)).ToImmutableArray());

    /// <summary>One or two record types.</summary>
    private static IGen<TvRecord[]> RecordTypes() =>
        from n in Gen.Choose((Gen.Constant(1), 3), (Gen.Constant(2), 2))
        from first in RecordType(0)
        from second in RecordType(1)
        select n == 1 ? new[] { first } : new[] { first, second };

    private static IGen<object> ArgGen(string type, IGen<TvExpr> operand, Scope scope) =>
        type switch
        {
            "int" => operand.Select(e => (object)e),
            "bool" => Gen.Choose(
                (Gen.Constant((TvBool)new TvBoolVar("b")), 1),
                (from op in Gen.Element(CmpOps) from l in operand from r in operand select (TvBool)new TvCmp(op, l, r), 2)).Select(e => (object)e),
            _ => NExpr(operand, scope).Select(e => (object)e)
        };

    private static IGen<ImmutableArray<object>> ArgsGen(TvRecord rec, IGen<TvExpr> operand, Scope scope)
    {
        var acc = Gen.Constant(ImmutableArray<object>.Empty);
        foreach (var f in rec.Fields)
        {
            var prev = acc;
            acc = from a in prev from x in ArgGen(f.Type, operand, scope) select a.Add(x);
        }

        return acc;
    }

    /// <summary>A record of type <paramref name="rec"/>: a variable, <c>new</c>, or <c>with</c> on one of those.</summary>
    private static IGen<TvRec> RecOf(Scope scope, TvRecord rec, IGen<TvExpr> operandIgnored, int depth, bool preferWith = false)
    {
        // Arguments stay small: a record built from a deep expression makes a formula that costs memory and proves nothing more.
        var operand = SmallExpr(scope);
        var fresh = ArgsGen(rec, operand, scope).Select(args => (TvRec)new TvRecNew(rec, args));
        var vars = (scope.Recs ?? []).Where(r => r.Of == rec).Select(r => (TvRec)r).ToArray();
        var options = new List<(IGen<TvRec>, int)> { (fresh, 1) };
        if (vars.Length > 0)
        {
            options.Add((Gen.Element(vars), preferWith ? 1 : 4));
        }

        if (depth > 0)
        {
            var with =
                from src in RecOf(scope, rec, operand, depth - 1, false)
                from mask in Gen.Int32().Between(1, (1 << rec.Fields.Length) - 1)
                from args in ArgsGen(rec, operand, scope)
                select (TvRec)new TvRecWith(
                    rec,
                    src,
                    rec.Fields.Select((f, i) => (f.Name, args[i])).Where((_, i) => (mask & (1 << i)) != 0).ToImmutableArray());
            options.Add((with, preferWith ? 8 : 3));
        }

        return Gen.Choose(options.ToArray());
    }

    private static IEnumerable<(TvRecVar Var, (string Name, string Type) Field)> FieldsOf(Scope scope, string type) =>
        (scope.Recs ?? []).SelectMany(r => r.Of.Fields.Where(f => f.Type == type).Select(f => (r, f)));

    /// <summary>The record-valued leaves of a boolean: a bool field, and equality of two records of one type.</summary>
    private static IGen<TvBool>? RecordBoolLeaf(Scope scope, IGen<TvExpr> operand)
    {
        if (scope.Recs is not { Length: > 0 })
        {
            return null;
        }

        var equality =
            from left in Gen.Element(scope.Recs)
            from op in Gen.Element(EqOps)
            from l in RecOf(scope, left.Of, operand, 1)
            from r in RecOf(scope, left.Of, operand, 0)
            select (TvBool)new TvRecEq(op, l, r);
        var fields = FieldsOf(scope, "bool").ToArray();
        return fields.Length == 0
            ? equality
            : Gen.Choose((equality, 5), (Gen.Element(fields).Select(f => (TvBool)new TvFieldBool(f.Var, f.Field.Name)), 2));
    }

    private static IGen<TvExpr> Expr(Scope scope) =>
        Gen.Recursive(
            Leaf(scope),
            smaller =>
            {
                var plain = Gen.Choose(
                    (from op in Gen.Element(ArithOps)
                     from l in smaller
                     from r in smaller
                     select (TvExpr)new TvBin(op, l, r), 6),
                    (smaller.Select(e => (TvExpr)new TvNeg(e)), 1),
                    (from c in Bool(scope, smaller, depth: 1)
                     from a in smaller
                     from e in smaller
                     select (TvExpr)new TvCond(c, a, e), 1),
                    (from name in Gen.Element(MinMax)
                     from a in smaller
                     from e in smaller
                     select (TvExpr)new TvMath(name, a, e), 1),
                    (smaller.Select(e => (TvExpr)new TvMath("Abs", e, null)), 1),
                    (from a in smaller
                     from e in smaller
                     from remainder in Gen.Element(new[] { false, true })
                     select (TvExpr)new TvDivRem(a, e, remainder), 1));
                if (scope.Nullables)
                {
                    var nullable = Gen.Choose(
                        (from n in NExpr(smaller, scope)
                         from e in smaller
                         select (TvExpr)new TvCoalesce(n, e), 4),
                        (from how in Gen.Element(Unwraps)
                         from n in NExpr(smaller, scope)
                         select (TvExpr)new TvNUnwrap(how, n), 4),
                        (from v in Gen.Element(NVars)
                         from how in Gen.Element(Unwraps)
                         from e in smaller
                         select (TvExpr)new TvCond(new TvNPred("HasValue", new TvNVar(v), null), new TvNUnwrap(how, new TvNVar(v)), e), 2));
                    return Gen.Choose((plain, 4), (nullable, 6));
                }

                var numerics = scope.Numerics ? NumericOps(scope, smaller) : null;
                if (!scope.Bits)
                {
                    return numerics is null ? plain : Gen.Choose((plain, 5), (numerics, 7));
                }

                var bits = Gen.Choose(
                    (from op in Gen.Element(BitOps)
                     from l in smaller
                     from r in smaller
                     select (TvExpr)new TvBin(op, l, r), 3),
                    (from op in Gen.Element(ShiftOps)
                     from l in smaller
                     from c in smaller
                     select (TvExpr)new TvShift(op, l, c), 3),
                    (smaller.Select(e => (TvExpr)new TvBitNot(e)), 2),
                    (from narrow in Gen.Element(scope.T == TvType.Int ? IntNarrow : LongNarrow)
                     from e in smaller
                     select (TvExpr)new TvCast(narrow, e), 3));
                return numerics is null ? Gen.Choose((plain, 6), (bits, 5)) : Gen.Choose((plain, 4), (bits, 3), (numerics, 7));
            },
            maxDepth: 3);

    private static readonly string[] UnaryBitUtilities =
        ["PopCount", "LeadingZeroCount", "TrailingZeroCount", "Log2", "IsPow2", "IsEvenInteger", "IsOddInteger", "BoPopCount", "BoLeadingZeroCount",
         "BoTrailingZeroCount", "BoLog2", "BoRoundUp", "BoIsPow2"];

    private static readonly string[] BinaryBitUtilities = ["RotateLeft", "RotateRight", "CopySign", "BoRotateLeft", "BoRotateRight"];

    /// <summary>The bit utilities of #199 (<see cref="TvBitOp"/>): <c>BigMul</c> is left out for <c>nint</c>, which has no such overload in every runtime.</summary>
    private static IGen<TvExpr> NumericOps(Scope scope, IGen<TvExpr> smaller)
    {
        var unary = from name in Gen.Element(UnaryBitUtilities) from a in smaller select (TvExpr)new TvBitOp(name, a, null);
        // A rotate of two constants is refused (dotnet/runtime#135814), so the rotated value always depends on a variable: x ^ value.
        var binary = from name in Gen.Element(BinaryBitUtilities)
                     from a in smaller
                     from b in smaller
                     select (TvExpr)new TvBitOp(name, name.EndsWith("RotateLeft", StringComparison.Ordinal) || name.EndsWith("RotateRight", StringComparison.Ordinal) ? new TvBin("^", new TvVar("x"), a) : a, b);
        if (scope.Native)
        {
            return Gen.Choose((unary, 5), (binary, 5));
        }

        var bigMul = from name in Gen.Element(new[] { "BigMulLow", "BigMulHigh" }) from a in smaller from b in smaller select (TvExpr)new TvBitOp(name, a, b);
        return Gen.Choose((unary, 5), (binary, 5), (bigMul, 2));
    }

    private static readonly string[] Unwraps = ["Value", "Cast", "GetValueOrDefault"];
    private static readonly string[] NVars = ["n", "m"];
    private static readonly string[] NArith = ["+", "-", "*"];
    private static readonly string[] NCmp = ["<", "<=", ">", "==", "!="];

    /// <summary>An <c>int?</c> expression of depth at most 2 over <c>n</c>, <c>m</c>, <c>null</c> and the given ints.</summary>
    private static IGen<TvNExpr> NExpr(IGen<TvExpr> ints, Scope scope)
    {
        var leaves = new List<(IGen<TvNExpr>, int)>
        {
            (Gen.Element(NVars).Select(v => (TvNExpr)new TvNVar(v)), 5),
            (Gen.Constant((TvNExpr)new TvNNull()), 1),
            (ints.Select(e => (TvNExpr)new TvNFrom(e)), 1)
        };
        var fields = FieldsOf(scope, "int?").ToArray();
        if (fields.Length > 0)
        {
            leaves.Add((Gen.Element(fields).Select(f => (TvNExpr)new TvFieldN(f.Var, f.Field.Name)), 5));
        }

        // Lifted arithmetic is refused by the analyzer today (VER101); record programs leave it out so that a refusal there
        // is not mistaken for a refusal of a record.
        var arithmetic = scope.Types is null;
        return Gen.Recursive(
            Gen.Choose(leaves.ToArray()),
            smaller => arithmetic
                ? Gen.Choose(
                    (from op in Gen.Element(NArith)
                     from l in smaller
                     from r in smaller
                     select (TvNExpr)new TvNBin(op, l, r), 1),
                    (from l in smaller
                     from r in smaller
                     select (TvNExpr)new TvNCoalesce(l, r), 3))
                : from l in smaller
                  from r in smaller
                  select (TvNExpr)new TvNCoalesce(l, r),
            maxDepth: 2);
    }

    private static IGen<TvExpr> Leaf(Scope scope)
    {
        var variable = Gen.Element(scope.Vars).Select(v => (TvExpr)new TvVar(v));
        var literal = Value(scope.T).Select(v => (TvExpr)new TvLit(v));
        var intFields = FieldsOf(scope, "int").ToArray();
        if (intFields.Length > 0)
        {
            return Gen.Choose((variable, 3), (literal, 1), (Gen.Element(intFields).Select(f => (TvExpr)new TvFieldInt(f.Var, f.Field.Name)), 4));
        }

        return scope.Strings
            ? Gen.Choose((variable, 3), (literal, 1), (Str().Select(s => (TvExpr)new TvLength(s)), 2))
            : Gen.Choose((variable, 3), (literal, 1));
    }

    private static IGen<TvStr> Str() =>
        Gen.Recursive(
            Gen.Choose(
                (Gen.Element(new[] { "s", "t" }).Select(n => (TvStr)new TvStrVar(n)), 2),
                (Gen.Element(Words).Select(w => (TvStr)new TvStrLit(w)), 1)),
            smaller =>
                from l in smaller
                from r in smaller
                select (TvStr)new TvConcat(l, r),
            maxDepth: 2);

    private static IGen<TvBool> Bool(Scope scope, IGen<TvExpr> operand, int depth)
    {
        var cmp =
            from op in Gen.Element(CmpOps)
            from l in operand
            from r in operand
            select (TvBool)new TvCmp(op, l, r);
        var equals = Gen.Choose(
            (from l in operand
             from r in operand
             select (TvBool)new TvEquals(l, r), 2),
            (from narrow in Gen.Element(scope.T == TvType.Int ? IntNarrow : LongNarrow)
             from l in operand
             from r in operand
             select (TvBool)new TvNarrowEquals(narrow, l, r), 3));
        var boolVar = Gen.Constant((TvBool)new TvBoolVar("b"));
        var nullableLeaf = Gen.Choose(
            (from n in NExpr(operand, scope)
             select (TvBool)new TvNPred("HasValue", n, null), 2),
            (from op in Gen.Element(NCmp)
             from l in NExpr(operand, scope)
             from r in NExpr(operand, scope)
             select (TvBool)new TvNPred(op, l, r), 4),
            (from op in Gen.Element(new[] { "==", "!=" })
             from l in NExpr(operand, scope)
             select (TvBool)new TvNPred(op, l, null), 2));
        var recLeaf = RecordBoolLeaf(scope, operand);
        var leaf = scope.Nullables
            ? recLeaf is null
                ? Gen.Choose((cmp, 2), (boolVar, 1), (nullableLeaf, 5), (equals, 1))
                : Gen.Choose((cmp, 2), (boolVar, 1), (nullableLeaf, 3), (recLeaf, 6), (equals, 1))
            : scope.Strings
            ? Gen.Choose(
                (cmp, 3),
                (equals, 1),
                (boolVar, 1),
                (from op in Gen.Element(StrPreds)
                 from l in Str()
                 from r in Str()
                 select (TvBool)new TvStrPred(op, l, r), 3))
            : Gen.Choose((cmp, 3), (equals, 1), (boolVar, 1));
        if (depth == 0)
        {
            return leaf;
        }

        var inner = Bool(scope, operand, depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (inner.Select(c => (TvBool)new TvNot(c)), 1),
            (from op in Gen.Element(LogicOps)
             from l in inner
             from r in inner
             select (TvBool)new TvLogic(op, l, r), 2));
    }
}
