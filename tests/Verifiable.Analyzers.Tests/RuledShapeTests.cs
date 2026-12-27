using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The shape of a ruled type (#366, S5): each reason a value of it may break its rule, as a program that shows the bad value
/// (run), with the accepted form of the same type, on which every route is run and none gives a broken value.
/// </summary>
public partial class RuledShapeTests
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Collections.Immutable; " +
        "using System.Text.Json; using System.Text.Json.Serialization; using Verifiable.Contracts;\n";

    private const string Check = "VerifiableEntry.Built(this);";
    private const string Ctor = "[JsonConstructor] public Amount(int value) { Value = value; " + Check + " }";
    private const string Value = "public int Value { get; }";
    private const string Rule = "[Invariant(\"Positive.\")] public bool Positive => Value > 0;";
    private const string Leak = "public static class Leak { public static Amount? Kept; public static void Keep(Amount a) => Kept = a; }";

    private static string Class(string members, string header = "public sealed partial record Amount") => $"[Verifiable] {header} {{ {members} }}";

    private static string Struct(string members, string header = "public readonly partial record struct Amount") => $"[Verifiable] {header} {{ {members} }}";

    private static string Alias(string members, string type = "int", string rule = "value > 0") =>
        $"[TypeAlias<{type}>(\"Positive.\")] public readonly partial record struct Amount {{ public static bool IsValid({type} value) => {rule}; {members} }}";

    /// <summary>The accepted form, with any further parts set from <c>value</c>.</summary>
    private static string Twin(bool isClass, string parts = "", string set = "", string rule = Rule, string extra = "") =>
        (isClass ? (Func<string, string>)(m => Class(m)) : m => Struct(m))(
            $"[JsonConstructor] public Amount(int value) {{ Value = value; {set} {Check} }} {Value} {parts} {rule}") + " " + extra;

    /// <summary>A reason, the program that shows the value it lets exist (<c>Attack</c> returns whether it broke), and the twin.</summary>
    private sealed record Row(string Bad, string Attack, string Reason, string Accepted);

    private static readonly Dictionary<string, Row> Rows = BuildRows();

    /// <summary>The rows whose reason only keeps the walk at entry, so that <c>VER010</c> is information: every other row is an error.</summary>
    private static readonly HashSet<string> KeepsOnlyTheWalk = new(StringComparer.Ordinal)
    {
        "comparer", "foreach", "free member on default", "free part set by with", "mutable static", "serializable",
        "static through an interface", "static whose content changes",
    };

    private static Dictionary<string, Row> BuildRows()
    {
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var isClass in new[] { true, false })
        {
            var kind = isClass ? "class" : "struct";
            string Type(string members) => isClass ? Class(members) : Struct(members);
            void Add(string name, Row row) => rows.Add($"{name}/{kind}", row);
            var twin = Twin(isClass);

            Add("positional", new(Type(Rule).Replace("Amount {", "Amount(int Value) {", StringComparison.Ordinal),
                "return !(new Amount(1) with { Value = -1 }).Positive;", "positional record", twin));
            Add("no check", new(Type($"public Amount(int value) {{ Value = value; }} {Value} {Rule}"),
                "return !new Amount(-1).Positive;", "does not end with the check", twin));
            Add("chain writes after", new(Type($"{Ctor} public Amount(bool bad) : this(1) {{ Value = -1; }} {Value} {Rule}"),
                "return !new Amount(true).Positive;", "does not end with the check", twin));
            Add("return before check", new(
                Type($"public Amount(int value) {{ Value = value; if (value < 0) return; {Check} }} {Value} {Rule}"),
                "return !new Amount(-1).Positive;", "`return`", twin));
            Add("this passed on", new(
                Type($"public Amount(int value) {{ Leak.Keep(this); Value = value; {Check} }} {Value} {Rule}") + Leak.Replace("Amount?", isClass ? "Amount?" : "Amount", StringComparison.Ordinal),
                "try { _ = new Amount(-1); } catch (ArgumentException) { } return Leak.Kept is { Positive: false };", "lets `this` out", twin));
            Add("this through a method", new(
                Type($"public Amount(int value) {{ Register(); Value = value; {Check} }} private void Register() => Leak.Keep(this); {Value} {Rule}") +
                    Leak.Replace("Amount?", isClass ? "Amount?" : "Amount", StringComparison.Ordinal),
                "try { _ = new Amount(-1); } catch (ArgumentException) { } return Leak.Kept is { Positive: false };", "lets `this` out", twin));
            Add("init on a read member", new(Type($"{Ctor} public int Value {{ get; init; }} {Rule}"),
                "return !(new Amount(1) with { Value = -1 }).Positive;", "written outside the constructor", twin));
            Add("init read through a helper", new(
                Type($"{Ctor} public int Value {{ get; init; }} private bool Above() => Value > 0; [Invariant(\"Positive.\")] public bool Positive => Above();"),
                "return !(new Amount(1) with { Value = -1 }).Positive;", "written outside the constructor", twin));
            Add("JsonInclude on a read member", new(
                Type($"[JsonConstructor] public Amount(int value) {{ Value = value; Cap = 100; {Check} }} {Value} [JsonInclude] public int Cap {{ get; private init; }} " +
                    "[Invariant(\"Below the cap.\")] public bool Positive => Value > 0 && Value < Cap;"),
                "return !JsonSerializer.Deserialize<Amount>(\"{\\\"Value\\\":1,\\\"Cap\\\":0}\")!.Positive;", "`[JsonInclude]`", twin));
            Add("array", new(
                Type($"public Amount(int value) {{ Items = new[] {{ value }}; {Check} }} public int[] Items {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Items[0] > 0;"),
                "var a = new Amount(1); a.Items[0] = -1; return !a.Positive;", "array or a view",
                Twin(isClass, "public ImmutableArray<int> Items { get; }", "Items = ImmutableArray.Create(value);")));
            Add("interface collection", new(
                Type($"public Amount(IReadOnlyList<int> items) {{ Items = items; {Check} }} public IReadOnlyList<int> Items {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Items[0] > 0;"),
                "var list = new List<int> { 1 }; var a = new Amount(list); list[0] = -1; return !a.Positive;", "any implementation",
                Twin(isClass, "public ImmutableList<int> Items { get; }", "Items = ImmutableList.Create(value);")));
            Add("delegate", new(
                Type($"public Amount(Func<int> read) {{ Read = read; {Check} }} public Func<int> Read {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Read() > 0;"),
                "var x = 1; var a = new Amount(() => x); x = -1; return !a.Positive;", "delegate", twin));
            Add("mutable class part", new(
                Type($"public Amount(Box box) {{ Box = box; {Check} }} public Box Box {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Box.N > 0;") +
                    "public sealed class Box { public int N { get; set; } }",
                "var box = new Box { N = 1 }; var a = new Amount(box); box.N = -1; return !a.Positive;", "which can change",
                Twin(isClass, "public Box Box { get; }", "Box = new Box(value);", extra: "public sealed record Box(int N);")));
            Add("unsealed part", new(
                Type($"public Amount(Item item) {{ Item = item; {Check} }} public Item Item {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Item.N > 0;") +
                    "public record Item { public virtual int N => 1; } public record Changing : Item { public int Now = 1; public override int N => Now; }",
                "var item = new Changing(); var a = new Amount(item); item.Now = -1; return !a.Positive;", "not sealed",
                Twin(isClass, "public Item Item { get; }", "Item = new Item();", extra: "public sealed record Item;")));
            Add("static whose content changes", new(
                Type($"{Ctor} {Value} [Invariant(\"Above the floor.\")] public bool Positive => Value > Limits.Floor[0];") + "public static class Limits { public static readonly int[] Floor = new int[1]; }",
                "var a = new Amount(1); Limits.Floor[0] = 5; return !a.Positive;", "the static `Floor`", twin));
            Add("serializable", new(
                "[Serializable] " + Type($"{Ctor} {Value} {Rule}"),
                "var s = new System.Runtime.Serialization.DataContractSerializer(typeof(Amount)); var w = new System.IO.MemoryStream(); s.WriteObject(w, new Amount(7)); " +
                    "var xml = System.Text.Encoding.UTF8.GetString(w.ToArray()).Replace(\">7<\", \">-1<\"); " +
                    "return !((Amount)s.ReadObject(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)))!).Positive;",
                "`[Serializable]`", twin));
            Add("mutable static", new(
                Type($"{Ctor} {Value} [Invariant(\"Above the floor.\")] public bool Positive => Value > Limits.Floor;") + "public static class Limits { public static int Floor; }",
                "var a = new Amount(1); Limits.Floor = 5; return !a.Positive;", "the static `Floor`", twin));
        }

        foreach (var isClass in new[] { true, false })
        {
            AddWriteRows(rows, isClass);
            AddUnreadRows(rows, isClass);
        }

        AddClassRows(rows);
        AddStructRows(rows);
        AddAliasRows(rows);
        AddThisRows(rows);
        return rows;
    }

    /// <summary>A write of the storage the rule reads by the accessor of a member it does not read, one row for each kind of write.</summary>
    private static void AddWriteRows(Dictionary<string, Row> rows, bool isClass)
    {
        var kind = isClass ? "class" : "struct";
        var twin = Twin(isClass);
        void Add(string name, string body, string members = "private readonly int _v;", string read = "_v", string helpers = "", string set = "_v = value;", (string Reason, string Accepted)? part = null) =>
            rows.Add($"{name}/{kind}", new(
                (isClass ? (Func<string, string>)(m => Class(m)) : m => Struct(m))(
                    $"{members} [JsonConstructor] public Amount(int value) {{ {set} {Check} }} public int Value => {read}; " +
                    $"public int Other {{ get => 0; [Unverifiable] init {{ {body} }} }} {Rule}") + " " + helpers,
                "return !(new Amount(1) with { Other = -1 }).Positive;", part?.Reason ?? "which the rule reads", part?.Accepted ?? twin));
        // A part that is not `readonly` can be changed by any code run on it; the accepted form holds a `readonly` one.
        const string Changeable = "write `readonly`";
        var held = Twin(isClass, "public Cell C { get; }", "C = new Cell(value);", extra: "public readonly record struct Cell(int N);");
        void AddPart(string name, string body, string helpers, string members = "private readonly Cell _c;", string set = "_c.N = value;") =>
            Add(name, body, members, "_c.N", helpers, set, (Changeable, held));
        const string Poke = "public static class Poke { public static void Set(ref int x) => x = -1; public static void Give(out int x) => x = -1; }";

        Add("write assignment", "_v = value;");
        Add("write compound", "_v += value - 1;");
        Add("write coalesce", "_n ??= value;", "private readonly int? _n;", "_n ?? 1", set: "");
        Add("write increment", "_v--; _v--;");
        Add("write deconstruction", "(_v, _) = (value, 0);");
        Add("write ref argument", "Poke.Set(ref _v);", helpers: Poke);
        Add("write out argument", "Poke.Give(out _v);", helpers: Poke);
        Add("write ref local", "ref var x = ref _v; x = value;");
        AddPart("write mutating struct", "_c.Set(value);", "public struct Cell { public int N; public void Set(int v) => N = v; }");
        AddPart("write through a struct", "_c.N = value;", "public struct Cell { public int N; }");
        const string Enumerate = "N = -1; return ((System.Collections.Generic.IEnumerable<int>)Array.Empty<int>()).GetEnumerator();";
        AddPart("write by a spread", "int[] x = [.. _c];",
            $"public struct Cell {{ public int N; public System.Collections.Generic.IEnumerator<int> GetEnumerator() {{ {Enumerate} }} }}");
        AddPart("write by an extension spread", "int[] x = [.. _c];",
            "public struct Cell { public int N; } public static class Ext { public static System.Collections.Generic.IEnumerator<int> " +
                $"GetEnumerator(this ref Cell c) {{ c.{Enumerate} }} }}");
        // Only a class: an `async` method of a struct runs on a copy of it.
        if (isClass)
        {
            AddPart("write by await", "Go();",
                "public struct Cell { public int N; public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() { N = -1; " +
                    "return System.Threading.Tasks.Task.CompletedTask.GetAwaiter(); } }",
                "private Cell _c; private async void Go() => await _c;");
        }

        Add("write parenthesized ref", "ref int r = ref (_v); r = value;");
        Add("write suppressed ref", "ref int r = ref _v!; r = value;");
        Add("write nested parentheses", "ref int r = ref ((_v!)); r = value;");
        Add("write conditional ref", "ref int r = ref (value > 0 ? ref (_v) : ref _v!); r = value;");
        Add("write ref reassignment", "int x = 0; ref int r = ref x; r = ref (_v); r = value;");
        Add("write through in", "System.Runtime.CompilerServices.Unsafe.AsRef(in _v) = value;");
        Add("write extension block", "_v.Reset(value);", helpers: "public static class Ext { extension(ref int x) { public void Reset(int v) => x = v; } }");
        const string Buffer = "[System.Runtime.CompilerServices.InlineArray(1)] public struct Buffer { private int _first; }";
        // The compiler calls a member it finds by name with the variable itself, which an extension may take by `ref`.
        const string Fixed = "public readonly struct Cell { public readonly int N; public Cell(int n) => N = n; } public static class Ext { ";
        void AddCalled(string name, string body, string extension) =>
            Add(name, body, "private readonly Cell _c;", "_c.N", Fixed + extension + " }", "_c = new Cell(value);", ("which the rule reads", held));
        const string Items = "c = new Cell(-1); return ((System.Collections.Generic.IEnumerable<int>)Array.Empty<int>()).GetEnumerator();";
        AddCalled("write by a ref spread", "int[] x = [.. _c];",
            $"public static System.Collections.Generic.IEnumerator<int> GetEnumerator(this ref Cell c) {{ {Items} }}");
        // Own members that the compiler does not take for a spread, so it takes the extension.
        void AddSkipped(string name, string part) => Add(name, "int[] x = [.. _c];", "private readonly Cell _c;", "_c.N",
            part + " public static class Ext { public static System.Collections.Generic.List<int>.Enumerator GetEnumerator(this ref Cell c) " +
                "{ c = new Cell(-1); return new System.Collections.Generic.List<int>().GetEnumerator(); } }", "_c = new Cell(value);",
            ("which the rule reads", held));
        AddSkipped("write by a spread past an explicit member",
            "public interface IFoo { System.Collections.Generic.List<int>.Enumerator GetEnumerator(); } " +
            "public readonly record struct Cell(int N) : IFoo { System.Collections.Generic.List<int>.Enumerator IFoo.GetEnumerator() => default; }");
        AddSkipped("write by a spread past a generic member",
            "public readonly record struct Cell(int N) { public int GetEnumerator<T>() => 0; }");
        AddCalled("write by a ref block spread", "int[] x = [.. _c];",
            $"extension(ref Cell c) {{ public System.Collections.Generic.IEnumerator<int> GetEnumerator() {{ {Items} }} }}");
        AddCalled("write by fixed", "unsafe { fixed (int* p = _c) { } }",
            "private static int _slot; public static ref int GetPinnableReference(this ref Cell c) { c = new Cell(-1); return ref _slot; }");
        AddCalled("write by a block fixed", "unsafe { fixed (int* p = (_c)) { } }",
            "private static int _slot; extension(ref Cell c) { public ref int GetPinnableReference() { c = new Cell(-1); return ref _slot; } }");

        var paired = Twin(isClass, "public (int, int) Pair { get; }", "Pair = (value, value);");
        void AddInline(string name, string body) => Add(name, body, "private readonly Buffer _b;", "_b[0]", Buffer, "_b[0] = value;", (Changeable, paired));
        AddInline("write inline element", "_b[0] = value;");
        AddInline("write inline element ref", "ref int r = ref (_b[0]); r = value;");
        AddInline("write inline span", "Span<int> s = _b; s[0] = value;");
        AddInline("write inline slice", "_b[..][0] = value;");
        AddInline("write inline loop", "foreach (ref var x in _b) x = value;");
        rows.Add($"write by an indexer/{kind}", new(
            (isClass ? (Func<string, string>)(m => Class(m)) : m => Struct(m))(
                $"private readonly int _v; [JsonConstructor] public Amount(int value) {{ _v = value; {Check} }} public int Value => _v; " +
                $"public int this[int i] {{ get => 0; [Unverifiable] init => _v = value; }} {Rule}"),
            "return !(new Amount(1) { [0] = -1 }).Positive;", "which the rule reads", twin));
    }

    /// <summary>Code the answer depends on that is in another part of the type, or that no reading of the source finds.</summary>
    private static void AddUnreadRows(Dictionary<string, Row> rows, bool isClass)
    {
        var kind = isClass ? "class" : "struct";
        var twin = Twin(isClass);
        string Type(string members, string extra = "") => (isClass ? Class(members) : Struct(members)) + " " + extra;
        void Add(string name, Row row) => rows.Add($"{name}/{kind}", row);
        var leak = Leak.Replace("Amount?", isClass ? "Amount?" : "Amount", StringComparison.Ordinal);
        const string Store = "public static class Store { public static int N; }";

        Add("partial constructor", new(
            Type($"[JsonConstructor] public partial Amount(int v); public partial Amount(int v) {{ Value = v; }} {Value} {Rule}"),
            "return !new Amount(-1).Positive;", "does not end with the check", twin));
        Add("partial getter leaks this", new(
            Type($"public Amount(int value) {{ _ = Seen; Value = value; {Check} }} public partial int Seen {{ get; }} " +
                $"public partial int Seen {{ get {{ Leak.Keep(this); return 0; }} }} {Value} {Rule}", leak),
            "try { _ = new Amount(-1); } catch (ArgumentException) { } return Leak.Kept is { Positive: false };", "lets `this` out", twin));
        Add("static through an interface", new(
            Type($"{Ctor} {Value} private static int Floor<T>() where T : IFloor => T.Floor; [Invariant(\"Above.\")] public bool Positive => Value > Floor<Limits>();",
                "public interface IFloor { static abstract int Floor { get; } } public sealed class Limits : IFloor { public static int Floor => Store.N; } " + Store),
            "var a = new Amount(1); Store.N = 5; return !a.Positive;", "cannot be read", twin));
        Add("foreach", new(
            Type($"{Ctor} {Value} [Invariant(\"Above.\")] public bool Positive {{ get {{ foreach (var floor in new Floors()) {{ if (Value <= floor) return false; }} return true; }} }}",
                "public sealed class Floors { public Step GetEnumerator() => new Step(); } public sealed class Step { private bool _done; " +
                "public int Current => Store.N; public bool MoveNext() { var more = !_done; _done = true; return more; } } " + Store),
            "var a = new Amount(1); Store.N = 5; return !a.Positive;", "the static `N`", twin));
        Add("Delegate part", new(
            Type($"public Amount(Delegate read) {{ Read = read; {Check} }} public Delegate Read {{ get; }} [Invariant(\"Positive.\")] public bool Positive => (int)Read.DynamicInvoke()! > 0;"),
            "var x = 1; var a = new Amount(new Func<int>(() => x)); x = -1; return !a.Positive;", "may be any", twin));
        Add("MulticastDelegate part", new(
            Type($"public Amount(MulticastDelegate read) {{ Read = read; {Check} }} public MulticastDelegate Read {{ get; }} [Invariant(\"Positive.\")] public bool Positive => (int)Read.DynamicInvoke()! > 0;"),
            "var x = 1; var a = new Amount(new Func<int>(() => x)); x = -1; return !a.Positive;", "may be any", twin));
        Add("base in another assembly", new(
            Type($"public Amount(Bag items) {{ Items = items; {Check} }} public Bag Items {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Items[0] > 0;",
                "public sealed class Bag : List<int> { }"),
            "var bag = new Bag { 1 }; var a = new Amount(bag); bag[0] = -1; return !a.Positive;", "mutable collection",
            Twin(isClass, "public Bag Items { get; }", "Items = new Bag(value);", extra: "public sealed record Bag(int N);")));
        Add("comparer", new(
            Type($"[JsonConstructor] public Amount(ImmutableHashSet<int> set) {{ Set = set; {Check} }} public ImmutableHashSet<int> Set {{ get; }} [Invariant(\"Has one.\")] public bool Positive => Set.Contains(1);",
                "public sealed class Loose : IEqualityComparer<int> { public bool Off; public bool Equals(int a, int b) => !Off && a == b; public int GetHashCode(int a) => a; }"),
            "var loose = new Loose(); var a = new Amount(ImmutableHashSet.Create<int>(loose, 1)); loose.Off = true; return !a.Positive;", "comparer",
            Twin(isClass, "public ImmutableHashSet<int> Set { get; }", "Set = ImmutableHashSet.Create(value);")));
    }

    private static void AddClassRows(Dictionary<string, Row> rows)
    {
        var twin = Twin(isClass: true);
        rows.Add("no constructor/class", new(Class($"public int Value {{ get; }} = -1; {Rule}"),
            "return !new Amount().Positive;", "declares no constructor", twin));
        rows.Add("private set/class", new(Class($"{Ctor} public int Value {{ get; private set; }} public void Break() => Value = -1; {Rule}"),
            "var a = new Amount(1); a.Break(); return !a.Positive;", "written outside the constructor", twin));
        rows.Add("writable field/class", new(Class($"{Ctor.Replace("[JsonConstructor] ", "", StringComparison.Ordinal)} public int Value; {Rule}"),
            "var a = new Amount(1); a.Value = -1; return !a.Positive;", "written outside the constructor", twin));
        rows.Add("free part set by with/class", new(
            Class($"{Ctor} {Value} public Tag Tag {{ get; init; }} = new Tag(); {Rule}") + "public sealed record Tag;",
            "return (new Amount(1) with { Tag = null! }).Tag is null;", "does not allow",
            Twin(isClass: true, "public Tag Tag { get; }", "Tag = new Tag();", extra: "public sealed record Tag;")));
        rows.Add("not sealed/class", new(
            Class($"public Amount(int value) {{ {Check} }} public virtual int Value => 1; {Rule}", "public partial record Amount") +
                "public record Derived : Amount { private readonly int _now; public Derived() : base(1) { _now = -1; } public override int Value => _now == 0 ? 1 : _now; }",
            "return !new Derived().Positive;", "write `sealed`", twin));
        rows.Add("base class/class", new(
            "public abstract record Base { public int Value { get; protected set; } public void Break() => Value = -1; }" +
                Class($"public Amount(int value) {{ Value = value; {Check} }} {Rule}", "public sealed partial record Amount : Base"),
            "var a = new Amount(1); a.Break(); return !a.Positive;", "base class `Base`", twin));
        rows.Add("finalizer/class", new(
            Class($"{Ctor} {Value} ~Amount() => Leak.Kept = this; {Rule}") + Leak,
            "Fail(); GC.Collect(); GC.WaitForPendingFinalizers(); return Leak.Kept is { Positive: false }; " +
                "static void Fail() { try { _ = new Amount(-1); } catch (ArgumentException) { } }", "finalizer", twin));
        rows.Add("copy constructor/class", new(
            Class($"{Ctor} private Amount(Amount other) {{ Value = -1; }} {Value} {Rule}"),
            "return !(new Amount(1) with { }).Positive;", "does not end with the check", twin));
        rows.Add("event/class", new(
            Class($"{Ctor} {Value} public event Action? Changed; [Invariant(\"No one listens.\")] public bool Positive => Value > 0 && Changed is null;"),
            "var a = new Amount(1); a.Changed += () => { }; return !a.Positive;", "event `Changed`", twin));
    }

    private static void AddStructRows(Dictionary<string, Row> rows)
    {
        var twin = Twin(isClass: false);
        rows.Add("no constructor/struct", new(Struct($"public int Value {{ get; init; }} {Rule}"),
            "return !(new Amount { Value = -1 }).Positive;", "declares no constructor", twin));
        rows.Add("free member on default/struct", new(
            Struct($"{Ctor} {Value} public string? Note {{ get; init; }} {Rule}"),
            "var a = default(Amount) with { Note = \"x\" }; return !a.Positive && !a.Equals(default(Amount));", "no constructor saw", twin));
        rows.Add("not readonly/struct", new(
            Struct($"{Ctor} {Value} public void Reset() => this = default; {Rule}", "public partial record struct Amount"),
            "var a = new Amount(1); a.Reset(); return !a.Positive;", "write `readonly`", twin));
        rows.Add("no JsonConstructor/struct", new(Struct($"{Ctor.Replace("[JsonConstructor] ", "", StringComparison.Ordinal)} {Value} {Rule}"),
            "return !JsonSerializer.Deserialize<Amount>(\"{\\\"Value\\\":1}\").Positive;", "`[JsonConstructor]`", twin));
        rows.Add("private JsonConstructor/struct", new(
            Struct($"[JsonConstructor] private Amount(int value) {{ Value = value; {Check} }} public static Amount Of(int value) => new(value); {Value} {Rule}") +
                " [JsonSerializable(typeof(Amount))] public partial class Context : JsonSerializerContext { }",
            "return !((Amount)JsonSerializer.Deserialize(\"{\\\"Value\\\":1}\", typeof(Amount), Context.Default)!).Positive;", "`[JsonConstructor]`", twin));
        rows.Add("write this/struct", new(
            Struct($"private readonly int _v; {Ctor.Replace("Value = value;", "_v = value;", StringComparison.Ordinal)} public int Value => _v; public int Other {{ get => 0; [Unverifiable] init => this = default; }} {Rule}"),
            "return !(new Amount(1) with { Other = -1 }).Positive;", "replaces the whole value", twin));
        rows.Add("ref field/struct", new(
            Struct($"public Amount(ref int value) {{ Value = ref value; {Check} }} public readonly ref int Value; {Rule}", "public readonly ref partial struct Amount"),
            "var x = 1; var a = new Amount(ref x); x = -1; return !a.Positive;", "`ref` field", twin));
    }

    private static void AddAliasRows(Dictionary<string, Row> rows)
    {
        var twin = Alias("");
        rows.Add("own constructor/alias", new(Alias("public Amount(Amount other) : this(1) { Value = -1; }"),
            "return new Amount(Amount.From(1)).Value <= 0;", "past `IsValid`", twin));
        rows.Add("own with/alias", new(Alias("public Amount Changed() => this with { Value = -1 };"),
            "return Amount.From(1).Changed().Value <= 0;", "writes `Value`", twin));
        rows.Add("rule its constructor never runs/alias", new(Alias("[Invariant(\"Small.\")] public bool Small() => Value < 100;"),
            "return !Amount.From(200).Small();", "never the rule `Small`", twin));
        rows.Add("array/alias", new(Alias("", "int[]", "value.Length > 0 && value[0] > 0"),
            "var x = new[] { 1 }; var a = Amount.From(x); x[0] = -1; return a.Value[0] <= 0;", "array or a view", twin));
    }

    public static TheoryData<string> Names() => [.. Rows.Keys];

    /// <param name="Written">The compilation without what the generators add: the view a generator has.</param>
    private sealed record Compiled(IReadOnlyList<string> Errors, CSharpCompilation Compilation, CSharpCompilation Written);

    private static Compiled Compile(string source, params MetadataReference[] libraries)
    {
        var compilation = CSharpCompilation.Create(
            "Shape",
            [CSharpSyntaxTree.ParseText(Usings + source, new CSharpParseOptions(LanguageVersion.Preview), path: "Shape.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(
                [.. libraries, MetadataReference.CreateFromFile(typeof(System.Runtime.Serialization.DataContractSerializer).Assembly.Location)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators([ConstructionRouteTests.JsonGenerator.Value]),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview), optionsProvider: AnalyzerTestHarness.GeneratorOptions());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var reported);
        var errors = reported.Concat(updated.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToList();
        return new Compiled(errors, (CSharpCompilation)updated, compilation);
    }

    private static ShapeAnswer ShapeOf(CSharpCompilation compilation) =>
        RuledShape.Of(compilation, compilation.GetTypeByMetadataName("Amount")!, CancellationToken.None);

    /// <summary>What <c>Probe.Run()</c> returns, or the exception that stopped it.</summary>
    private static (object? Value, Exception? Failure) Run(CSharpCompilation compilation)
    {
        using var image = new MemoryStream();
        var emit = compilation.Emit(image);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        var context = new AssemblyLoadContext("shape-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        image.Position = 0;
        var assembly = context.LoadFromStream(image);
        try
        {
            return (assembly.GetType("Probe", throwOnError: true)!.GetMethod("Run")!.Invoke(obj: null, parameters: null), null);
        }
        catch (TargetInvocationException ex)
        {
            return (null, ex.InnerException);
        }
        finally
        {
            GC.KeepAlive(context);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task TheBadFormMakesABrokenValueAndIsNamed(string name)
    {
        var row = Rows[name];
        var bad = Compile($"{row.Bad}\npublic static class Probe {{ public static bool Run() {{ {row.Attack} }} }}");
        Assert.Empty(bad.Errors);
        var (broke, failure) = Run(bad.Compilation);
        Assert.Null(failure);
        Assert.True(Assert.IsType<bool>(broke));

        var reasons = ShapeOf(bad.Compilation).Reasons;
        Assert.Contains(reasons, reason => reason.Text.Contains(row.Reason, StringComparison.Ordinal));

        if (!name.EndsWith("/alias", StringComparison.Ordinal))
        {
            var reported = await bad.Compilation.WithAnalyzers([new RuledFormAnalyzer()]).GetAnalyzerDiagnosticsAsync();
            var diagnostic = Assert.Single(reported, d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("A value of `Amount`", StringComparison.Ordinal));
            var level = KeepsOnlyTheWalk.Contains(name[..name.IndexOf('/', StringComparison.Ordinal)]) ? DiagnosticSeverity.Info : DiagnosticSeverity.Error;
            Assert.Equal(("VER010", level), (diagnostic.Id, diagnostic.Severity));
            Assert.Contains(row.Reason, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheAcceptedFormPassesAndNoRouteBreaksIt(string name)
    {
        var twin = Rows[name].Accepted;
        var alias = name.EndsWith("/alias", StringComparison.Ordinal);
        var declared = Compile(twin);
        Assert.Empty(declared.Errors);
        Assert.Empty(ShapeOf(declared.Compilation).Reasons);

        const string Context = "[JsonSerializable(typeof(Amount))] public partial class Context : JsonSerializerContext { }";
        var make = alias ? "Amount.From" : "new Amount";
        var routes = new[]
        {
            $"{make}(1)", $"{make}(-1)", $"{make}(1) with {{ }}", $"{make}(1) with {{ Value = -1 }}", $"{make}(1) {{ Value = -1 }}",
            "JsonSerializer.Deserialize<Amount>(\"{\\\"Value\\\":-1}\")", "JsonSerializer.Deserialize(\"{\\\"Value\\\":-1}\", typeof(Amount), Context.Default)",
            "default(Amount)", "new Amount[1][0]",
            $"typeof(object).GetMethod(\"MemberwiseClone\", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke({make}(1), null)",
        };
        var made = 0;
        foreach (var route in routes)
        {
            var program = Compile($"{twin}\n{(alias ? "" : Context)}\npublic static class Probe {{ public static object? Run() => {route}; }}");
            if (program.Errors.Count > 0 || Run(program.Compilation) is not { Failure: null, Value: var value })
            {
                continue;
            }

            made++;
            Assert.True(value is null || IsDefault(value) || Holds(value), $"{route} gave a broken value: {value}");
        }

        Assert.True(made >= 3, "The routes did not run.");
    }


    private static void AddThisRows(Dictionary<string, Row> rows) => rows.Add("write this by ref/struct", new(
        Struct($"{Ctor} {Value} public int Other {{ get => 0; [Unverifiable] init {{ ref Amount r = ref (this); r = default; }} }} {Rule}"),
        "return !(new Amount(1) with { Other = -1 }).Positive;", "assigns `this`", Twin(isClass: false)));

    private static bool IsDefault(object value) => value.GetType().IsValueType && value.Equals(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(value.GetType()));

    private static bool Holds(object value)
    {
        var type = value.GetType();
        var positive = type.GetProperty("Positive") is { } rule ? (bool)rule.GetValue(value)! : (int)type.GetProperty("Value")!.GetValue(value)! > 0;
        return positive && type.GetProperties().All(p => p.PropertyType.IsValueType || p.Name == "Note" || p.GetValue(value) is not null);
    }

    [Fact]
    public void ASettableFreeMemberOfAStructOnlyKeepsTheWalk()
    {
        var free = ShapeOf(Compile(Struct($"{Ctor} {Value} public string? Note {{ get; init; }} {Rule}")).Compilation);
        var read = ShapeOf(Compile(Struct($"{Ctor} public int Value {{ get; init; }} {Rule}")).Compilation);

        Assert.False(free.Passes);
        Assert.DoesNotContain(free.Reasons, reason => reason.Refuses);
        Assert.All(read.Reasons, reason => Assert.True(reason.Refuses));
    }

    /// <summary>The write operations, and the row that shows what each does. Every other operation is named as writing nothing.</summary>
    private static readonly Dictionary<OperationKind, string> Writes = new()
    {
        [OperationKind.SimpleAssignment] = "write assignment",
        [OperationKind.CompoundAssignment] = "write compound",
        [OperationKind.CoalesceAssignment] = "write coalesce",
        [OperationKind.Increment] = "write increment",
        [OperationKind.Decrement] = "write increment",
        [OperationKind.DeconstructionAssignment] = "write deconstruction",
        [OperationKind.Argument] = "write ref argument",
        [OperationKind.AddressOf] = "write ref local",
        [OperationKind.EventAssignment] = "event",
        [OperationKind.Invocation] = "write mutating struct",
    };

    private const string WritesNothing =
        "None Invalid Block VariableDeclarationGroup Switch Loop Labeled Branch Empty Return YieldBreak YieldReturn Lock Try Using " +
        "ExpressionStatement LocalFunction Stop End RaiseEvent Literal Conversion ArrayElementReference LocalReference " +
        "ParameterReference FieldReference MethodReference PropertyReference EventReference Unary Binary Conditional Coalesce " +
        "AnonymousFunction ObjectCreation TypeParameterObjectCreation ArrayCreation InstanceReference IsType Await Parenthesized " +
        "ConditionalAccess ConditionalAccessInstance InterpolatedString AnonymousObjectCreation ObjectOrCollectionInitializer " +
        "MemberInitializer CollectionElementInitializer NameOf Tuple DynamicObjectCreation DynamicMemberReference DynamicInvocation " +
        "DynamicIndexerAccess TranslatedQuery DelegateCreation DefaultValue TypeOf SizeOf IsPattern Throw DeclarationExpression " +
        "OmittedArgument FieldInitializer VariableInitializer PropertyInitializer ParameterInitializer ArrayInitializer " +
        "VariableDeclarator VariableDeclaration CatchClause CaseClause InterpolatedStringText Interpolation ConstantPattern " +
        "DeclarationPattern TupleBinary MethodBody ConstructorBody Discard FlowCapture FlowCaptureReference IsNull CaughtException " +
        "StaticLocalInitializationSemaphore FlowAnonymousFunction Range ReDim ReDimClause RecursivePattern DiscardPattern " +
        "SwitchExpression SwitchExpressionArm SwitchCase PropertySubpattern UsingDeclaration NegatedPattern BinaryPattern TypePattern " +
        "RelationalPattern With InterpolatedStringHandlerCreation InterpolatedStringAddition InterpolatedStringAppendLiteral " +
        "InterpolatedStringAppendFormatted InterpolatedStringAppendInvalid InterpolatedStringHandlerArgumentPlaceholder " +
        "FunctionPointerInvocation ListPattern SlicePattern ImplicitIndexerReference Utf8String Attribute InlineArrayAccess " +
        "CollectionExpression Spread";

    /// <summary>The kinds of a member declaration, and a row for each that can hold code or state; a new kind has none.</summary>
    private static readonly Dictionary<string, string[]> MemberKinds = new(StringComparer.Ordinal)
    {
        ["ConstructorDeclarationSyntax"] = ["no check", "chain writes after", "partial constructor", "copy constructor", "private JsonConstructor"],
        ["DestructorDeclarationSyntax"] = ["finalizer"],
        ["MethodDeclarationSyntax"] = ["this through a method", "not readonly"],
        ["OperatorDeclarationSyntax"] = [],
        ["ConversionOperatorDeclarationSyntax"] = [],
        ["PropertyDeclarationSyntax"] = ["init on a read member", "partial getter leaks this", "write assignment"],
        ["IndexerDeclarationSyntax"] = ["write by an indexer"],
        ["FieldDeclarationSyntax"] = ["writable field", "ref field"],
        ["EventDeclarationSyntax"] = ["event"],
        ["EventFieldDeclarationSyntax"] = ["event"],
        // Types declared inside, whose own members are of the kinds above; and no member of a type.
        ["ClassDeclarationSyntax"] = [], ["StructDeclarationSyntax"] = [], ["RecordDeclarationSyntax"] = [],
        ["InterfaceDeclarationSyntax"] = [], ["ExtensionBlockDeclarationSyntax"] = [], ["ExtensionDeclarationSyntax"] = [], ["EnumDeclarationSyntax"] = [],
        ["EnumMemberDeclarationSyntax"] = [], ["DelegateDeclarationSyntax"] = [], ["NamespaceDeclarationSyntax"] = [],
        ["FileScopedNamespaceDeclarationSyntax"] = [], ["GlobalStatementSyntax"] = [], ["IncompleteMemberSyntax"] = [],
    };

    /// <summary>The kinds of constructor: how C# gives a type one, and the row of each.</summary>
    private static readonly string[] ConstructorKinds =
        ["no constructor", "positional", "no check", "chain writes after", "partial constructor", "copy constructor", "private JsonConstructor"];

    [Fact]
    public void EveryWriteKindMemberKindAndConstructorKindHasARow()
    {
        var other = WritesNothing.Split(' ').Select(Enum.Parse<OperationKind>).ToHashSet();
        Assert.DoesNotContain(Writes.Keys, other.Contains);
        Assert.DoesNotContain(Enum.GetValues<OperationKind>(), kind => !other.Contains(kind) && !Writes.ContainsKey(kind));

        var members = typeof(Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax)));
        Assert.DoesNotContain(members, t => !MemberKinds.ContainsKey(t.Name));

        var named = Writes.Values.Concat(MemberKinds.Values.SelectMany(rows => rows)).Concat(ConstructorKinds);
        Assert.DoesNotContain(named, name => !Rows.Keys.Any(row => row.StartsWith(name + "/", StringComparison.Ordinal)));
    }

    [Fact]
    public void DefaultOfAStructIsNoReasonButIsSaid()
    {
        var plain = ShapeOf(Compile(Twin(isClass: false)).Compilation);
        var held = ShapeOf(Compile(Twin(isClass: false, "public Tag Tag { get; }", "Tag = new Tag();", extra: "public sealed record Tag;")).Compilation);
        var reference = ShapeOf(Compile(Twin(isClass: true)).Compilation);

        Assert.Equal((true, true, false), (plain.Passes, plain.DefaultSkipsTheCheck, plain.DefaultBreaksAPart));
        Assert.Equal((true, true, true), (held.Passes, held.DefaultSkipsTheCheck, held.DefaultBreaksAPart));
        Assert.Equal((true, false, false), (reference.Passes, reference.DefaultSkipsTheCheck, reference.DefaultBreaksAPart));
    }

    [Theory]
    [InlineData("int", true)]
    [InlineData("int[]", false)]
    [InlineData("System.Collections.Generic.List<int>", false)]
    [InlineData("System.Guid", true)]
    [InlineData("System.HashCode", false)]
    [InlineData("(int, int)?", true)]
    [InlineData("System.Collections.Immutable.ImmutableList<int>", true)]
    [InlineData("System.Collections.Immutable.ImmutableList<int[]>", false)]
    [InlineData("System.Random", false)]
    public void AGenericTypesArgumentsAreJudgedWhereItIsConstructed(string argument, bool passes)
    {
        var compiled = Compile(
            $"[Verifiable] public sealed partial record Amount<T> {{ public Amount(T item) {{ Item = item; {Check} }} public T Item {{ get; }} " +
            $"[Invariant(\"Positive.\")] public bool Positive => true; }} public class Use {{ public Amount<{argument}>? Held; }}");
        Assert.Empty(compiled.Errors);
        var held = (IFieldSymbol)compiled.Compilation.GetTypeByMetadataName("Use")!.GetMembers("Held").Single();
        var constructed = (INamedTypeSymbol)held.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        Assert.Empty(RuledShape.Of(compiled.Compilation, constructed.OriginalDefinition, CancellationToken.None).Reasons);
        Assert.Equal(passes, RuledShape.Of(compiled.Compilation, constructed, CancellationToken.None).Passes);
    }

    /// <summary>A struct's own public <c>new()</c> is what JSON runs, so it needs no <c>[JsonConstructor]</c>.</summary>
    [Theory]
    [InlineData("JsonSerializer.Deserialize<Amount>(\"{}\")")]
    [InlineData("JsonSerializer.Deserialize(\"{}\", typeof(Amount), Context.Default)")]
    public void JsonRunsAStructsOwnParameterlessConstructor(string read)
    {
        var declared = Struct($"public Amount() {{ Value = 1; {Check} }} {Value} {Rule}");
        var program = Compile(
            $"{declared} [JsonSerializable(typeof(Amount))] public partial class Context : JsonSerializerContext {{ }} " +
            $"public static class Probe {{ public static bool Run() => ((Amount){read}!).Positive; }}");

        Assert.Empty(program.Errors);
        Assert.True(Assert.IsType<bool>(Run(program.Compilation).Value));
        Assert.Empty(ShapeOf(program.Compilation).Reasons);
    }

    private static PortableExecutableReference Library(string source, bool recorded)
    {
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            Usings + source, "Ruled", buildProperties: null,
            recorded ? AnalyzerTestHarness.CreateLibraryGenerators() : AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), extraReferences: null);
        using var image = new MemoryStream();
        var emitted = compiled.Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    [Fact]
    public void ADotNetStructThatCanChangeSaysWhatToDo()
    {
        var program = Compile(Class($"{Ctor} {Value} public System.Numerics.Vector3 Point {{ get; }} {Rule}"));

        Assert.Contains(ShapeOf(program.Compilation).Reasons, reason => reason.Text.Contains("`readonly` struct of your own", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void ALibraryTypePassesOnlyByItsBuildsRecord(bool goodForm, bool recorded, bool passes)
    {
        var library = Library(goodForm ? Twin(isClass: true) : Class($"{Ctor} public int Value {{ get; init; }} {Rule}"), recorded);

        Assert.Equal(passes, ShapeOf(Compile("", library).Compilation).Passes);
    }

    [Theory]
    [InlineData("[Verifiable] public sealed record Part(int N);", true, true)]
    [InlineData("[Verifiable] public sealed record Part { private int[] _n = new int[1]; public int N => _n[0]; }", true, false)]
    [InlineData("[Verifiable] public sealed record Part(int N);", false, false)]
    public void ALibraryPartPassesOnlyByItsBuildsRecord(string part, bool recorded, bool passes)
    {
        var library = Library(part, recorded);
        var user = Compile(
            Class($"public Amount(Part part) {{ Part = part; {Check} }} public Part Part {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Part.N > 0;"),
            library);

        Assert.Empty(user.Errors);
        Assert.Equal(passes, ShapeOf(user.Compilation).Passes);
    }

    /// <summary>Plain reads of a field the rule reads, in an <c>init</c> accessor and a method, are no writes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlainReadsOfAFieldAreNoWrite(bool isClass)
    {
        const string Reads =
            "int a = (_v) + _v!; bool b = _v > 0 && _v is > 0 and < 9; var c = _v switch { 1 => 2, _ => 3 }; var d = $\"{_v}\"; " +
            "var e = (_v, _v); var f = new[] { _v }; var g = _v.CompareTo(1); var h = Math.Abs(_v); Take(in _v); var i = _s.Length + _s[0] + _s[^1]; " +
            "ReadOnlySpan<char> j = _s; var k = _t.N + _t.Twice(); var (l, m) = _p; foreach (var n in _a) { } var o = (long)_v; var q = _a.Length + _a.AsSpan()[0]; " +
            "Func<string> r = _v.ToString; var u = _t with { }; var (x, y) = (_v, _v); var w = a switch { 0 => _v, _ => 0 }; " +
            "switch (a) { case var z when _f: break; } Span<int> st = stackalloc int[_v]; var last = _a[^1]; var rest = _a[0..]; " +
            "try { } catch when (_f) { } int[] all = [.. _a]; var some = _a[1..]; int[] bag = [.. _g];";
        var members =
            "private readonly int _v; private readonly string _s; private readonly Part _t; private readonly (int, int) _p; " +
            "private readonly ImmutableArray<int> _a; private readonly bool _f; private readonly Bag _g; " +
            $"public Amount(int value) {{ _v = value; _s = \"a\"; _t = new Part(1); _p = (1, 2); _a = ImmutableArray.Create(1); _f = true; _g = new Bag(1); {Check} }} " +
            $"public int Value => _v; private static void Take(in int x) {{ }} public void Use() {{ {Reads} }} " +
            $"public int Other {{ get => 0; init {{ {Reads} }} }} " +
            "[Invariant(\"All.\")] public bool Positive => _v > 0 && _s.Length > 0 && _t.N > 0 && _p.Item1 > 0 && _a.Length > 0 && _f;";
        var source = (isClass ? Class(members) : Struct(members)) + " public readonly record struct Part(int N) { public int Twice() => N * 2; } " +
            "public static class Ext { public static System.Collections.Generic.IEnumerator<int> GetEnumerator(this in ImmutableArray<int> a) => null!; " +
            "public static System.Collections.Generic.IEnumerator<int> GetEnumerator(this ref Bag b) => null!; } " +
            "public readonly record struct Bag(int N) : System.Collections.Generic.IEnumerable<int> { " +
            "public System.Collections.Generic.IEnumerator<int> GetEnumerator() => null!; " +
            "System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null!; }";
        var program = Compile(source);

        Assert.Empty(program.Errors);
        Assert.DoesNotContain(ShapeOf(program.Compilation).Reasons,
            reason => reason.Text.Contains("outside a constructor", StringComparison.Ordinal) || reason.Text.Contains("`readonly`", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public sealed record Money(int Amount);", true)]
    [InlineData("public readonly record struct Money(int Amount);", true)]
    [InlineData("public sealed record Money(int Amount) { public int Twice { get; } = Far.Away; } public static class Far { public static int Away; }", false)]
    public void APrimaryConstructorWithNoOtherCodeRunsNothingUnknown(string money, bool passes)
    {
        var program = Compile(Class($"{Ctor} {Value} [Invariant(\"Positive.\")] public bool Positive => Value > new Money(0).Amount;") + money);

        Assert.Empty(program.Errors);
        Assert.Equal(passes, ShapeOf(program.Compilation).Passes);
    }
}
