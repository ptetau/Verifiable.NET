using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

// Differential translation validation across an assembly boundary (#229). A generated library (TvLib) is compiled with
// ContractMetadataGenerator, exactly as a NuGet package would be; a generated caller references it. The CLR runs the caller
// against that same library image, and the analyzer verifies the caller with the inputs pinned, seeing the library only
// through its exported metadata. The two must agree.

/// <summary>What a cross-assembly program exercises.</summary>
public enum TvXFlavor
{
    /// <summary>Exported static methods with preconditions and postconditions, and sometimes a generic one.</summary>
    Plain,

    /// <summary>A library record with an <c>[Invariant]</c>, a method that takes it and a factory that returns it.</summary>
    Records,

    /// <summary>A precondition that uses a private helper: every call must be refused (VER006 or VER101).</summary>
    UnexportedPrecondition,

    /// <summary>A record invariant that uses a private helper: every construction in the caller must be refused.</summary>
    UnexportedInvariant
}

/// <summary>The kind of an exported library method.</summary>
public enum TvXMethodKind
{
    /// <summary><c>static T F0(T a, T b)</c>.</summary>
    Plain,

    /// <summary><c>static T G0&lt;U&gt;(U tag, T a, T b)</c>: a generic method, exported through a generic stub (#222).</summary>
    Generic,

    /// <summary><c>static T P0(R p)</c>: takes the library record; its contracts read <c>p.A</c> and <c>p.B</c>.</summary>
    Record,

    /// <summary><c>static R Mk(T a, T b)</c>: requires the invariant of its arguments and ensures the fields it sets.</summary>
    Maker,

    /// <summary><c>static T U0(T a, T b)</c> whose precondition uses a private helper, so it is not exported.</summary>
    Unexported
}

/// <summary>The shape of an exported postcondition. The body returns <c>E</c>, so each shape is true by construction.</summary>
public enum TvXPost
{
    /// <summary><c>r == E</c>: the caller knows the result exactly.</summary>
    Exact,

    /// <summary><c>r &lt;= E</c>.</summary>
    AtMost,

    /// <summary><c>r &gt;= E</c>.</summary>
    AtLeast,

    /// <summary>No postcondition.</summary>
    None
}

/// <summary>Rendering switch: the exec copy of the caller routes each library call through a wrapper that watches its contract.</summary>
internal static class TvXRender
{
    [ThreadStatic]
    public static bool Exec;
}

/// <summary>
/// An exported library method. <c>Pre</c> and <c>Body</c> are written over <c>a</c>, <c>b</c> (or <c>p.A</c>, <c>p.B</c> for a record method).
/// <c>Bound</c> adds <c>-100 &lt;= v &lt;= 100</c> for both: with the bodies the generator writes (depth two, literals of at most 9, divisors
/// that are literals other than 0 and -1), nothing then overflows or throws, so the contracts hold in the default and checked modes; an
/// unchecked library may drop the bound, since its postcondition wraps as its body does.
/// </summary>
public sealed record TvXMethod(string Name, TvXMethodKind Kind, TvBool? Pre, bool Bound, TvExpr Body, TvXPost Post)
{
    public string[] Vars => Kind == TvXMethodKind.Record ? ["p.A", "p.B"] : ["a", "b"];

    /// <summary>The whole precondition the library states (bound and generated part), or null for none.</summary>
    public TvBool? FullPre(TvType t)
    {
        TvBool? bound = Bound ? TvXSyntax.BoundOf(Vars) : null;
        return (bound, Pre) switch
        {
            (null, null) => null,
            (null, _) => Pre,
            (_, null) => bound,
            _ => new TvLogic("&&", bound!, Pre!),
        };
    }

    public string PostText(TvType t) => Post switch
    {
        TvXPost.Exact => $"r == {Body.Render(t)}",
        TvXPost.AtMost => $"r <= {Body.Render(t)}",
        TvXPost.AtLeast => $"r >= {Body.Render(t)}",
        _ => "true",
    };

    public string Params(TvType t)
    {
        var ty = TvSyntax.TypeName(t);
        return Kind switch
        {
            TvXMethodKind.Generic => $"U tag, {ty} a, {ty} b",
            TvXMethodKind.Record => "R p",
            _ => $"{ty} a, {ty} b",
        };
    }

    public string TypeParams => Kind == TvXMethodKind.Generic ? "<U>" : "";
}

/// <summary>A record of the library, <c>R(T A, T B)</c>, a sealed record class or a readonly record struct, with an optional <c>[Invariant]</c> over <c>A</c> and <c>B</c>.</summary>
public sealed record TvXRecordType(bool IsStruct, TvBool? Invariant, bool InvariantExported);

/// <summary>A generated pair of assemblies and the caller's method.</summary>
public sealed record TvXProgram(
    TvXFlavor Flavor, TvType Type, TvArith CallerArithmetic, TvArith LibraryArithmetic,
    ImmutableArray<TvXMethod> Methods, TvXRecordType? Record, ImmutableArray<TvStmt> Body, TvExpr Result)
{
    /// <summary>An ordinary program carrying the same type and caller mode, used to box inputs, pin them and write the signature.</summary>
    public TvProgram Shell => new(Type, CallerArithmetic, ImmutableArray<TvStmt>.Empty, new TvLit(0));

    public bool ExpectsRefusal => Flavor is TvXFlavor.UnexportedPrecondition or TvXFlavor.UnexportedInvariant;

    public string RenderBody(string indent)
    {
        var sb = new StringBuilder();
        foreach (var s in Body)
        {
            sb.Append(indent).AppendLine(s.Render(Type));
        }

        sb.Append(indent).Append("return ").Append(Result.Render(Type)).AppendLine(";");
        return sb.ToString();
    }

    public bool Equals(TvXProgram? other) =>
        other is not null && Flavor == other.Flavor && Type == other.Type && CallerArithmetic == other.CallerArithmetic &&
        LibraryArithmetic == other.LibraryArithmetic && Record == other.Record && Methods.SequenceEqual(other.Methods) &&
        Body.SequenceEqual(other.Body) && Result == other.Result;

    public override int GetHashCode() => HashCode.Combine(Flavor, Type, CallerArithmetic, LibraryArithmetic, Body.Length, Result);

    public override string ToString()
    {
        var saved = TvXRender.Exec;
        TvXRender.Exec = false;
        try
        {
            return $"{Flavor} lib[{LibraryArithmetic}] {TvXSyntax.ApiMembers(this).Replace(Environment.NewLine, " ")} caller[{CallerArithmetic}] " +
                   $"{Shell.Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
        }
        finally
        {
            TvXRender.Exec = saved;
        }
    }
}

// ----- Caller-side nodes ------------------------------------------------------------------------------------------

/// <summary>A call of an exported method of two integers: <c>TvLib.Api.F0(e1, e2)</c>, or <c>TvLib.Api.G0(tag, e1, e2)</c> for a generic one.</summary>
public sealed record TvXCall(TvXMethod Method, TvExpr A, TvExpr B, string? Tag = null) : TvExpr
{
    public override string Render(TvType t)
    {
        var target = TvXRender.Exec ? $"W.X_{Method.Name}" : $"TvLib.Api.{Method.Name}";
        var tag = Tag is null ? "" : Tag + ", ";
        return $"{target}({tag}{A.Render(t)}, {B.Render(t)})";
    }
}

/// <summary>A record-valued expression of the caller.</summary>
public abstract record TvXRec
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Int);
}

public sealed record TvXRecVar(string Name) : TvXRec
{
    public override string Render(TvType t) => Name;
}

/// <summary><c>new TvLib.R(a, b)</c>: built in the caller; its invariant is checked only where it is handed on.</summary>
public sealed record TvXRecNew(TvExpr A, TvExpr B) : TvXRec
{
    public override string Render(TvType t) => $"new TvLib.R({A.Render(t)}, {B.Render(t)})";
}

/// <summary><c>TvLib.Api.Mk(a, b)</c>: built by the library, which requires the invariant of its arguments.</summary>
public sealed record TvXRecMk(TvXMethod Maker, TvExpr A, TvExpr B) : TvXRec
{
    public override string Render(TvType t) => $"{(TvXRender.Exec ? "W.X_Mk" : "TvLib.Api.Mk")}({A.Render(t)}, {B.Render(t)})";
}

/// <summary><c>(src with { A = v })</c>.</summary>
public sealed record TvXRecWith(TvXRec Source, string Field, TvExpr Value) : TvXRec
{
    public override string Render(TvType t) => $"({Source.Render(t)} with {{ {Field} = {Value.Render(t)} }})";
}

/// <summary><c>TvLib.Api.P0(rec)</c>: hands the record on, so its invariant is checked at the call.</summary>
public sealed record TvXRecCall(TvXMethod Method, TvXRec Arg) : TvExpr
{
    public override string Render(TvType t) => $"{(TvXRender.Exec ? "W.X_" : "TvLib.Api.")}{Method.Name}({Arg.Render(t)})";
}

/// <summary><c>rec.A</c>.</summary>
public sealed record TvXField(TvXRec Rec, string Field) : TvExpr
{
    public override string Render(TvType t) => $"{Rec.Render(t)}.{Field}";
}

/// <summary><c>(r1 == r2)</c> or <c>(r1 != r2)</c>: compiler-written record equality of the library's record.</summary>
public sealed record TvXRecEq(string Op, TvXRec Left, TvXRec Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>TvLib.R r0 = e;</c></summary>
public sealed record TvXRecDecl(string Name, TvXRec Init) : TvStmt
{
    public override string Render(TvType t) => $"TvLib.R {Name} = {Init.Render(t)};";
}

// ----- Rendering of the library and the wrappers ------------------------------------------------------------------

internal static class TvXSyntax
{
    public const int BoundLimit = 100;

    public static TvBool BoundOf(string[] vars) =>
        vars.Select(v => (TvBool)new TvLogic("&&", new TvCmp(">=", new TvVar(v), new TvLit(-BoundLimit)), new TvCmp("<=", new TvVar(v), new TvLit(BoundLimit))))
            .Aggregate((l, r) => new TvLogic("&&", l, r));

    /// <summary>Renames the variables of an expression (an invariant over A, B read as a precondition over a, b).</summary>
    public static TvBool Subst(TvBool e, IReadOnlyDictionary<string, string> map) => e switch
    {
        TvCmp c => new TvCmp(c.Op, Subst(c.Left, map), Subst(c.Right, map)),
        TvLogic l => new TvLogic(l.Op, Subst(l.Left, map), Subst(l.Right, map)),
        TvNot n => new TvNot(Subst(n.Operand, map)),
        _ => throw new InvalidOperationException(e.GetType().Name),
    };

    public static TvExpr Subst(TvExpr e, IReadOnlyDictionary<string, string> map) => e switch
    {
        TvVar v => new TvVar(map.TryGetValue(v.Name, out var n) ? n : v.Name),
        TvLit => e,
        TvBin b => new TvBin(b.Op, Subst(b.Left, map), Subst(b.Right, map)),
        TvCond c => new TvCond(Subst(c.Condition, map), Subst(c.Then, map), Subst(c.Else, map)),
        _ => throw new InvalidOperationException(e.GetType().Name),
    };

    public static string ModeAttribute(TvArith a) => a switch
    {
        TvArith.Checked => "[CheckedArithmetic]",
        TvArith.Unchecked => "[UncheckedArithmetic]",
        _ => "",
    };

    public static string RecordDecl(TvXProgram p)
    {
        if (p.Record is not { } r)
        {
            return "";
        }

        var ty = TvSyntax.TypeName(p.Type);
        var head = r.IsStruct ? $"public readonly record struct R({ty} A, {ty} B)" : $"public sealed record R({ty} A, {ty} B)";
        if (r.Invariant is null)
        {
            return $"[Verifiable] {head};";
        }

        return r.InvariantExported
            ? $"[Verifiable] {head} {{ [Invariant(\"inv R\")] public bool Ok => {r.Invariant.Render(p.Type)}; }}"
            : $"[Verifiable] {head} {{ [Invariant(\"inv R\")] public bool Ok => Holds(A, B); private static bool Holds({ty} A, {ty} B) => {r.Invariant.Render(p.Type)}; }}";
    }

    /// <summary>The members of <c>TvLib.Api</c>.</summary>
    public static string ApiMembers(TvXProgram p)
    {
        var t = p.Type;
        var ty = TvSyntax.TypeName(t);
        var sb = new StringBuilder();
        foreach (var m in p.Methods)
        {
            var ret = m.Kind == TvXMethodKind.Maker ? "R" : ty;
            sb.Append($"    public static {ret} {m.Name}{m.TypeParams}({m.Params(t)}) {{ ");
            if (m.Kind == TvXMethodKind.Unexported)
            {
                sb.Append($"Spec.Requires(Ok{m.Name}(a, b), \"pre {m.Name}\"); ");
            }
            else if (m.FullPre(t) is { } pre)
            {
                sb.Append($"Spec.Requires({pre.Render(t)}, \"pre {m.Name}\"); ");
            }

            if (m.Kind == TvXMethodKind.Maker)
            {
                sb.Append($"Spec.Ensures<R>(r => r.A == a && r.B == b, \"post {m.Name}\"); return new R(a, b); }}");
            }
            else
            {
                if (m.Post != TvXPost.None)
                {
                    sb.Append($"Spec.Ensures<{ty}>(r => {m.PostText(t)}, \"post {m.Name}\"); ");
                }

                sb.Append($"return {m.Body.Render(t)}; }}");
            }

            sb.AppendLine();
            if (m.Kind == TvXMethodKind.Unexported)
            {
                sb.AppendLine($"    private static bool Ok{m.Name}({ty} a, {ty} b) => {(m.Pre ?? new TvCmp("==", new TvVar("a"), new TvVar("a"))).Render(t)};");
            }
        }

        return sb.ToString();
    }

    public static string Library(TvXProgram p) =>
        "using System;" + Environment.NewLine +
        "using Verifiable.Contracts;" + Environment.NewLine +
        "namespace TvLib;" + Environment.NewLine +
        RecordDecl(p) + Environment.NewLine +
        "[Verifiable]" + Environment.NewLine +
        ModeAttribute(p.LibraryArithmetic) + Environment.NewLine +
        "public static class Api" + Environment.NewLine +
        "{" + Environment.NewLine +
        ApiMembers(p) +
        "}" + Environment.NewLine;

    /// <summary>
    /// The wrappers the exec copy of the caller calls instead of the library. Each one evaluates, on the arguments it is handed, what the
    /// analyzer must check at that call (the callee's precondition, and the invariant of a record handed on) and records the first call
    /// that broke one; then it calls the real library and checks that the library's postcondition held (it holds by construction, so a
    /// failure is a bug of this generator, not of the analyzer). The checks only compare, so they mean the same in every mode.
    /// </summary>
    public static string Wrappers(TvXProgram p)
    {
        var t = p.Type;
        var ty = TvSyntax.TypeName(t);
        var sb = new StringBuilder();
        sb.AppendLine("public static class W");
        sb.AppendLine("{");
        sb.AppendLine("    public static string? First;");
        sb.AppendLine("    public static bool LibraryWrong;");
        sb.AppendLine("    static void Broke(string kinds) { if (First is null && kinds.Length > 0) First = kinds; }");
        var postMode = p.LibraryArithmetic == TvArith.Unchecked ? "unchecked" : "checked";
        foreach (var m in p.Methods)
        {
            var ret = m.Kind == TvXMethodKind.Maker ? "TvLib.R" : ty;
            var args = m.Kind switch
            {
                TvXMethodKind.Generic => "tag, a, b",
                TvXMethodKind.Record => "p",
                _ => "a, b",
            };
            var parameters = m.Params(t).Replace("R p", "TvLib.R p");
            sb.AppendLine($"    public static {ret} X_{m.Name}{m.TypeParams}({parameters})");
            sb.AppendLine("    {");
            sb.AppendLine("        var kinds = \"\";");
            if (m.Kind == TvXMethodKind.Record && p.Record?.Invariant is { } inv)
            {
                var onP = Subst(inv, new Dictionary<string, string> { ["A"] = "p.A", ["B"] = "p.B" });
                sb.AppendLine($"        if (!({onP.Render(t)})) kinds += \"TypeInvariant({m.Name});\";");
            }

            if (m.Kind != TvXMethodKind.Unexported && m.FullPre(t) is { } pre)
            {
                sb.AppendLine($"        if (!({pre.Render(t)})) kinds += \"Precondition({m.Name});\";");
            }

            sb.AppendLine("        var met = First is null && kinds.Length == 0;");
            sb.AppendLine("        Broke(kinds);");
            sb.AppendLine($"        var r = TvLib.Api.{m.Name}({args});");
            if (m.Kind == TvXMethodKind.Maker)
            {
                sb.AppendLine("        if (met && !(r.A == a && r.B == b)) LibraryWrong = true;");
            }
            else if (m.Post != TvXPost.None)
            {
                sb.AppendLine($"        if (met) {{ try {{ if (!{postMode}({m.PostText(t)})) LibraryWrong = true; }} catch (OverflowException) {{ LibraryWrong = true; }} catch (DivideByZeroException) {{ LibraryWrong = true; }} }}");
            }

            sb.AppendLine("        return r;");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }
}

// ----- Generators ---------------------------------------------------------------------------------------------------

/// <summary>GalaxyCheck generators of cross-assembly programs (#229).</summary>
internal static class TvXGenerators
{
    private static readonly string[] CallerOps = ["+", "-", "*", "/", "%"];
    private static readonly string[] CmpOps = ["<", "<=", ">", ">=", "==", "!="];
    private static readonly long[] LibraryDivisors = [2, 3, 5, -2, -3, 7];

    // ----- Inputs ---------------------------------------------------------------------------------------------------

    /// <summary>Mostly small values, so that the libraries' preconditions are met as often as broken, plus the bound and the type's edges.</summary>
    public static IGen<IReadOnlyList<TvInput>> Inputs(TvType t, int count)
    {
        long min = t == TvType.Int ? int.MinValue : long.MinValue;
        long max = t == TvType.Int ? int.MaxValue : long.MaxValue;
        var value = Gen.Choose(
            (Gen.Int64().Between(-8, 12), 8),
            (Gen.Element(new[] { -101L, -100L, 99L, 100L, 101L, 250L }), 2),
            (Gen.Element(new[] { min, min + 1, max - 1, max }), 1),
            (Gen.Element(t == TvType.Int ? new[] { 46341L, -46341L, 65536L, 1L << 30, -(1L << 30) } : new[] { 3037000500L, -3037000500L, 1L << 32, 1L << 62 }), 2));
        var one =
            from x in value
            from y in value
            from b in Gen.Boolean()
            select new TvInput(x, y, b);
        return one.ListOf().WithCount(count).Select(l => (IReadOnlyList<TvInput>)l.ToList());
    }

    // ----- Library --------------------------------------------------------------------------------------------------

    private static IGen<TvExpr> SmallLit() => Gen.Int64().Between(-5, 9).Select(v => (TvExpr)new TvLit(v));

    /// <summary>An atom of a contract: a comparison of a variable with a small literal or with the other variable. It only compares, so it means the same in every mode.</summary>
    /// <remarks>
    /// In an <c>[UncheckedArithmetic]</c> library an atom may also compare a sum, difference or product, which wraps there (and the caller must
    /// read it so, #149); elsewhere atoms only compare, so they cannot overflow and mean the same in every mode.
    /// </remarks>
    private static IGen<TvBool> Atom(string[] vars, bool wraps = false)
    {
        var compare =
            from op in Gen.Element(CmpOps)
            from l in Gen.Element(vars)
            from rightVar in Gen.Choose((Gen.Constant(false), 3), (Gen.Constant(true), 2))
            from r in rightVar ? Gen.Element(vars).Select(v => (TvExpr)new TvVar(v)) : SmallLit()
            select (TvBool)new TvCmp(op, new TvVar(l), r);
        if (!wraps)
        {
            return compare;
        }

        var arithmetic =
            from op in Gen.Element(CmpOps)
            from aop in Gen.Element(new[] { "+", "-", "*" })
            from l in Gen.Element(vars)
            from r in Gen.Element(vars)
            from k in SmallLit()
            select (TvBool)new TvCmp(op, new TvBin(aop, new TvVar(l), new TvVar(r)), k);
        return Gen.Choose((compare, 3), (arithmetic, 2));
    }

    private static IGen<TvBool> Predicate(string[] vars, bool wraps = false) =>
        Gen.Choose(
            (Atom(vars, wraps), 3),
            (from op in Gen.Choose((Gen.Constant("&&"), 1), (Gen.Constant("||"), 2))
             from l in Atom(vars, wraps)
             from r in Atom(vars, wraps)
             select (TvBool)new TvLogic(op, l, r), 4),
            (Atom(vars, wraps).Select(a => (TvBool)new TvNot(a)), 1));

    /// <summary>A library body over the variables: <c>+ - *</c>, division and remainder by a literal other than 0 and -1, and the ternary operator.</summary>
    private static IGen<TvExpr> LibExpr(string[] vars, int depth, bool wraps)
    {
        var leaf = Gen.Choose((Gen.Element(vars).Select(v => (TvExpr)new TvVar(v)), 3), (SmallLit(), 1));
        if (depth == 0)
        {
            return leaf;
        }

        var arith =
            from op in Gen.Element(new[] { "+", "-", "*" })
            from l in LibExpr(vars, depth - 1, wraps)
            from r in LibExpr(vars, depth - 1, wraps)
            select (TvExpr)new TvBin(op, l is TvLit && r is TvLit ? new TvVar(vars[0]) : l, r);
        var div =
            from op in Gen.Element(new[] { "/", "%" })
            from l in LibExpr(vars, depth - 1, wraps)
            from d in Gen.Element(LibraryDivisors)
            select (TvExpr)new TvBin(op, l is TvLit ? new TvVar(vars[0]) : l, new TvLit(d));
        var cond =
            from c in Atom(vars, wraps)
            from a in LibExpr(vars, depth - 1, wraps)
            from e in LibExpr(vars, depth - 1, wraps)
            select (TvExpr)new TvCond(c, a, e);
        return Gen.Choose((leaf, 1), (arith, 5), (div, 2), (cond, 2));
    }

    private static IGen<TvXMethod> Method(string name, TvXMethodKind kind, TvArith libMode)
    {
        var vars = kind == TvXMethodKind.Record ? new[] { "p.A", "p.B" } : new[] { "a", "b" };
        var wraps = libMode == TvArith.Unchecked;
        return from hasPre in Gen.Choose((Gen.Constant(true), 1), (Gen.Constant(false), 1))
               from pre in Predicate(vars, wraps)
               from looseBound in Gen.Choose((Gen.Constant(true), 1), (Gen.Constant(false), 2))
               from body in LibExpr(vars, 2, wraps)
               from post in Gen.Choose(
                   (Gen.Constant(TvXPost.Exact), 6), (Gen.Constant(TvXPost.AtMost), 1), (Gen.Constant(TvXPost.AtLeast), 1), (Gen.Constant(TvXPost.None), 1))
               select new TvXMethod(
                   name, kind, hasPre || kind == TvXMethodKind.Unexported ? pre : null,
                   kind != TvXMethodKind.Unexported && (libMode != TvArith.Unchecked || looseBound), body,
                   kind == TvXMethodKind.Unexported ? TvXPost.None : post);
    }

    // ----- Caller ---------------------------------------------------------------------------------------------------

    private sealed record Scope(TvType T, string[] Vars, ImmutableArray<TvXMethod> Calls, string[] RecVars, TvXMethod? RecordMethod, TvXMethod? Maker, bool Records);

    private static IGen<TvExpr> Lit(TvType t)
    {
        long min = t == TvType.Int ? int.MinValue : long.MinValue;
        long max = t == TvType.Int ? int.MaxValue : long.MaxValue;
        return Gen.Choose(
            (Gen.Int64().Between(-5, 9), 8),
            (Gen.Element(new[] { min, max, -1L, 0L, 1L, 100L, -100L }), 1)).Select(v => (TvExpr)new TvLit(v));
    }

    private static TvExpr Fix(string op, TvExpr l, TvExpr r, string anyVar)
    {
        // Two literals fold at compile time (and may not compile), so one side is a variable; a literal zero divisor does not compile.
        if (l is TvLit && r is TvLit) l = new TvVar(anyVar);
        if (op is "/" or "%" && r is TvLit { Value: 0 }) r = new TvLit(1);
        return new TvBin(op, l, r);
    }

    private static IGen<TvExpr> CallOf(Scope s, int depth) =>
        from m in Gen.Element(s.Calls.ToArray())
        from a in Expr(s, Math.Max(depth - 1, 0))
        from b in Expr(s, Math.Max(depth - 1, 0))
        from tag in Gen.Element(new[] { "\"g\"", "b", "x", "TvLib.Api.Mk" })
        select (TvExpr)new TvXCall(m, a, b, m.Kind == TvXMethodKind.Generic ? GenericTag(tag, s) : null);

    // The type argument of a generic call: a string, a bool, the integer type, or (where the program has one) the library's record.
    private static string GenericTag(string tag, Scope s) =>
        tag == "TvLib.Api.Mk" ? (s.Records ? "default(TvLib.R)" : "\"g\"") : tag;

    private static IGen<TvExpr> Expr(Scope s, int depth)
    {
        var leaf = Gen.Choose((Gen.Element(s.Vars).Select(v => (TvExpr)new TvVar(v)), 4), (Lit(s.T), 2));
        if (depth == 0)
        {
            return leaf;
        }

        var alternatives = new List<(IGen<TvExpr>, int)>
        {
            (leaf, 2),
            (from op in Gen.Element(CallerOps) from l in Expr(s, depth - 1) from r in Expr(s, depth - 1) select Fix(op, l, r, s.Vars[0]), 4),
            (from c in Bool(s, depth - 1) from a in Expr(s, depth - 1) from e in Expr(s, depth - 1) select (TvExpr)new TvCond(c, a, e), 1),
        };
        if (s.Calls.Length > 0)
        {
            alternatives.Add((CallOf(s, depth), 3));
        }

        if (s.Records)
        {
            alternatives.Add((
                from r in Rec(s, depth - 1)
                from f in Gen.Element(new[] { "A", "B" })
                select (TvExpr)new TvXField(r, f), 2));
            if (s.RecordMethod is { } rm)
            {
                alternatives.Add((Rec(s, depth - 1).Select(r => (TvExpr)new TvXRecCall(rm, r)), 2));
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
            select (TvBool)new TvCmp(op, l, r);
        if (!s.Records)
        {
            return cmp;
        }

        var eq =
            from op in Gen.Element(new[] { "==", "!=" })
            from l in Rec(s, Math.Max(depth - 1, 0))
            from r in Rec(s, Math.Max(depth - 1, 0))
            select (TvBool)new TvXRecEq(op, l, r);
        return Gen.Choose((cmp, 3), (eq, 1));
    }

    private static IGen<TvXRec> Rec(Scope s, int depth)
    {
        var small = s with { Records = false, Calls = ImmutableArray<TvXMethod>.Empty };
        var leaves = new List<(IGen<TvXRec>, int)>
        {
            (from a in Expr(small, Math.Min(depth, 1)) from b in Expr(small, Math.Min(depth, 1)) select (TvXRec)new TvXRecNew(a, b), 3),
        };
        if (s.RecVars.Length > 0)
        {
            leaves.Add((Gen.Element(s.RecVars).Select(v => (TvXRec)new TvXRecVar(v)), 4));
        }

        if (s.Maker is { } mk)
        {
            leaves.Add((from a in Expr(small, Math.Min(depth, 1)) from b in Expr(small, Math.Min(depth, 1)) select (TvXRec)new TvXRecMk(mk, a, b), 3));
        }

        var leaf = Gen.Choose(leaves.ToArray());
        if (depth == 0)
        {
            return leaf;
        }

        var with =
            from src in Rec(s, depth - 1)
            from f in Gen.Element(new[] { "A", "B" })
            from v in Expr(small, 1)
            select (TvXRec)new TvXRecWith(src, f, v);
        return Gen.Choose((leaf, 3), (with, 1));
    }

    private static IGen<ImmutableArray<TvStmt>> Decls(Scope scope, int remaining, int next = 0)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<TvStmt>.Empty);
        }

        var name = $"v{next}";
        var rname = $"q{next}";
        var plain =
            from init in Expr(scope, 2)
            from rest in Decls(scope with { Vars = scope.Vars.Append(name).ToArray() }, remaining - 1, next + 1)
            select rest.Insert(0, new TvDecl(name, init));
        if (!scope.Records)
        {
            return plain;
        }

        var rec =
            from init in Rec(scope, 1)
            from rest in Decls(scope with { RecVars = scope.RecVars.Append(rname).ToArray() }, remaining - 1, next + 1)
            select rest.Insert(0, new TvXRecDecl(rname, init));
        return Gen.Choose((plain, 2), (rec, 3));
    }

    private static string[] IntVars(ImmutableArray<TvStmt> body) => new[] { "x", "y" }.Concat(body.OfType<TvDecl>().Select(d => d.Name)).ToArray();
    private static string[] RecVars(ImmutableArray<TvStmt> body) => body.OfType<TvXRecDecl>().Select(d => d.Name).ToArray();

    private static IGen<TvXFlavor> Flavor() =>
        Gen.Choose(
            (Gen.Constant(TvXFlavor.Plain), 9), (Gen.Constant(TvXFlavor.Records), 9),
            (Gen.Constant(TvXFlavor.UnexportedPrecondition), 1), (Gen.Constant(TvXFlavor.UnexportedInvariant), 1));

    private static IGen<ImmutableArray<TvXMethod>> Methods(TvXFlavor flavor, TvArith libMode, TvBool? invariant)
    {
        var plain = Method("F0", TvXMethodKind.Plain, libMode);
        IGen<ImmutableArray<TvXMethod>> extra = flavor switch
        {
            TvXFlavor.Plain =>
                from second in Gen.Boolean()
                from f1 in Method("F1", TvXMethodKind.Plain, libMode)
                from generic in Gen.Choose((Gen.Constant(true), 2), (Gen.Constant(false), 1))
                from g0 in Method("G0", TvXMethodKind.Generic, libMode)
                select Some((second, f1), (generic, g0)),
            TvXFlavor.Records =>
                from p0 in Method("P0", TvXMethodKind.Record, libMode)
                select ImmutableArray.Create(p0, Maker(invariant)),
            TvXFlavor.UnexportedPrecondition =>
                Method("U0", TvXMethodKind.Unexported, libMode).Select(ImmutableArray.Create),
            _ => Gen.Constant(ImmutableArray.Create(Maker(invariant))),
        };
        return from f0 in plain from rest in extra select rest.Insert(0, f0);
    }

    private static ImmutableArray<TvXMethod> Some(params (bool Keep, TvXMethod Method)[] methods) =>
        methods.Where(m => m.Keep).Select(m => m.Method).ToImmutableArray();

    private static TvXMethod Maker(TvBool? invariant) =>
        new("Mk", TvXMethodKind.Maker,
            invariant is null ? null : TvXSyntax.Subst(invariant, new Dictionary<string, string> { ["A"] = "a", ["B"] = "b" }),
            false, new TvLit(0), TvXPost.Exact);

    public static IGen<TvXProgram> Program(TvType t, TvArith callerMode) =>
        from flavor in Flavor()
        from libMode in Gen.Element(new[] { TvArith.Default, TvArith.Checked, TvArith.Unchecked })
        from isStruct in Gen.Boolean()
        from hasInvariant in Gen.Choose((Gen.Constant(true), 3), (Gen.Constant(false), 1))
        from invariant in Predicate(["A", "B"])
        let records = flavor is TvXFlavor.Records or TvXFlavor.UnexportedInvariant
        let record = records ? new TvXRecordType(isStruct, hasInvariant || flavor == TvXFlavor.UnexportedInvariant ? invariant : null, flavor != TvXFlavor.UnexportedInvariant) : null
        from methods in Methods(flavor, libMode, record?.Invariant)
        let calls = methods.Where(m => m.Kind is TvXMethodKind.Plain or TvXMethodKind.Generic or TvXMethodKind.Unexported).ToImmutableArray()
        let scope = new Scope(t, ["x", "y"], calls, [], methods.FirstOrDefault(m => m.Kind == TvXMethodKind.Record), methods.FirstOrDefault(m => m.Kind == TvXMethodKind.Maker), records)
        from declCount in Gen.Int32().Between(records ? 1 : 0, 2)
        from body in Decls(scope, declCount)
        let inner = scope with { Vars = IntVars(body), RecVars = RecVars(body) }
        from result in Expr(inner, 2)
        from forced in Forced(flavor, inner, methods)
        from op in Gen.Element(new[] { "+", "-", "*" })
        let program = new TvXProgram(flavor, t, callerMode, libMode, methods, record, body, result)
        select Uses(program, flavor) ? program : program with { Result = new TvBin(op, forced, result) };

    /// <summary>A use the program must make: a call of the library, a call of the unexported method, or a construction of the record with the unexported rule.</summary>
    private static IGen<TvExpr> Forced(TvXFlavor flavor, Scope s, ImmutableArray<TvXMethod> methods) => flavor switch
    {
        TvXFlavor.UnexportedPrecondition =>
            from a in Expr(s with { Records = false, Calls = ImmutableArray<TvXMethod>.Empty }, 1)
            from b in Expr(s with { Records = false, Calls = ImmutableArray<TvXMethod>.Empty }, 1)
            select (TvExpr)new TvXCall(methods.Single(m => m.Kind == TvXMethodKind.Unexported), a, b),
        TvXFlavor.UnexportedInvariant =>
            from a in Expr(s with { Records = false, Calls = ImmutableArray<TvXMethod>.Empty }, 1)
            from b in Expr(s with { Records = false, Calls = ImmutableArray<TvXMethod>.Empty }, 1)
            from f in Gen.Element(new[] { "A", "B" })
            select (TvExpr)new TvXField(new TvXRecNew(a, b), f),
        TvXFlavor.Records => Gen.Element(new[] { "x", "y" }).Select(v => (TvExpr)new TvXRecCall(methods.Single(m => m.Kind == TvXMethodKind.Record), new TvXRecNew(new TvVar(v), new TvVar(v == "x" ? "y" : "x")))),
        _ => CallOf(s with { Records = false }, 1),
    };

    private static bool Uses(TvXProgram p, TvXFlavor flavor)
    {
        var text = TvXOracle.CallerText(p);
        return flavor switch
        {
            TvXFlavor.UnexportedPrecondition => text.Contains("TvLib.Api.U0(", StringComparison.Ordinal),
            TvXFlavor.UnexportedInvariant => text.Contains("new TvLib.R(", StringComparison.Ordinal),
            TvXFlavor.Records => text.Contains("TvLib.Api.P0(", StringComparison.Ordinal),
            _ => text.Contains("TvLib.Api.", StringComparison.Ordinal),
        };
    }
}

// ----- Oracle -------------------------------------------------------------------------------------------------------

/// <summary>
/// The differential oracle for cross-assembly programs (#229). It compiles the library once, with the source generators (so its contracts are
/// exported as metadata), and uses that one image both as the analyzer's reference and as the code the CLR runs. The caller is run twice, as
/// written and inside a <c>checked</c> block; each library call goes through a wrapper that records the first call that broke the callee's
/// precondition or handed on a record that breaks its invariant. Then the analyzer verifies the caller with the inputs pinned, and must:
/// refute each obligation the first broken call broke (the callee's precondition, or the record's invariant, which the analyzer states as a
/// precondition of the call) and, where every postcondition the caller relies on is exact, nothing at a call the run met; refute r != v for the
/// value v the CLR returned (a proof of a false claim is unsound), and, where those postconditions are exact, prove r == v; refute an Overflow or
/// DivisionByZero obligation exactly when the run threw it; and refuse (VER006 or VER101) every use of a contract the library could not export.
/// A loose postcondition (r &lt;= E, r &gt;= E, none) leaves the caller not knowing a value the run computed, so there only the sound direction
/// is checked.
/// </summary>
internal static class TvXOracle
{
    private sealed record Run(TvOutcome Outcome, string? First, bool LibraryWrong);

    private static readonly Lazy<ImmutableArray<MetadataReference>> ExecReferences = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Append(typeof(Verifiable.Contracts.Spec).Assembly.Location)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    /// <summary>The caller's body as the analyzer sees it (calls name the library).</summary>
    public static string CallerText(TvXProgram p)
    {
        var saved = TvXRender.Exec;
        TvXRender.Exec = false;
        try
        {
            return p.RenderBody("");
        }
        finally
        {
            TvXRender.Exec = saved;
        }
    }

    /// <summary>
    /// The library, compiled with the default source generators (ContractMetadataGenerator among them), as the bytes of its image, and the
    /// generator's diagnostics. Null when it does not compile.
    /// </summary>
    internal static (byte[] Image, ImmutableArray<Diagnostic> Generator)? CompileLibrary(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "TvLib",
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "TvLib.cs")],
            AnalyzerTestHarness.DefaultReferenceSnapshot.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, optimizationLevel: OptimizationLevel.Release));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: AnalyzerTestHarness.CreateLibraryGenerators(), parseOptions: parseOptions, optionsProvider: AnalyzerTestHarness.GeneratorOptions());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);
        using var ms = new MemoryStream();
        if (genDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || !updated.Emit(ms).Success)
        {
            return null;
        }

        // ContractMetadataGenerator reports VER211/VER212 for each contract it could not export.
        return (ms.ToArray(), genDiagnostics);
    }

    private sealed class LibraryContext(Assembly? library) : AssemblyLoadContext("tvx", isCollectible: true)
    {
        public Assembly? Library { get; set; } = library;

        protected override Assembly? Load(AssemblyName name) => name.Name == "TvLib" ? Library : null;
    }

    private static string ExecSource(TvXProgram p)
    {
        var saved = TvXRender.Exec;
        TvXRender.Exec = true;
        try
        {
            var shell = p.Shell;
            var sb = new StringBuilder();
            sb.AppendLine("using System;");
            sb.AppendLine("namespace TvExec;");
            sb.Append(TvXSyntax.Wrappers(p));
            sb.AppendLine("public static class U");
            sb.AppendLine("{");
            sb.Append("    ").AppendLine(shell.Signature("M"));
            sb.AppendLine("    {");
            sb.Append(p.RenderBody("        "));
            sb.AppendLine("    }");
            sb.AppendLine("}");
            sb.AppendLine("public static class C");
            sb.AppendLine("{");
            sb.Append("    ").AppendLine(shell.Signature("M"));
            sb.AppendLine("    {");
            sb.AppendLine("        checked");
            sb.AppendLine("        {");
            sb.Append(p.RenderBody("            "));
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }
        finally
        {
            TvXRender.Exec = saved;
        }
    }

    private static (Run Unchecked, Run Checked)[]? Execute(TvXProgram p, byte[] library, IReadOnlyList<TvInput> inputs)
    {
        var libraryReference = MetadataReference.CreateFromImage(library);
        var compilation = CSharpCompilation.Create(
            "TvXExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(ExecSource(p))],
            ExecReferences.Value.Add(libraryReference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new LibraryContext(null);
        try
        {
            context.Library = context.LoadFromStream(new MemoryStream(library));
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var w = asm.GetType("TvExec.W")!;
            var u = asm.GetType("TvExec.U")!.GetMethod("M")!;
            var c = asm.GetType("TvExec.C")!.GetMethod("M")!;
            return inputs.Select(i => (Invoke(u, w, p, i), Invoke(c, w, p, i))).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static Run Invoke(MethodInfo m, Type w, TvXProgram p, TvInput input)
    {
        var first = w.GetField("First")!;
        var wrong = w.GetField("LibraryWrong")!;
        first.SetValue(null, null);
        wrong.SetValue(null, false);
        TvOutcome outcome;
        try
        {
            var r = m.Invoke(null, input.Box(p.Shell));
            outcome = new TvOutcome(Convert.ToInt64(r, System.Globalization.CultureInfo.InvariantCulture), null);
        }
        catch (TargetInvocationException ex)
        {
            // A throw inside the library is a bug of the generator (its bodies cannot throw); it is reported below as an unexpected exception.
            var inLibrary = ex.InnerException!.StackTrace?.Contains("TvLib.Api.", StringComparison.Ordinal) == true;
            outcome = new TvOutcome(null, ex.InnerException.GetType().Name + (inLibrary ? " (in the library)" : ""));
        }

        return new Run(outcome, (string?)first.GetValue(null), (bool)wrong.GetValue(null)!);
    }

    private static string BuildVerificationSource(TvXProgram p, IReadOnlyList<TvInput> inputs, IReadOnlyList<Run> relevant)
    {
        var t = p.Type;
        var ty = TvSyntax.TypeName(t);
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine("[Verifiable]");
        if (TvXSyntax.ModeAttribute(p.CallerArithmetic) is { Length: > 0 } mode)
        {
            sb.AppendLine(mode);
        }

        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        var body = CallerText(p);
        for (var i = 0; i < inputs.Count; i++)
        {
            sb.Append("    ").AppendLine(p.Shell.Signature($"M{i}", t));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(inputs[i].RenderPin(p.Shell)).AppendLine(", \"pinned inputs\");");
            var run = relevant[i];
            if (!p.ExpectsRefusal && run.Outcome.Returned && run.First is null)
            {
                var lit = TvSyntax.Literal(run.Outcome.Value!.Value, t);
                sb.Append("        Spec.Ensures<").Append(ty).Append(">(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<").Append(ty).Append(">(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            foreach (var line in body.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            {
                sb.Append("        ").AppendLine(line);
            }

            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static readonly Regex UndecidedMethod = new(@"^VER103: Z3 returned (Unknown|Error) for V\.M(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BrokenPrecondition = new(@"Precondition\((?<m>\w+)\);", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VacuousMethod = new(@"^VER105: Premises of V\.M(?<i>\d+) ", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>True when the caller relies only on exact postconditions, so the analyzer can know its result and must prove it.</summary>
    private static bool Exact(TvXProgram p)
    {
        var text = CallerText(p);
        return p.Methods.All(m => m.Post == TvXPost.Exact || !text.Contains($"TvLib.Api.{m.Name}(", StringComparison.Ordinal));
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(TvXProgram p, IReadOnlyList<TvInput> inputs)
    {
        var librarySource = TvXSyntax.Library(p);
        var library = CompileLibrary(librarySource);
        if (library is null)
        {
            TvOracle.SetAsideByCheck = true;
            TvOracle.ReportLine($"xasm not-compiled-library {p}");
            return null;
        }

        // Every contract of a program that is not about refusal is exportable: a VER211/VER212 means the generator could not export one.
        var notExported = library.Value.Generator.Where(d => d.Id is "VER211" or "VER212").ToList();
        if (!p.ExpectsRefusal && notExported.Count > 0)
        {
            return $"The library could not export a contract it should have: {string.Join("; ", notExported.Select(d => d.Id + ": " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))}" +
                   Environment.NewLine + "Library source:" + Environment.NewLine + librarySource;
        }

        if (p.ExpectsRefusal && !notExported.Any(d => d.Id == "VER211"))
        {
            return "The library exported a contract that uses a private helper (no VER211)." + Environment.NewLine + "Library source:" + Environment.NewLine + librarySource;
        }

        var runs = Execute(p, library.Value.Image, inputs);
        if (runs is null)
        {
            TvOracle.SetAsideByCheck = true;
            TvOracle.ReportLine($"xasm not-compiled {p}");
            return null;
        }

        var overflowFails = p.CallerArithmetic != TvArith.Unchecked;
        var relevant = runs.Select(r => overflowFails ? r.Checked : r.Unchecked).ToArray();
        var source = BuildVerificationSource(p, inputs, relevant);
        TvOracle.ReportLine($"xasm start {p} :: {string.Join(" | ", inputs.Select(i => i.ToString()))}");
        var (refutations, problems) = TvOracle.AnalyzeWithReferences(
            source, [MetadataReference.CreateFromImage(library.Value.Image)], new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        string Fail(IEnumerable<string> errors) =>
            string.Join(Environment.NewLine, errors) + Environment.NewLine + "Library source:" + Environment.NewLine + librarySource +
            "Verification source:" + Environment.NewLine + source;

        // A library body that threw, or a library postcondition that did not hold where every precondition was met: the premise of the check is gone.
        var libraryErrors = new List<string>();
        for (var i = 0; i < inputs.Count; i++)
        {
            foreach (var (name, run) in new[] { ("unchecked", runs[i].Unchecked), ("checked", runs[i].Checked) })
            {
                if (run.LibraryWrong) libraryErrors.Add($"M{i} ({inputs[i]}): the library broke its own postcondition in the {name} run (a generator bug).");
                if (run.Outcome.Exception?.Contains("(in the library)", StringComparison.Ordinal) == true)
                    libraryErrors.Add($"M{i} ({inputs[i]}): the library threw {run.Outcome.Exception} in the {name} run (a generator bug).");
            }
        }

        if (libraryErrors.Count > 0)
        {
            return Fail(libraryErrors);
        }

        // A contract the library could not export: every use of it must be refused, whatever the inputs, and nothing about it compared.
        if (p.ExpectsRefusal)
        {
            var what = p.Flavor == TvXFlavor.UnexportedPrecondition ? "Api.U0(...)" : "new R(...)";
            var refusals = problems.Count(x => (x.StartsWith("VER006", StringComparison.Ordinal) || x.StartsWith("VER101", StringComparison.Ordinal)) && x.Contains(what, StringComparison.Ordinal));
            TvOracle.ReportLine($"xasm refused={refusals} {p}");
            return refusals >= inputs.Count
                ? null
                : Fail([$"The caller uses a contract the library could not export ({what}) in each of its {inputs.Count} methods, but only {refusals} uses were refused (VER006/VER101)."]);
        }

        if (problems.Any(x => x.StartsWith("VER101", StringComparison.Ordinal)))
        {
            TvOracle.SetAsideByCheck = true;
            TvOracle.ReportLine($"xasm refused {p} :: {problems.First(x => x.StartsWith("VER101", StringComparison.Ordinal))}");
            return null;
        }

        var undecided = new HashSet<int>();
        var vacuous = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var u = UndecidedMethod.Match(problem);
            if (u.Success)
            {
                undecided.Add(int.Parse(u.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
                continue;
            }

            var v = VacuousMethod.Match(problem);
            if (v.Success)
            {
                vacuous.Add(int.Parse(v.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        if (undecided.Count > 0)
        {
            TvOracle.SetAsideByCheck = true;
        }

        var exact = Exact(p);
        var errors = new List<string>(problems);
        for (var i = 0; i < inputs.Count; i++)
        {
            if (undecided.Contains(i))
            {
                continue;
            }

            var run = relevant[i];
            var o = run.Outcome;
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var where = $"M{i} ({inputs[i]}; CLR unchecked {runs[i].Unchecked.Outcome}, checked {runs[i].Checked.Outcome}, first broken call-site obligation {run.First ?? "none"})";
            // At a call the analyzer states the invariant of a record argument as a precondition of the call ("inv R"), and the callee's own
            // precondition with its reason ("pre F0"); a record that breaks its invariant where it is returned would be a TypeInvariant.
            var pre = mine.Any(r => r.Kind == "Precondition" && r.Reason?.StartsWith("pre ", StringComparison.Ordinal) == true);
            var inv = mine.Any(r => r.Kind is "Precondition" or "TypeInvariant" && r.Reason == "inv R");

            // The first call that broke a call-site obligation: the analyzer must refute each obligation that call broke. Past it the
            // analyzer's model assumes what was broken, so nothing else is compared.
            if (run.First is { } first)
            {
                foreach (Match broken in BrokenPrecondition.Matches(first))
                {
                    var reason = "pre " + broken.Groups["m"].Value;
                    if (!mine.Any(r => r.Kind == "Precondition" && r.Reason == reason))
                        errors.Add($"{where}: the CLR run broke the precondition of {broken.Groups["m"].Value}, but the analyzer did not refute it at the call.");
                }

                if (first.Contains("TypeInvariant(", StringComparison.Ordinal) && !inv)
                    errors.Add($"{where}: the CLR run handed on a record that breaks its invariant, but the analyzer did not refute the invariant at the call.");
                continue;
            }

            // Where the caller relies on a loose postcondition (r <= E, r >= E, or none), the analyzer cannot know a value the CLR computed,
            // so it may refute an obligation the run met: only the sound direction is checked there (what the run broke must be refuted,
            // and r != v must be refuted).
            if (o.Returned && exact)
            {
                if (pre) errors.Add($"{where}: the analyzer refuted a Precondition obligation, but every call of the CLR run met its callee's precondition.");
                if (inv) errors.Add($"{where}: the analyzer refuted the record's invariant at a call, but every record the CLR run handed on met it.");
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer refuted r == {o.Value}, which the CLR returned, though every postcondition it relies on is exact.");
            }

            if (o.Returned)
            {
                if (vacuous.Contains(i)) errors.Add($"{where}: the analyzer found the premises contradictory, but the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult) && !vacuous.Contains(i))
                    errors.Add($"{where}: the analyzer proved r != {o.Value}, but the CLR returned {o.Value} (unsound).");
            }
            else if (o.Exception is not ("DivideByZeroException" or "OverflowException"))
            {
                errors.Add($"{where}: unexpected exception {o.Exception}.");
            }

            var dbz = mine.Any(r => r.Kind == "DivisionByZero");
            var overflow = mine.Any(r => r.Kind == "Overflow");
            if (o.Exception == "DivideByZeroException" && !dbz)
                errors.Add($"{where}: the CLR divided by zero, but the analyzer did not refute a DivisionByZero obligation.");
            if (o.Exception == "OverflowException" && !overflow)
                errors.Add($"{where}: {(overflowFails ? "checked" : "unchecked")} execution overflowed, but the analyzer did not refute an Overflow obligation.");

            // After a throw the analyzer still checks the rest of the method, so extra refutations are only wrong when the method returned.
            if (o.Returned && exact)
            {
                if (dbz) errors.Add($"{where}: the analyzer refuted a DivisionByZero obligation, but no divisor was zero.");
                if (overflow) errors.Add($"{where}: the analyzer refuted an Overflow obligation, but {(overflowFails ? "checked" : "unchecked")} execution did not overflow.");
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "DivisionByZero" or "Overflow") &&
                                                  !(r.Kind is "Precondition" or "TypeInvariant" && (r.Reason == "inv R" || r.Reason?.StartsWith("pre ", StringComparison.Ordinal) == true))))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        var outcomes = string.Join(",", relevant.Select(r => r.First is { } f ? "broke:" + f.TrimEnd(';') : r.Outcome.Exception?.Replace("Exception", "") ?? "ok"));
        TvOracle.ReportLine($"xasm checked cases={inputs.Count} undecided={undecided.Count} exact={exact} outcomes={outcomes} {p}");
        return errors.Count == 0 ? null : Fail(errors);
    }
}
