using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>The integer type a generated method computes in.</summary>
public enum TvType
{
    Int,
    Long
}

/// <summary>How a generated method's integer arithmetic is declared.</summary>
public enum TvArith
{
    /// <summary>No attribute: the default, where overflow must not happen.</summary>
    Default,

    /// <summary><c>[CheckedArithmetic]</c>: bit-vector arithmetic, where overflow must not happen.</summary>
    Checked,

    /// <summary><c>[UncheckedArithmetic]</c>: arithmetic wraps around, as in a default C# build.</summary>
    Unchecked
}

/// <summary>An integer-valued expression of a generated method.</summary>
public abstract record TvExpr
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Long);
}

public sealed record TvLit(long Value) : TvExpr
{
    public override string Render(TvType t) => TvSyntax.Literal(Value, t);
}

public sealed record TvVar(string Name) : TvExpr
{
    public override string Render(TvType t) => Name;
}

public sealed record TvNeg(TvExpr Operand) : TvExpr
{
    public override string Render(TvType t) => $"(-{Operand.Render(t)})";
}

public sealed record TvBin(string Op, TvExpr Left, TvExpr Right) : TvExpr
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

public sealed record TvCond(TvBool Condition, TvExpr Then, TvExpr Else) : TvExpr
{
    public override string Render(TvType t) => $"({Condition.Render(t)} ? {Then.Render(t)} : {Else.Render(t)})";
}

/// <summary><c>~e</c>.</summary>
public sealed record TvBitNot(TvExpr Operand) : TvExpr
{
    public override string Render(TvType t) => $"(~{Operand.Render(t)})";
}

/// <summary>
/// <c>l &lt;&lt; n</c> or <c>l &gt;&gt; n</c>. The count of a <c>long</c> program is narrowed to <c>int</c> first, as C#
/// requires, so a count the program cannot use as is gets masked like any other.
/// </summary>
public sealed record TvShift(string Op, TvExpr Left, TvExpr Count) : TvExpr
{
    public override string Render(TvType t) =>
        t == TvType.Int
            ? $"({Left.Render(t)} {Op} {Count.Render(t)})"
            : $"({Left.Render(t)} {Op} unchecked((int)({Count.Render(t)})))";
}

/// <summary>
/// An unchecked conversion through a narrower integer type and back: <c>unchecked((int)(byte)(e))</c>. It wraps in
/// both of the CLR runs, so the two agree and the analyzer has no overflow to find.
/// </summary>
public sealed record TvCast(string Narrow, TvExpr Operand) : TvExpr
{
    public override string Render(TvType t) => $"unchecked(({TvSyntax.TypeName(t)})({Narrow})({Operand.Render(t)}))";
}

/// <summary>A call to <c>Math.Abs</c>, <c>Math.Min</c> or <c>Math.Max</c>.</summary>
public sealed record TvMath(string Name, TvExpr A, TvExpr? B) : TvExpr
{
    public override string Render(TvType t) =>
        B is null ? $"Math.{Name}({A.Render(t)})" : $"Math.{Name}({A.Render(t)}, {B.Render(t)})";
}

/// <summary><c>int.DivRem(a, b).Quotient</c> or <c>.Remainder</c> (and the same on <c>long</c>): it throws where <c>/</c> does.</summary>
public sealed record TvDivRem(TvExpr A, TvExpr B, bool Remainder) : TvExpr
{
    public override string Render(TvType t) =>
        $"{TvSyntax.TypeName(t)}.DivRem({A.Render(t)}, {B.Render(t)}).{(Remainder ? "Remainder" : "Quotient")}";
}

/// <summary>An <c>int?</c>-valued expression: the parameters <c>n</c> and <c>m</c>, <c>null</c>, an int, or a lifted operation.</summary>
public abstract record TvNExpr
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Int);
}

public sealed record TvNVar(string Name) : TvNExpr
{
    public override string Render(TvType t) => Name;
}

public sealed record TvNNull : TvNExpr
{
    public override string Render(TvType t) => "(int?)null";
}

/// <summary>An int used where an <c>int?</c> is wanted: <c>(int?)e</c>.</summary>
public sealed record TvNFrom(TvExpr Operand) : TvNExpr
{
    public override string Render(TvType t) => $"(int?)({Operand.Render(t)})";
}

/// <summary>A lifted arithmetic operator: <c>l + r</c>, <c>l - r</c> or <c>l * r</c>, null when either side is.</summary>
public sealed record TvNBin(string Op, TvNExpr Left, TvNExpr Right) : TvNExpr
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>l ?? r</c> where both are <c>int?</c>.</summary>
public sealed record TvNCoalesce(TvNExpr Left, TvNExpr Right) : TvNExpr
{
    public override string Render(TvType t) => $"({Left.Render(t)} ?? {Right.Render(t)})";
}

/// <summary><c>l ?? e</c>: an int.</summary>
public sealed record TvCoalesce(TvNExpr Left, TvExpr Right) : TvExpr
{
    public override string Render(TvType t) => $"({Left.Render(t)} ?? {Right.Render(t)})";
}

/// <summary><c>n.Value</c>, <c>(int)n</c> or <c>n.GetValueOrDefault()</c>: an int that throws on null (except the last).</summary>
public sealed record TvNUnwrap(string How, TvNExpr Operand) : TvExpr
{
    public override string Render(TvType t) =>
        How switch
        {
            "Value" => $"({Operand.Render(t)}).Value",
            "Cast" => $"((int)({Operand.Render(t)}))",
            _ => $"({Operand.Render(t)}).GetValueOrDefault()"
        };
}

/// <summary><c>n.HasValue</c>, a lifted comparison (false when either side is null, except <c>==</c> and <c>!=</c>), or <c>n == null</c>.</summary>
public sealed record TvNPred(string Op, TvNExpr Left, TvNExpr? Right) : TvBool
{
    public override string Render(TvType t) =>
        Op switch
        {
            "HasValue" => $"({Left.Render(t)}).HasValue",
            _ => $"({Left.Render(t)} {Op} {(Right is null ? "null" : Right.Render(t))})"
        };
}

/// <summary>A string-valued expression: <c>s</c>, <c>t</c>, a literal, or a concatenation.</summary>
public abstract record TvStr
{
    public abstract string Render();
    public override string ToString() => Render();
}

public sealed record TvStrVar(string Name) : TvStr
{
    public override string Render() => Name;
}

public sealed record TvStrLit(string Value) : TvStr
{
    public override string Render() => $"\"{Value}\"";
}

public sealed record TvConcat(TvStr Left, TvStr Right) : TvStr
{
    public override string Render() => $"({Left.Render()} + {Right.Render()})";
}

/// <summary><c>str.Length</c>, an int.</summary>
public sealed record TvLength(TvStr Operand) : TvExpr
{
    public override string Render(TvType t) => $"{Operand.Render()}.Length";
}

/// <summary>A boolean expression of a generated method.</summary>
public abstract record TvBool
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Long);
}

public sealed record TvBoolVar(string Name) : TvBool
{
    public override string Render(TvType t) => Name;
}

public sealed record TvCmp(string Op, TvExpr Left, TvExpr Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>l.Equals(r)</c> on the program's integer type: the value comparison, <c>==</c> by another name.</summary>
public sealed record TvEquals(TvExpr Left, TvExpr Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render(t)}).Equals({Right.Render(t)})";
}

/// <summary>
/// <c>unchecked((N)l).Equals(unchecked((N)r))</c> for a narrow or unsigned type <c>N</c>: the instance <c>Equals</c> of that type, on
/// operands that wrapped into it.
/// </summary>
public sealed record TvNarrowEquals(string Narrow, TvExpr Left, TvExpr Right) : TvBool
{
    public override string Render(TvType t) => $"unchecked(({Narrow})({Left.Render(t)})).Equals(unchecked(({Narrow})({Right.Render(t)})))";
}

public sealed record TvNot(TvBool Operand) : TvBool
{
    public override string Render(TvType t) => $"(!{Operand.Render(t)})";
}

public sealed record TvLogic(string Op, TvBool Left, TvBool Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>a.Contains(b)</c>, <c>a.StartsWith(b)</c> or <c>a == b</c> on strings.</summary>
public sealed record TvStrPred(string Op, TvStr Left, TvStr Right) : TvBool
{
    public override string Render(TvType t) =>
        Op switch
        {
            "==" => $"({Left.Render()} == {Right.Render()})",
            // StartsWith(string) alone is culture-sensitive; only the ordinal overload is modelled.
            "StartsWith" => $"{Left.Render()}.StartsWith({Right.Render()}, System.StringComparison.Ordinal)",
            _ => $"{Left.Render()}.{Op}({Right.Render()})"
        };
}

/// <summary>A statement of a generated method body.</summary>
public abstract record TvStmt
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Long);
}

/// <summary><c>T v = e;</c></summary>
public sealed record TvDecl(string Name, TvExpr Init) : TvStmt
{
    public override string Render(TvType t) => $"{TvSyntax.TypeName(t)} {Name} = {Init.Render(t)};";
}

/// <summary><c>if (c) { v = a; } else { v = b; }</c></summary>
public sealed record TvIfAssign(TvBool Condition, string Name, TvExpr Then, TvExpr Else) : TvStmt
{
    public override string Render(TvType t) =>
        $"if ({Condition.Render(t)}) {{ {Name} = {Then.Render(t)}; }} else {{ {Name} = {Else.Render(t)}; }}";
}

/// <summary><c>if (c) { return e; }</c></summary>
public sealed record TvIfReturn(TvBool Condition, TvExpr Value) : TvStmt
{
    public override string Render(TvType t) => $"if ({Condition.Render(t)}) {{ return {Value.Render(t)}; }}";
}

/// <summary>
/// <c>N n = (N)init; n op= (N)operand; T v = (T)n;</c> for a narrow or unsigned type <c>N</c>: a compound assignment
/// (or <c>++</c>, <c>--</c>) whose result is converted back to <c>N</c>. Where <c>Op</c> is a shift, the operand is the count.
/// </summary>
public sealed record TvNarrowStep(string Name, string Narrow, TvExpr Init, string Op, TvExpr Operand, int Count) : TvStmt
{
    public override string Render(TvType t)
    {
        var n = $"n{Name}";
        var step = Op switch
        {
            "++" or "--" => $"{n}{Op};",
            "<<" or ">>" => $"{n} {Op}= {Count};",
            _ => $"{n} {Op}= unchecked(({Narrow})({Operand.Render(t)}));",
        };
        return $"{Narrow} {n} = unchecked(({Narrow})({Init.Render(t)})); {step} {TvSyntax.TypeName(t)} {Name} = unchecked(({TvSyntax.TypeName(t)}){n});";
    }
}

/// <summary>
/// A generated method <c>static T M(T x, T y, bool b)</c>, with <c>string s, string t</c> added when
/// <paramref name="Strings"/> is set: some statements, then a return.
/// </summary>
public sealed record TvProgram(
    TvType Type, TvArith Arithmetic, ImmutableArray<TvStmt> Body, TvExpr Result, bool Strings = false, bool Bits = false, bool Nullables = false,
    ImmutableArray<TvRecord> Records = default)
{
    /// <summary>The record types the method uses (empty for a program without records).</summary>
    public ImmutableArray<TvRecord> RecordTypes => Records.IsDefault ? ImmutableArray<TvRecord>.Empty : Records;

    /// <summary>True when the program declares a record the analyzer is expected to refuse.</summary>
    public bool ExpectsRefusal => RecordTypes.Any(r => r.Shape != TvRecordShape.Plain);

    /// <summary>The record declarations, one per line.</summary>
    public string RenderDeclarations(string indent) =>
        string.Concat(RecordTypes.Select(r => indent + r.Render() + Environment.NewLine));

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

    public string Signature(string name) =>
        $"public static {TvSyntax.TypeName(Type)} {name}({TvSyntax.TypeName(Type)} x, {TvSyntax.TypeName(Type)} y, bool b" +
        (Nullables ? ", int? n, int? m)" : Strings ? ", string s, string t)" : ")");

    public bool Equals(TvProgram? other) =>
        other is not null && Type == other.Type && Arithmetic == other.Arithmetic &&
        Strings == other.Strings && Bits == other.Bits && Nullables == other.Nullables && RecordTypes.SequenceEqual(other.RecordTypes) && Body.SequenceEqual(other.Body) && Result == other.Result;

    public override int GetHashCode() => HashCode.Combine(Type, Arithmetic, Body.Length, Result);

    public override string ToString() =>
        $"{RenderDeclarations("").Replace(Environment.NewLine, " ")}{(Arithmetic == TvArith.Default ? "" : $"[{Arithmetic}Arithmetic] ")}{Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}

/// <summary>One set of argument values for a generated method. <c>S</c> and <c>T</c> are used only by string programs.</summary>
public sealed record TvInput(long X, long Y, bool B, string S = "", string T = "", long? N = null, long? M = null)
{
    public object?[] Box(TvProgram p)
    {
        // Box each value as its own type: a ternary here would widen the int to long.
        var x = p.Type == TvType.Int ? (object)checked((int)X) : X;
        var y = p.Type == TvType.Int ? (object)checked((int)Y) : Y;
        if (p.Nullables)
        {
            return [x, y, B, N is null ? null : checked((int)N.Value), M is null ? null : checked((int)M.Value)];
        }

        return p.Strings ? [x, y, B, S, T] : [x, y, B];
    }

    public string RenderPin(TvProgram p) =>
        $"x == {TvSyntax.Literal(X, p.Type)} && y == {TvSyntax.Literal(Y, p.Type)} && {(B ? "b" : "!b")}" +
        (p.Strings ? $" && s == \"{S}\" && t == \"{T}\"" : "") +
        (p.Nullables ? $" && n == {NLit(N)} && m == {NLit(M)}" : "");

    private static string NLit(long? v) => v is null ? "null" : TvSyntax.Literal(v.Value, TvType.Int);

    public override string ToString() => $"x={X}, y={Y}, b={(B ? "true" : "false")}, s=\"{S}\", t=\"{T}\", n={N?.ToString() ?? "null"}, m={M?.ToString() ?? "null"}";
}

internal static class TvSyntax
{
    public static string TypeName(TvType t) => t == TvType.Int ? "int" : "long";

    /// <summary>A literal of type <paramref name="t"/>, in parentheses when negative.</summary>
    public static string Literal(long value, TvType t)
    {
        if (t == TvType.Int)
        {
            if (value == int.MinValue) return "int.MinValue";
            var s = ((int)value).ToString(CultureInfo.InvariantCulture);
            return value < 0 ? $"({s})" : s;
        }

        if (value == long.MinValue) return "long.MinValue";
        var l = value.ToString(CultureInfo.InvariantCulture) + "L";
        return value < 0 ? $"({l})" : l;
    }
}

/// <summary>How a generated record is declared: an ordinary one the analyzer models, or one it must refuse.</summary>
public enum TvRecordShape
{
    Plain,

    /// <summary>A record class that is not sealed: equality and <c>with</c> are refused.</summary>
    Unsealed,

    /// <summary>A sealed record with a hand-written <c>Equals</c>: equality is refused.</summary>
    CustomEquals
}

/// <summary>A positional record. <c>Fields</c> are (name, type) with type <c>int</c>, <c>bool</c> or <c>int?</c>.</summary>
public sealed record TvRecord(string Name, bool IsStruct, TvRecordShape Shape, ImmutableArray<(string Name, string Type)> Fields)
{
    public string Render()
    {
        var list = string.Join(", ", Fields.Select(f => $"{f.Type} {f.Name}"));
        if (IsStruct)
        {
            return $"public record struct {Name}({list});";
        }

        return Shape switch
        {
            TvRecordShape.Unsealed => $"public record {Name}({list});",
            TvRecordShape.CustomEquals => $"public sealed record {Name}({list}) {{ public bool Equals({Name}? o) => o is not null && {Fields[0].Name} == o.{Fields[0].Name}; public override int GetHashCode() => 0; }}",
            _ => $"public sealed record {Name}({list});"
        };
    }

    public bool Equals(TvRecord? other) =>
        other is not null && Name == other.Name && IsStruct == other.IsStruct && Shape == other.Shape && Fields.SequenceEqual(other.Fields);

    public override int GetHashCode() => HashCode.Combine(Name, IsStruct, Shape, Fields.Length);
}

/// <summary>A record-valued expression.</summary>
public abstract record TvRec(TvRecord Type)
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Int);

    internal static string Arg(object a, TvType t) => a switch
    {
        TvExpr e => e.Render(t),
        TvBool b => b.Render(t),
        TvNExpr n => n.Render(t),
        _ => throw new InvalidOperationException()
    };
}

public sealed record TvRecVar(TvRecord Of, string Name) : TvRec(Of)
{
    public override string Render(TvType t) => Name;
}

/// <summary><c>new R(a, b, c)</c>. Each argument is a <see cref="TvExpr"/>, <see cref="TvBool"/> or <see cref="TvNExpr"/> by field type.</summary>
public sealed record TvRecNew(TvRecord Of, ImmutableArray<object> Args) : TvRec(Of)
{
    public override string Render(TvType t) => $"new {Of.Name}({string.Join(", ", Args.Select(a => Arg(a, t)))})";
    public bool Equals(TvRecNew? other) => other is not null && Of == other.Of && Args.SequenceEqual(other.Args);
    public override int GetHashCode() => HashCode.Combine(Of, Args.Length);
}

/// <summary><c>src with { A = e, C = n }</c>.</summary>
public sealed record TvRecWith(TvRecord Of, TvRec Source, ImmutableArray<(string Field, object Value)> Changes) : TvRec(Of)
{
    public override string Render(TvType t) =>
        $"({Source.Render(t)} with {{ {string.Join(", ", Changes.Select(c => $"{c.Field} = {Arg(c.Value, t)}"))} }})";
    public bool Equals(TvRecWith? other) => other is not null && Of == other.Of && Source == other.Source && Changes.SequenceEqual(other.Changes);
    public override int GetHashCode() => HashCode.Combine(Of, Source, Changes.Length);
}

/// <summary><c>r.A</c> where A is an int field.</summary>
public sealed record TvFieldInt(TvRec Rec, string Field) : TvExpr
{
    public override string Render(TvType t) => $"{Rec.Render(t)}.{Field}";
}

/// <summary><c>r.B</c> where B is a bool field.</summary>
public sealed record TvFieldBool(TvRec Rec, string Field) : TvBool
{
    public override string Render(TvType t) => $"{Rec.Render(t)}.{Field}";
}

/// <summary><c>r.C</c> where C is an int? field.</summary>
public sealed record TvFieldN(TvRec Rec, string Field) : TvNExpr
{
    public override string Render(TvType t) => $"{Rec.Render(t)}.{Field}";
}

/// <summary>Record equality: <c>a == b</c>, <c>a != b</c> or <c>a.Equals(b)</c>.</summary>
public sealed record TvRecEq(string Op, TvRec Left, TvRec Right) : TvBool
{
    public override string Render(TvType t) =>
        Op == "Equals" ? $"{Left.Render(t)}.Equals({Right.Render(t)})" : $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>R r = e;</c></summary>
public sealed record TvRecDecl(string Name, TvRec Init) : TvStmt
{
    public override string Render(TvType t) => $"{Init.Type.Name} {Name} = {Init.Render(t)};";
}

/// <summary><c>var (d0, _, _) = r;</c>: the int fields are bound to locals, the others discarded. <c>Names[i]</c> is null for a discard.</summary>
public sealed record TvDeconstruct(TvRec Source, ImmutableArray<string?> Names) : TvStmt
{
    public override string Render(TvType t) => $"var ({string.Join(", ", Names.Select(n => n ?? "_"))}) = {Source.Render(t)};";
    public bool Equals(TvDeconstruct? other) => other is not null && Source == other.Source && Names.SequenceEqual(other.Names);
    public override int GetHashCode() => HashCode.Combine(Source, Names.Length);
}
