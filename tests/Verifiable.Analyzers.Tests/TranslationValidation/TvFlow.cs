using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>What a flow program exercises (#205).</summary>
public enum TvFlowKind
{
    /// <summary>Calls of expression-bodied helpers declared next to the method.</summary>
    Calls,

    /// <summary>Counted loops that carry an exact <c>Spec.LoopInvariant</c> and <c>Spec.Decreases</c>.</summary>
    Loops,

    /// <summary>Enums (open, closed, <c>[Flags]</c>): casts, arithmetic, comparisons, switch expressions and calls that take an enum.</summary>
    Enums
}

// ----- Calls ------------------------------------------------------------------------------------------------------

/// <summary>A call <c>H0(l, r)</c> of a helper of two integers.</summary>
public sealed record TvCall(string Name, TvExpr A, TvExpr B) : TvExpr
{
    public override string Render(TvType t) => $"{Name}({A.Render(t)}, {B.Render(t)})";
}

/// <summary>A call <c>H0(e, k)</c> of a helper that takes an enum and an integer.</summary>
public sealed record TvCallEnum(string Name, TvEv Arg, TvExpr K) : TvExpr
{
    public override string Render(TvType t) => $"{Name}({Arg.Render(t)}, {K.Render(t)})";
}

/// <summary>
/// An expression-bodied helper of a flow program. The analyzer inlines it. A helper declared outside the method does not inherit the
/// method's <c>checked</c> block, so the oracle renders it twice: as written for the unchecked run, and inside <c>checked(...)</c> for the checked one.
/// </summary>
public sealed record TvFlowHelper(string Name, TvEnum? Enum, TvExpr Body)
{
    private string Params(TvType t) => Enum is null ? $"{TvSyntax.TypeName(t)} a, {TvSyntax.TypeName(t)} b" : $"{Enum.Name} c, {TvSyntax.TypeName(t)} k";

    /// <summary>The helper as the verified class declares it (its arithmetic mode comes from the class).</summary>
    public string RenderVerified(TvType t) => $"static {TvSyntax.TypeName(t)} {Name}({Params(t)}) => {Body.Render(t)};";

    /// <summary>The helper for an execution class; a closed enum parameter is checked for a declared member, so the oracle knows when the analyzer must object.</summary>
    public string RenderExec(TvType t, bool checkedCopy)
    {
        var body = checkedCopy ? $"checked({Body.Render(t)})" : Body.Render(t);
        return Enum is { Closed: true }
            ? $"static {TvSyntax.TypeName(t)} {Name}({Params(t)}) {{ Mark(c); return {body}; }}"
            : $"static {TvSyntax.TypeName(t)} {Name}({Params(t)}) => {body};";
    }
}

// ----- Loops ------------------------------------------------------------------------------------------------------

public enum TvLoopShape
{
    /// <c>for (i = 0; i &lt; x; i++) acc += K;</c>
    Up,

    /// <c>i = x; while (i &gt; 0) { acc += K; i--; }</c>
    Down,

    /// <c>for (i = 0; i &lt; x; i++) acc += i;</c>
    Triangular,

    /// <c>for (i = 0; i &lt; x; i++) if (i % 2 == 0) acc += K; else acc -= K;</c>
    Alternating,

    /// <c>do { acc += K; i++; } while (i &lt; x);</c> (x is at least 1)
    DoWhile
}

/// <summary>
/// A counted loop over the accumulator <c>acc</c>, bounded by the parameter <c>x</c> (a guard before it keeps <c>x</c> small). It carries
/// the exact invariant and the measure the analyzer needs to know what the loop computed, so the pinned result is decidable.
/// </summary>
public sealed record TvLoop(TvLoopShape Shape, long A, TvExpr K, bool Minus) : TvStmt
{
    public override string Render(TvType t)
    {
        var ty = TvSyntax.TypeName(t);
        var a = TvSyntax.Literal(A, t);
        var k = K.Render(t);
        var zero = TvSyntax.Literal(0, t);
        var two = TvSyntax.Literal(2, t);
        var s = Minus ? "-" : "+";
        var o = Minus ? "+" : "-";
        var sb = new StringBuilder();
        sb.Append($"{ty} acc = {a}; ");
        switch (Shape)
        {
            case TvLoopShape.Up:
                sb.Append($"for ({ty} i = {zero}; i < x; i++) {{ Spec.LoopInvariant(i >= {zero} && i <= x && acc == {a} {s} i * {k}, \"n steps\"); Spec.Decreases(x - i, \"i rises to x\"); acc = acc {s} {k}; }}");
                break;
            case TvLoopShape.Down:
                sb.Append($"{ty} i = x; while (i > {zero}) {{ Spec.LoopInvariant(i >= {zero} && i <= x && acc == {a} {s} (x - i) * {k}, \"x - i steps\"); Spec.Decreases(i, \"i falls\"); acc = acc {s} {k}; i--; }}");
                break;
            case TvLoopShape.Triangular:
                // acc == A +/- i * (i - 1) / 2: stated with a division so that it also fixes acc in bit-vector arithmetic (2 * acc == ... holds for two values there).
                var tri = $"acc == {a} {s} i * (i - {TvSyntax.Literal(1, t)}) / {two}";
                sb.Append($"for ({ty} i = {zero}; i < x; i++) {{ Spec.LoopInvariant(i >= {zero} && i <= x && {tri}, \"triangle\"); Spec.Decreases(x - i, \"i rises to x\"); acc = acc {s} i; }}");
                break;
            case TvLoopShape.Alternating:
                sb.Append($"for ({ty} i = {zero}; i < x; i++) {{ Spec.LoopInvariant(i >= {zero} && i <= x && acc == {a} {s} (i % {two} == {zero} ? {zero} : {k}), \"alternates\"); Spec.Decreases(x - i, \"i rises to x\"); if (i % {two} == {zero}) {{ acc = acc {s} {k}; }} else {{ acc = acc {o} {k}; }} }}");
                break;
            default:
                sb.Append($"{ty} i = {zero}; do {{ Spec.LoopInvariant(i >= {zero} && i < x && acc == {a} {s} i * {k}, \"n steps\"); Spec.Decreases(x - i, \"i rises to x\"); acc = acc {s} {k}; i++; }} while (i < x);");
                break;
        }

        return sb.ToString();
    }
}

// ----- Enums ------------------------------------------------------------------------------------------------------

/// <summary>An enum declaration: its underlying type, whether it is closed (<c>[Verifiable]</c>) or open, and whether it is <c>[Flags]</c>.</summary>
public sealed record TvEnum(string Name, string Under, bool Closed, bool Flags, ImmutableArray<(string Name, long Value)> Members)
{
    public string Render(bool verified) =>
        $"{(Flags ? "[System.Flags] " : "")}{(Closed && verified ? "[Verifiable] " : "")}public enum {Name}{(Under == "int" ? "" : " : " + Under)} {{ {string.Join(", ", Members.Select(m => $"{m.Name} = {m.Value}"))} }}";

    public bool Equals(TvEnum? other) => other is not null && Name == other.Name && Under == other.Under && Closed == other.Closed && Flags == other.Flags && Members.SequenceEqual(other.Members);
    public override int GetHashCode() => HashCode.Combine(Name, Under, Closed, Flags, Members.Length);
}

/// <summary>An enum-valued expression.</summary>
public abstract record TvEv
{
    public abstract string Render(TvType t);
    public override string ToString() => Render(TvType.Int);
}

public sealed record TvEvVar(string Name) : TvEv
{
    public override string Render(TvType t) => Name;
}

public sealed record TvEvMember(TvEnum Of, string Member) : TvEv
{
    public override string Render(TvType t) => $"{Of.Name}.{Member}";
}

/// <summary><c>unchecked((E)(e))</c>: a cast of an integer, which may name no member (a closed enum then refuses it where it is used as a value).</summary>
public sealed record TvEvCast(TvEnum Of, TvExpr Operand) : TvEv
{
    public override string Render(TvType t) => $"unchecked(({Of.Name})({Operand.Render(t)}))";
}

public sealed record TvEvCond(TvBool Condition, TvEv Then, TvEv Else) : TvEv
{
    public override string Render(TvType t) => $"({Condition.Render(t)} ? {Then.Render(t)} : {Else.Render(t)})";
}

/// <summary><c>e + k</c> or <c>e - k</c> for a constant <c>k</c>: arithmetic on the enum.</summary>
public sealed record TvEvStep(TvEv Operand, string Op, int K) : TvEv
{
    public override string Render(TvType t) => $"({Operand.Render(t)} {Op} {K})";
}

/// <summary><c>a | b</c>, <c>a &amp; b</c> or <c>a ^ b</c> on a <c>[Flags]</c> enum.</summary>
public sealed record TvEvBit(string Op, TvEv Left, TvEv Right) : TvEv
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>(int)e</c>.</summary>
public sealed record TvEvToInt(TvEv Operand) : TvExpr
{
    public override string Render(TvType t) => $"(({TvSyntax.TypeName(t)})({Operand.Render(t)}))";
}

/// <summary>A switch expression over the members of an enum, with or without a <c>_</c> arm (without one it throws where no arm matches).</summary>
public sealed record TvEvSwitch(TvEv Operand, ImmutableArray<(string Member, TvExpr Value)> Arms, TvEnum Of, TvExpr? Discard) : TvExpr
{
    public override string Render(TvType t)
    {
        var arms = Arms.Select(a => $"{Of.Name}.{a.Member} => {a.Value.Render(t)}").Concat(Discard is null ? [] : [$"_ => {Discard.Render(t)}"]);
        return $"({Operand.Render(t)} switch {{ {string.Join(", ", arms)} }})";
    }

    public bool Equals(TvEvSwitch? other) =>
        other is not null && Operand == other.Operand && Of == other.Of && Discard == other.Discard && Arms.SequenceEqual(other.Arms);

    public override int GetHashCode() => HashCode.Combine(Operand, Of, Arms.Length);
}

/// <summary>A comparison of two enums (<c>==</c>, <c>!=</c>, <c>&lt;</c>, ...) (<c>HasFlag</c> is refused by the analyzer, so it is not generated).</summary>
public sealed record TvEvCmp(string Op, TvEv Left, TvEv Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render(t)} {Op} {Right.Render(t)})";
}

/// <summary><c>E e0 = init;</c></summary>
public sealed record TvEvDecl(string Name, TvEnum Of, TvEv Init) : TvStmt
{
    public override string Render(TvType t) => $"{Of.Name} {Name} = {Init.Render(t)};";
}

// ----- The program ------------------------------------------------------------------------------------------------

/// <summary>
/// A generated method <c>static T M(T x, T y, bool b)</c> of one of the flow kinds: some statements, then a return, with helpers declared in the same
/// class and an enum declared next to it where the kind needs one.
/// </summary>
public sealed record TvFlowProgram(
    TvFlowKind Kind, TvType Type, TvArith Arithmetic, ImmutableArray<TvStmt> Body, TvExpr Result,
    ImmutableArray<TvFlowHelper> Helpers = default, TvEnum? Enum = null)
{
    public ImmutableArray<TvFlowHelper> HelperList => Helpers.IsDefault ? ImmutableArray<TvFlowHelper>.Empty : Helpers;

    /// <summary>True when the method calls a helper or has one that may fail: the analyzer states the helper's own obligations at the helper.</summary>
    public bool HasHelpers => HelperList.Length > 0;

    /// <summary>An ordinary program carrying the same type and mode, used to box inputs, pin them and write the signature.</summary>
    public TvProgram Shell => new(Type, Arithmetic, ImmutableArray<TvStmt>.Empty, new TvLit(0));

    public string RenderDeclarations(bool verified) => Enum is null ? "" : Enum.Render(verified) + Environment.NewLine;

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

    public bool Equals(TvFlowProgram? other) =>
        other is not null && Kind == other.Kind && Type == other.Type && Arithmetic == other.Arithmetic && Enum == other.Enum &&
        HelperList.SequenceEqual(other.HelperList) && Body.SequenceEqual(other.Body) && Result == other.Result;

    public override int GetHashCode() => HashCode.Combine(Kind, Type, Arithmetic, Body.Length, Result);

    public override string ToString() =>
        $"{Kind} {RenderDeclarations(false).Trim()} {string.Concat(HelperList.Select(h => h.RenderVerified(Type) + " "))}[{Arithmetic}] {Shell.Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}
