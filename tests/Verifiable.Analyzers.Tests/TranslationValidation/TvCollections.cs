using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>The four immutable collections of <c>int</c> that the collection programs use.</summary>
public enum TvCollKind
{
    Array,
    List,
    Dict,
    Set
}

internal static class TvCollSyntax
{
    public static string TypeName(TvCollKind k) =>
        k switch
        {
            TvCollKind.Array => "ImmutableArray<int>",
            TvCollKind.List => "ImmutableList<int>",
            TvCollKind.Dict => "ImmutableDictionary<int, int>",
            _ => "ImmutableHashSet<int>"
        };

    public static string Factory(TvCollKind k) =>
        k switch
        {
            TvCollKind.Array => "ImmutableArray",
            TvCollKind.List => "ImmutableList",
            TvCollKind.Dict => "ImmutableDictionary",
            _ => "ImmutableHashSet"
        };

    /// <summary>The size member: <c>Length</c> for an array, <c>Count</c> for the rest.</summary>
    public static string SizeMember(TvCollKind k) => k == TvCollKind.Array ? "Length" : "Count";

    public static string BoxName(TvCollKind k) => "Box" + k.ToString()[0];

    public static string BoxDeclaration(TvCollKind k) => $"public readonly record struct {BoxName(k)}({TypeName(k)} Items);";
}

/// <summary>A collection-valued expression.</summary>
public abstract record TvColl(TvCollKind Kind)
{
    public abstract string Render();
    public override string ToString() => Render();
}

public sealed record TvCollVar(TvCollKind Of, string Name) : TvColl(Of)
{
    public override string Render() => Name;
}

public sealed record TvCollEmpty(TvCollKind Of) : TvColl(Of)
{
    public override string Render() => $"{TvCollSyntax.TypeName(Of)}.Empty";
}

/// <summary><c>ImmutableList.Create&lt;int&gt;(a, b)</c> (an array, a list, or a set of one item).</summary>
public sealed record TvCollCreate(TvCollKind Of, ImmutableArray<TvExpr> Items) : TvColl(Of)
{
    public override string Render() =>
        $"{TvCollSyntax.Factory(Of)}.Create<int>({string.Join(", ", Items.Select(i => i.Render(TvType.Int)))})";

    public bool Equals(TvCollCreate? other) => other is not null && Of == other.Of && Items.SequenceEqual(other.Items);
    public override int GetHashCode() => HashCode.Combine(Of, Items.Length);
}

/// <summary>A collection expression <c>[a, b]</c>. It needs the declared type of a local, so it is only a local's initializer.</summary>
public sealed record TvCollLiteral(TvCollKind Of, ImmutableArray<TvExpr> Items) : TvColl(Of)
{
    public override string Render() => $"[{string.Join(", ", Items.Select(i => i.Render(TvType.Int)))}]";

    public bool Equals(TvCollLiteral? other) => other is not null && Of == other.Of && Items.SequenceEqual(other.Items);
    public override int GetHashCode() => HashCode.Combine(Of, Items.Length);
}

/// <summary><c>src.Add(a)</c>, <c>src.SetItem(i, v)</c>, <c>src.RemoveAt(i)</c>, <c>src.Insert(i, v)</c> or <c>src.Remove(a)</c>.</summary>
public sealed record TvCollOp(TvCollKind Of, TvColl Source, string Op, ImmutableArray<TvExpr> Args) : TvColl(Of)
{
    public override string Render() => $"{Source.Render()}.{Op}({string.Join(", ", Args.Select(a => a.Render(TvType.Int)))})";

    public bool Equals(TvCollOp? other) =>
        other is not null && Of == other.Of && Source == other.Source && Op == other.Op && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => HashCode.Combine(Of, Source, Op, Args.Length);
}

/// <summary><c>src.AddRange(items)</c>: an array or a list, with the items of an array or a list (#202).</summary>
public sealed record TvCollAddRange(TvCollKind Of, TvColl Source, TvColl Items) : TvColl(Of)
{
    public override string Render() => $"{Source.Render()}.AddRange({Items.Render()})";
}

/// <summary><c>src.ToImmutableArray()</c>, <c>src.ToImmutableList()</c>, <c>ImmutableArray.CreateRange(src)</c> or <c>ImmutableList.CreateRange(src)</c> (#202).</summary>
public sealed record TvCollConvert(TvCollKind Of, TvColl Source, bool ViaCreateRange) : TvColl(Of)
{
    public override string Render() =>
        ViaCreateRange
            ? $"{TvCollSyntax.Factory(Of)}.CreateRange({Source.Render()})"
            : $"{Source.Render()}.{(Of == TvCollKind.Array ? "ToImmutableArray" : "ToImmutableList")}()";
}

/// <summary><c>a.Union(b)</c> and the rest of the set algebra on two sets, or <c>d.SetItems(e)</c> on two dictionaries (#202).</summary>
public sealed record TvCollBulk(TvCollKind Of, TvColl Source, string Op, TvColl Other) : TvColl(Of)
{
    public override string Render() => $"{Source.Render()}.{Op}({Other.Render()})";
}

/// <summary><c>a.IsSubsetOf(b)</c> and the other set comparisons on two sets (#202).</summary>
public sealed record TvSetCompare(TvColl Source, string Op, TvColl Other) : TvBool
{
    public override string Render(TvType t) => $"{Source.Render()}.{Op}({Other.Render()})";
}

/// <summary><c>(d.TryGetValue(k, out var v) ? v : -9)</c> (#202).</summary>
public sealed record TvDictTryGet(TvColl Source, TvExpr Key, string Name) : TvExpr
{
    public override string Render(TvType t) => $"({Source.Render()}.TryGetValue({Key.Render(t)}, out var {Name}) ? {Name} : (-9))";
}

/// <summary>
/// A stack or a queue built from <c>Empty</c> by <c>Push</c>/<c>Pop</c> (<c>Enqueue</c>/<c>Dequeue</c>), then read: <c>Peek()</c>, or
/// <c>IsEmpty</c> as 1 or 0 (#202). A pop of an empty one throws.
/// </summary>
public sealed record TvStackQueue(bool Queue, ImmutableArray<TvExpr?> Pushes, bool ReadEmpty) : TvExpr
{
    public override string Render(TvType t)
    {
        var sb = new StringBuilder(Queue ? "ImmutableQueue<int>.Empty" : "ImmutableStack<int>.Empty");
        foreach (var p in Pushes)
        {
            sb.Append(p is null ? (Queue ? ".Dequeue()" : ".Pop()") : $".{(Queue ? "Enqueue" : "Push")}({p.Render(t)})");
        }

        return ReadEmpty ? $"({sb}.IsEmpty ? 1 : 0)" : $"{sb}.Peek()";
    }

    public bool Equals(TvStackQueue? other) => other is not null && Queue == other.Queue && ReadEmpty == other.ReadEmpty && Pushes.SequenceEqual(other.Pushes);
    public override int GetHashCode() => HashCode.Combine(Queue, ReadEmpty, Pushes.Length);
}

/// <summary>An <c>ImmutableSortedSet&lt;int&gt;</c> built from <c>Empty</c> by <c>Add</c> and <c>Remove</c>, then <c>Min</c>, <c>Max</c> or <c>Count</c> (#202).</summary>
public sealed record TvSortedSet(ImmutableArray<(bool Add, TvExpr Item)> Steps, string Terminal) : TvExpr
{
    public override string Render(TvType t) =>
        "ImmutableSortedSet<int>.Empty" + string.Concat(Steps.Select(s => $".{(s.Add ? "Add" : "Remove")}({s.Item.Render(t)})")) + "." + Terminal;

    public bool Equals(TvSortedSet? other) => other is not null && Terminal == other.Terminal && Steps.SequenceEqual(other.Steps);
    public override int GetHashCode() => HashCode.Combine(Terminal, Steps.Length);
}

/// <summary><c>c.IndexOf(a)</c> or <c>c.LastIndexOf(a)</c> on an array or a list (#202).</summary>
public sealed record TvCollSearch(TvColl Source, string Op, TvExpr Item) : TvExpr
{
    public override string Render(TvType t) => $"{Source.Render()}.{Op}({Item.Render(t)})";
}

public sealed record TvCollCond(TvCollKind Of, TvBool Condition, TvColl Then, TvColl Else) : TvColl(Of)
{
    public override string Render() => $"({Condition.Render(TvType.Int)} ? {Then.Render()} : {Else.Render()})";
}

/// <summary><c>c.Length</c> or <c>c.Count</c>.</summary>
public sealed record TvCollSize(TvColl Source) : TvExpr
{
    public override string Render(TvType t) => $"{Source.Render()}.{TvCollSyntax.SizeMember(Source.Kind)}";
}

/// <summary><c>c[i]</c> on an array, a list, or a dictionary (by key).</summary>
public sealed record TvCollIndex(TvColl Source, TvExpr Index) : TvExpr
{
    public override string Render(TvType t) => $"{Source.Render()}[{Index.Render(t)}]";
}

/// <summary>One step of a LINQ pipeline: <c>Where(v =&gt; v &gt; k)</c> or <c>Select(v =&gt; v + k)</c>.</summary>
public sealed record TvLinqStep(string Name, string Op, TvExpr Operand)
{
    public string Lambda() => Op == "id" ? "v => v" : $"v => v {Op} {Operand.Render(TvType.Int)}";

    /// <summary>A step with a lambda (<c>Where</c>, <c>Select</c>), with a value (<c>Take(k)</c>, <c>Append(a)</c>, #202), or with none (<c>Reverse()</c>).</summary>
    public string Render() =>
        Op switch
        {
            "value" => $"{Name}({Operand.Render(TvType.Int)})",
            "none" => $"{Name}()",
            _ => $"{Name}({Lambda()})"
        };
}

/// <summary>A LINQ query over a list, array or set, ending in <c>Count</c>, <c>Any</c> or <c>All</c>, with or without a predicate.</summary>
public sealed record TvQuery(TvColl Source, ImmutableArray<TvLinqStep> Steps, string Terminal, TvLinqStep? Predicate, TvExpr? Index = null)
{
    public string Render()
    {
        var sb = new StringBuilder(Source.Render());
        foreach (var s in Steps)
        {
            sb.Append('.').Append(s.Render());
        }

        sb.Append('.').Append(Terminal).Append('(').Append(Index?.Render(TvType.Int) ?? Predicate?.Lambda() ?? "").Append(')');
        return sb.ToString();
    }

    public bool Equals(TvQuery? other) =>
        other is not null && Source == other.Source && Steps.SequenceEqual(other.Steps) && Terminal == other.Terminal && Predicate == other.Predicate &&
        Index == other.Index;

    public override int GetHashCode() => HashCode.Combine(Source, Steps.Length, Terminal);
}

/// <summary>A query that ends in <c>Count</c>: an int.</summary>
public sealed record TvQueryInt(TvQuery Query) : TvExpr
{
    public override string Render(TvType t) => Query.Render();
}

/// <summary>A query that ends in <c>Any</c> or <c>All</c>: a bool.</summary>
public sealed record TvQueryBool(TvQuery Query) : TvBool
{
    public override string Render(TvType t) => Query.Render();
}

/// <summary><c>c.IsEmpty</c>.</summary>
public sealed record TvCollIsEmpty(TvColl Source) : TvBool
{
    public override string Render(TvType t) => $"{Source.Render()}.IsEmpty";
}

/// <summary><c>c.Contains(a)</c>, or <c>c.ContainsKey(a)</c> on a dictionary.</summary>
public sealed record TvCollContains(TvColl Source, TvExpr Item) : TvBool
{
    public override string Render(TvType t) =>
        $"{Source.Render()}.{(Source.Kind == TvCollKind.Dict ? "ContainsKey" : "Contains")}({Item.Render(t)})";
}

/// <summary><c>p is null</c> for a reference collection, <c>p.IsDefault</c> for an array.</summary>
public sealed record TvCollNullTest(TvCollKind Of, string Name) : TvBool
{
    public override string Render(TvType t) => Of == TvCollKind.Array ? $"{Name}.IsDefault" : $"({Name} is null)";
}

/// <summary>
/// <c>a == b</c> or <c>a != b</c> written directly on two collections. .NET compares them by reference (an array by its
/// underlying array's reference), and the analyzer cannot model that, so it must refuse the program.
/// </summary>
public sealed record TvCollEq(string Op, TvColl Left, TvColl Right) : TvBool
{
    public override string Render(TvType t) => $"({Left.Render()} {Op} {Right.Render()})";
}

/// <summary>
/// <c>new BoxL(a) == new BoxL(b)</c>: a record struct that holds the collection. The analyzer models this equality, and must treat
/// two collections built apart as different objects.
/// </summary>
public sealed record TvCollBoxEq(string Op, TvColl Left, TvColl Right) : TvBool
{
    public override string Render(TvType t)
    {
        var box = TvCollSyntax.BoxName(Left.Kind);
        var (l, r) = ($"new {box}({Left.Render()})", $"new {box}({Right.Render()})");
        return Op == "Equals" ? $"{l}.Equals({r})" : $"({l} {Op} {r})";
    }
}

/// <summary>Verbatim C# of a construct the analyzer must refuse (an unmodelled member or a comparer).</summary>
public sealed record TvRaw(string Text) : TvExpr
{
    public override string Render(TvType t) => Text;
}

/// <summary><c>ImmutableList&lt;int&gt; c = init;</c></summary>
public sealed record TvCollDecl(string Name, TvColl Init) : TvStmt
{
    public override string Render(TvType t) => $"{TvCollSyntax.TypeName(Init.Kind)} {Name} = {Init.Render()};";
}

/// <summary>A collection parameter: its kind and whether its type is annotated <c>?</c> (an array is a struct: it may be <c>default</c>).</summary>
public sealed record TvCollParam(string Name, TvCollKind Kind, bool Nullable)
{
    public string Render() =>
        $"{TvCollSyntax.TypeName(Kind)}{(Nullable && Kind != TvCollKind.Array ? "?" : "")} {Name}";
}

/// <summary>What a collection parameter holds in one run.</summary>
public enum TvCollShape
{
    Items,
    Null,
    Default
}

/// <summary>The value of a collection parameter: <c>Keys</c> are the items (the keys of a dictionary), <c>Values</c> its values.</summary>
public sealed record TvCollArg(TvCollShape Shape, ImmutableArray<int> Keys, ImmutableArray<int> Values)
{
    public static readonly TvCollArg Null = new(TvCollShape.Null, [], []);
    public static readonly TvCollArg Default = new(TvCollShape.Default, [], []);

    /// <summary>The runtime object to pass in.</summary>
    public object? Build(TvCollParam p) =>
        Shape switch
        {
            TvCollShape.Null => null,
            TvCollShape.Default => default(ImmutableArray<int>),
            _ => p.Kind switch
            {
                TvCollKind.Array => ImmutableArray.CreateRange(Keys),
                TvCollKind.List => ImmutableList.CreateRange(Keys),
                TvCollKind.Set => ImmutableHashSet.CreateRange(Keys),
                _ => ImmutableDictionary.CreateRange(Keys.Zip(Values, (k, v) => new KeyValuePair<int, int>(k, v)))
            }
        };

    /// <summary>The pin that tells the analyzer what the parameter holds.</summary>
    public string Pin(TvCollParam p)
    {
        if (Shape == TvCollShape.Null)
        {
            return $"{p.Name} is null";
        }

        if (Shape == TvCollShape.Default)
        {
            return $"{p.Name}.IsDefault";
        }

        var parts = new List<string>();
        if (p.Kind == TvCollKind.Array)
        {
            parts.Add($"!{p.Name}.IsDefault");
        }
        else if (p.Nullable)
        {
            parts.Add($"{p.Name} is not null");
        }

        // A set or dictionary passed in may use any comparer (#267): the pin states the default ones, which CreateRange gives.
        if (p.Kind is TvCollKind.Set or TvCollKind.Dict)
        {
            parts.Add($"{p.Name}.KeyComparer == EqualityComparer<int>.Default");
        }

        if (p.Kind == TvCollKind.Dict)
        {
            parts.Add($"{p.Name}.ValueComparer == EqualityComparer<int>.Default");
        }

        parts.Add($"{p.Name}.{TvCollSyntax.SizeMember(p.Kind)} == {Keys.Length}");
        for (var i = 0; i < Keys.Length; i++)
        {
            parts.Add(p.Kind switch
            {
                TvCollKind.Array or TvCollKind.List => $"{p.Name}[{i}] == {Lit(Keys[i])}",
                TvCollKind.Set => $"{p.Name}.Contains({Lit(Keys[i])})",
                _ => $"{p.Name}.ContainsKey({Lit(Keys[i])}) && {p.Name}[{Lit(Keys[i])}] == {Lit(Values[i])}"
            });
        }

        // The count of a set or dictionary does not tell the model which other keys are absent, so the keys a program can
        // look up (small values) are pinned absent too (#202: TryGetValue and the set algebra read them).
        if (p.Kind is TvCollKind.Set or TvCollKind.Dict)
        {
            for (var k = AbsentFrom; k <= AbsentTo; k++)
            {
                if (!Keys.Contains(k))
                {
                    parts.Add($"!{p.Name}.{(p.Kind == TvCollKind.Set ? "Contains" : "ContainsKey")}({Lit(k)})");
                }
            }
        }

        return string.Join(" && ", parts);
    }

    private const int AbsentFrom = -6;
    private const int AbsentTo = 12;

    private static string Lit(int v) => v < 0 ? $"({v.ToString(CultureInfo.InvariantCulture)})" : v.ToString(CultureInfo.InvariantCulture);

    public override string ToString() =>
        Shape switch
        {
            TvCollShape.Null => "null",
            TvCollShape.Default => "default",
            _ => "[" + string.Join(", ", Keys.Select((k, i) => Values.IsEmpty ? k.ToString(CultureInfo.InvariantCulture) : $"{k}:{Values[i]}")) + "]"
        };

    public bool Equals(TvCollArg? other) =>
        other is not null && Shape == other.Shape && Keys.SequenceEqual(other.Keys) && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Shape, Keys.Length);
}

/// <summary>One set of arguments of a collection program.</summary>
public sealed record TvCollInput(int X, int Y, bool B, ImmutableArray<TvCollArg> Args)
{
    public override string ToString() => $"x={X}, y={Y}, b={(B ? "true" : "false")}, args=({string.Join("; ", Args)})";

    public bool Equals(TvCollInput? other) => other is not null && X == other.X && Y == other.Y && B == other.B && Args.SequenceEqual(other.Args);
    public override int GetHashCode() => HashCode.Combine(X, Y, B, Args.Length);
}

/// <summary>
/// A generated method <c>static int M(int x, int y, bool b, ImmutableList&lt;int&gt;? p0, ...)</c> over immutable collections:
/// some statements, then a return. All of its integers are small, so nothing overflows.
/// </summary>
public sealed record TvCollProgram(
    TvArith Arithmetic, ImmutableArray<TvCollParam> Params, ImmutableArray<TvStmt> Body, TvExpr Result, bool Refusal)
{
    /// <summary>True when the program uses a construct the analyzer must refuse (VER101), so it is never proved.</summary>
    public bool ExpectsRefusal() => Refusal || TvTree.Contains<TvCollEq>(this);

    /// <summary>True when the check allows the analyzer to be imprecise (it may refuse or be unable to tell, but must not prove a falsehood).</summary>
    public bool Lenient() => ExpectsRefusal() || TvTree.Contains<TvCollBoxEq>(this);

    public string Signature(string name) =>
        $"public static int {name}(int x, int y, bool b{string.Concat(Params.Select(p => ", " + p.Render()))})";

    public string RenderBody(string indent)
    {
        var sb = new StringBuilder();
        foreach (var s in Body)
        {
            sb.Append(indent).AppendLine(s.Render(TvType.Int));
        }

        sb.Append(indent).Append("return ").Append(Result.Render(TvType.Int)).AppendLine(";");
        return sb.ToString();
    }

    /// <summary>The record structs that hold a collection, for the kinds the body compares through one.</summary>
    public string RenderDeclarations()
    {
        var body = RenderBody("");
        return string.Concat(Enum.GetValues<TvCollKind>()
            .Where(k => body.Contains($"new {TvCollSyntax.BoxName(k)}(", StringComparison.Ordinal))
            .Select(k => TvCollSyntax.BoxDeclaration(k) + Environment.NewLine));
    }

    public const string Usings =
        "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\n";

    public bool Equals(TvCollProgram? other) =>
        other is not null && Arithmetic == other.Arithmetic && Refusal == other.Refusal && Params.SequenceEqual(other.Params) &&
        Body.SequenceEqual(other.Body) && Result == other.Result;

    public override int GetHashCode() => HashCode.Combine(Arithmetic, Params.Length, Body.Length, Result);

    public override string ToString() =>
        $"{(Arithmetic == TvArith.Default ? "" : $"[{Arithmetic}Arithmetic] ")}{Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}
