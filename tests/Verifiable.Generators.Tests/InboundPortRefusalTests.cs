using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// A port never drops part of its input without a message: a parameter type it cannot carry is VER210 at the parameter
/// (docs/decisions/0012, #363).
/// </summary>
public class InboundPortRefusalTests
{
    private static (Compilation Output, ImmutableArray<Diagnostic> Generator, Diagnostic[] Errors) Compile(string source, params MetadataReference[] extra)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));
        refs.AddRange(extra);
        var compilation = CSharpCompilation.Create(
            "PortRefusal_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "Domain.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
        CSharpGeneratorDriver
            .Create([new TypeAliasGenerator().AsSourceGenerator(), new InboundPortGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return (output, diagnostics, output.GetDiagnostics().Where(static d => d.Severity is DiagnosticSeverity.Error).ToArray());
    }

    private static string Program(string parameterType, string declarations = "", string modifier = "") => $$"""
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;

        namespace Domain;

        {{declarations}}

        public static unsafe class Engine
        {
            [InboundPort]
            public static int Read({{modifier}}{{parameterType}} p) => {{(modifier == "out " ? "p = default" : "0")}};
        }
        """;

    private static Assembly Load(Compilation output)
    {
        using var stream = new MemoryStream();
        var emitted = output.Emit(stream);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
    }

    private static void AssertRefused(string parameterType, string declarations, string modifier, params string[] mentions)
    {
        var (output, diagnostics, errors) = Compile(Program(parameterType, declarations, modifier));
        var refusal = Assert.Single(diagnostics);
        Assert.Equal("VER210", refusal.Id);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Equal("p", refusal.Location.SourceTree!.GetText().ToString(refusal.Location.SourceSpan));
        var message = refusal.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Fix:", message, StringComparison.Ordinal);
        Assert.All(mentions, m => Assert.Contains(m, message, StringComparison.Ordinal));
        Assert.Empty(errors);
        Assert.Null(output.GetTypeByMetadataName("Domain.EnginePort"));
    }

    [Theory]
    [InlineData("int[]", "", "ImmutableArray<")]
    [InlineData("List<int>", "", "ImmutableList<")]
    [InlineData("Dictionary<string, int>", "", "ImmutableDictionary<")]
    [InlineData("HashSet<int>", "", "ImmutableHashSet<")]
    [InlineData("IEnumerable<int>", "", "ImmutableList<")]
    [InlineData("IReadOnlyDictionary<int, int>", "", "ImmutableDictionary<")]
    [InlineData("System.Collections.IEnumerable", "", "ImmutableList<")]
    [InlineData("object", "", "concrete type")]
    [InlineData("dynamic", "", "concrete type")]
    [InlineData("System.Array", "", "ImmutableArray<")]
    [InlineData("System.Uri", "", "record")]
    [InlineData("System.Version", "", "record")]
    [InlineData("System.Numerics.BigInteger", "", "record")]
    [InlineData("(int A, string B)", "", "record")]
    [InlineData("System.Action", "", "record")]
    [InlineData("IThing", "public interface IThing { }", "record")]
    [InlineData("Base", "public abstract class Base { }", "record")]
    [InlineData("Hidden", "public sealed class Hidden { private Hidden() { } }", "constructor")]
    [InlineData("Money", "public sealed class Money { public decimal Amount { get; private set; } }", "constructor")]
    [InlineData("Box", "public sealed class Box { public int Count; }", "Count")]
    [InlineData("Cart", "public sealed class Cart { public int Id { get; init; } public List<int> Items { get; } = new(); }", "Cart.Items")]
    [InlineData("Outer", "public sealed record Outer(ImmutableList<int[]> Rows);", "p.Rows[]")]
    [InlineData("ImmutableList<object>", "", "p[]")]
    [InlineData("ImmutableDictionary<int, List<int>>", "", "p.Value")]
    [InlineData("Result<List<int>, string>", "", "p.Value")]
    [InlineData("Result<int, Exception>", "", "p.Error")]
    [InlineData("int[]?", "", "ImmutableArray<")]
    [InlineData("Shape", "public abstract record Shape { public sealed record Odd(int[] Sides) : Shape; }", "p.Odd.Sides")]
    [InlineData("Money", "public sealed class Money { public string Currency { get; set; } = \"\"; public decimal Amount { get; private set; } }", "Money.Amount")]
    [InlineData("Account", "public sealed class Account { public Account(string owner) { Owner = owner; } public string Owner { get; } public decimal Balance { get; private set; } }", "Account.Balance")]
    [InlineData("Rec", "public sealed record Rec(string Name) { public int Version { get; internal set; } }", "Rec.Version")]
    [InlineData("Fld", "public sealed class Fld { public readonly int Code; public int Id { get; set; } }", "Fld.Code")]
    [InlineData("St", "public struct St { public int A { get; set; } public int B { get; private set; } }", "St.B")]
    [InlineData("Order", "public sealed record Order(string Id) { public ImmutableList<string> Lines { get; private set; } = ImmutableList<string>.Empty; }", "Order.Lines")]
    [InlineData("Seen", "public sealed class Seen { public int Id { get; set; } public readonly HashSet<int> Ids = new(); }", "Seen.Ids")]
    [InlineData("Child", "public class Parent { public int Kept { get; private set; } } public sealed class Child : Parent { public int Id { get; set; } }", "Kept")]
    [InlineData("Result<Money, string>", "public sealed class Money { public string Currency { get; set; } = \"\"; public decimal Amount { get; private set; } }", "Money.Amount")]
    [InlineData("SortedSet<int>", "", "ImmutableSortedSet<int>")]
    [InlineData("SortedDictionary<int, int>", "", "ImmutableSortedDictionary<int, int>")]
    [InlineData("int[,]", "", "ImmutableList<ImmutableList<int>>")]
    [InlineData("List<int[]>", "", "ImmutableList<ImmutableArray<int>>")]
    public void AParameterAPortCannotCarry_IsVER210AtTheParameter(string type, string declarations, string mention) =>
        AssertRefused(type, declarations, "", mention);

    [Theory]
    [InlineData("public sealed record T(int N) { public int Twice => N * 2; }", """{"N":1}""")]
    [InlineData("public sealed class T { private readonly string _name; public T(string label) { _name = label; } public string Name => _name; }", """{"Label":"a"}""")]
    [InlineData("public sealed class T { public T(int balance) { Balance = balance; } public int Balance { get; private set; } }", """{"Balance":1}""")]
    public void StateThatNothingCanChange_OrThatTheRawFormFeeds_IsCarried(string declarations, string json) => AssertCarried("T", declarations, json);

    // ---- private state is not input: a port builds a fresh object through the public constructor and setters ----

    [Theory]
    [InlineData("full property", "public sealed class T { private int _count; public int Count { get => _count; set => _count = value; } }", """{"Count":3}""")]
    [InlineData("guarded init", "public sealed class T { private int _age; public int Age { get => _age; init => _age = value < 0 ? throw new ArgumentException() : value; } }", """{"Age":3}""")]
    [InlineData("lock", "public sealed class T { private readonly object _gate = new(); public int Id { get; init; } public void X() { lock (_gate) { } } }", """{"Id":1}""")]
    [InlineData("Lazy", "public sealed record T(int Id) { private readonly Lazy<string> _text = new(() => \"x\"); public string Text => _text.Value; }", """{"Id":1}""")]
    [InlineData("dictionary memo", "public sealed class T { private readonly Dictionary<int, int> _memo = new(); public T(int id) { Id = id; } public int Id { get; } public int Seen => _memo.Count; }", """{"Id":1}""")]
    [InlineData("hash cache", "public sealed class T { private int? _hash; public int Id { get; init; } public int Hash => _hash ??= Id * 31; }", """{"Id":1}""")]
    [InlineData("cache written in a getter body", "public sealed class T { private List<int>? _all; public int Id { get; init; } public List<int> All { get { _all ??= new() { Id }; return _all; } } }", """{"Id":1}""")]
    [InlineData("override", "public class P { public virtual string Name { get; set; } = \"\"; } public sealed class T : P { public override string Name { get; set; } = \"\"; }", """{"Name":"a"}""")]
    [InlineData("trimmed", "public sealed class T { public T(string name) { Name = name.Trim(); } public string Name { get; set; } }", """{"Name":" a "}""")]
    [InlineData("helper", "public sealed class T { public T(int size) { Init(size); } public int Size { get; private set; } private void Init(int s) => Size = s; }", """{"Size":2}""")]
    [InlineData("base.Code", "public class P { public string Code { get; protected set; } = \"\"; } public sealed class T : P { public T(string code) { base.Code = code; } }", """{"Code":"c"}""")]
    [InlineData("normalised", "public sealed class T { private string _code; public T(string code) { _code = code.ToUpperInvariant(); } public string Code => _code; public void Set(string c) => _code = c; }", """{"Code":"a"}""")]
    [InlineData("field assigned from a parameter", "public sealed class T { private readonly string _name; public T(string label) { _name = label; } public string Name => _name; }", """{"Label":"a"}""")]
    [InlineData("field initialised from a parameter", "public sealed class T(int seed) { private int _n = seed + 1; public int N => _n; public void Add() => _n++; }", """{"Seed":1}""")]
    [InlineData("capture", "public sealed class T(decimal amount) { public decimal Amount => amount; }", """{"Amount":3}""")]
    [InlineData("events", "public sealed class T { public event System.Action? Changed; public int Id { get; init; } public void Raise() => Changed?.Invoke(); }", """{"Id":1}""")]
    [InlineData("mutable object", "public sealed class C { public int N { get; set; } } public sealed class T { private readonly C _c = new(); public int Id { get; init; } public int Count => _c.N; }", """{"Id":1}""")]
    [InlineData("StringBuilder", "public sealed class T { private readonly System.Text.StringBuilder _text = new(); public int Id { get; init; } public string Text => _text.ToString(); }", """{"Id":1}""")]
    [InlineData("struct with a list", "public struct B { public List<int> L; } public sealed class T { private readonly B _bag = new() { L = new() }; public int Id { get; init; } public int Count => _bag.L.Count; }", """{"Id":1}""")]
    [InlineData("a field nothing shows", "public sealed class T { public T(string key) { Key = key; } public string Key { get; } private string? _value; public void Set(string v) => _value = v; public bool Has => _value is not null; }", """{"Key":"k"}""")]
    [InlineData("hidden base property", "public class P { public string Name { get; private set; } = \"\"; public void Rename(string n) => Name = n; } public sealed class T : P { public new string Name { get; init; } = \"\"; }", """{"Name":"a"}""")]
    [InlineData("a string made from a list", "public sealed class T { private readonly List<int> _items = new(); public int Id { get; init; } public string Text => _items.ToString()!; }", """{"Id":1}""")]
    [InlineData("ghost", "public sealed class T { public int Id { get; init; } [Ghost] public int Seen { get; private set; } }", """{"Id":1}""")]
    [InlineData("invariant", "public sealed class T { public int Id { get; init; } [Invariant(\"Holds.\")] public bool Ok { get; } = true; }", """{"Id":1}""")]
    [InlineData("a value made from a private value", "public sealed class T { private readonly DateTime _stamp = DateTime.UnixEpoch; public int Id { get; init; } public DateTime Utc => _stamp.ToUniversalTime(); }", """{"Id":1}""")]
    [InlineData("a hidden member does not count", "public class P { public virtual string Kind { get; } = \"p\"; public int Code; } public sealed class T : P { public override string Kind => \"t\"; public new int Code => 0; public int Id { get; init; } }", """{"Id":1}""")]
    [InlineData("property assigned under another name", "public sealed class T { public T(int id) { Key = id; } public int Key { get; } }", """{"Id":1}""")]
    [InlineData("private set assigned from a parameter", "public sealed class T { public T(int amount) { Balance = amount; } public int Balance { get; private set; } public void Add() => Balance++; }", """{"Amount":1}""")]
    [InlineData("public field assigned from a parameter", "public sealed class T { public readonly int Code; public T(int number) { Code = number; } }", """{"Number":1}""")]
    [InlineData("property initialised from a parameter", "public sealed record T(int N) { public int Twice { get; } = N * 2; }", """{"N":1}""")]
    [InlineData("field initialised", "public sealed class T(int n) { public readonly int Code = n; }", """{"N":1}""")]
    [InlineData("base constructor", "public class P { protected P(int id) { Id = id; } public int Id { get; } } public sealed class T : P { public T(int customerId) : base(customerId) { } }", """{"CustomerId":5}""")]
    [InlineData("this(...)", "public sealed class T { public T(int w, int h) { W = w; H = h; } public T(int side, bool square, int pad) : this(side, side) { } public int W { get; } public int H { get; } }", """{"Side":2}""")]
    [InlineData("named arguments", "public class P { protected P(int x, int y) { X = x; } public int X { get; } } public sealed class T : P { public T(int a) : base(y: 0, x: a) { } }", """{"A":2}""")]
    [InlineData("primary base", "public class P(int amount) { public int Amount { get; } = amount; } public sealed class T(int a) : P(a);", """{"A":2}""")]
    [InlineData("sorted cache", "public sealed class T { private ImmutableList<int>? _sorted; public ImmutableList<int> Items { get; init; } = ImmutableList<int>.Empty; public ImmutableList<int> Sorted => _sorted ??= Items.Sort(); }", """{"Items":[2,1]}""")]
    [InlineData("computed cache", "public sealed class T { private int? _hash; public int Id { get; init; } public int Hash => _hash ??= Compute(); private int Compute() => Id * 31; }", """{"Id":1}""")]
    [InlineData("cache filled by ref", "public sealed class T { private List<int>? _all; public int Id { get; init; } public IReadOnlyList<int> All => System.Threading.LazyInitializer.EnsureInitialized(ref _all, () => new List<int> { Id }); }", """{"Id":1}""")]
    [InlineData("a count and a lazy text", "public sealed class T { private readonly List<int> _items = new(); private readonly Lazy<string> _text = new(() => \"x\"); public int Id { get; init; } public int Count => _items.Count; public string Text => _text.Value; }", """{"Id":1}""")]
    [InlineData("a made when first read list", "public sealed class T { private List<int>? _items; public int Id { get; init; } public List<int> Items => _items ??= new(); public void Add(int x) => Items.Add(x); }", """{"Id":1}""")]
    [InlineData("a cache through a local", "public sealed class T { private int? _h; public int Id { get; init; } public int Hash { get { if (_h is null) { var h = Id * 31; _h = h; } return _h.Value; } } }", """{"Id":1}""")]
    [InlineData("a cache of a captured parameter", "public sealed class T(int n) { private int? _sq; public int N => n; public int Sq => _sq ??= n * n; }", """{"N":3}""")]
    [InlineData("a lookup field", "public sealed class T { private readonly Dictionary<int, string> _names = new() { [1] = \"a\" }; public ImmutableList<int> Ids { get; init; } = ImmutableList<int>.Empty; public IEnumerable<string> Names => Ids.Select(i => _names[i]); }", """{"Ids":[1]}""")]
    [InlineData("a separator field", "public sealed class T { private readonly char[] _seps = new[] { ',' }; public string Text { get; init; } = \"\"; public IReadOnlyList<string> Parts => Text.Split(_seps); }", """{"Text":"a,b"}""")]
    [InlineData("an override with only a setter", "public class P { protected int _v; public virtual int V { get => _v; protected set => _v = value; } } public sealed class T : P { public override int V { protected set => _v = value + 1; } }", "{}")]
    [InlineData("params", "public class P { protected P(params int[] v) { Sum = v.Length; } public int Sum { get; } } public sealed class T : P { public T(int x) : base(0, x) { } }", """{"X":3}""")]
    public void PrivateState_IsNotInput(string branch, string declarations, string json) => Assert.NotNull(AssertCarried("T", declarations, json) ?? branch);

    [Fact]
    public void AGuardStillRuns()
    {
        var (output, _, _) = Compile(Program("T", "public sealed class T { private decimal _amount; public T(decimal amount) { Amount = amount; } public decimal Amount { get => _amount; private set { if (value < 0) throw new ArgumentException(); _amount = value; } } }"));
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        var raw = JsonSerializer.Deserialize("""{"Amount":-5}""", port.GetParameters()[0].ParameterType);
        Assert.IsType<ArgumentException>(Assert.Throws<TargetInvocationException>(() => port.Invoke(null, [raw])).InnerException);
    }

    // ---- input is lost when the type shows a value that the raw form has no place for ----

    [Theory]
    [InlineData("private init", "public sealed record T(string Id) { public int Version { get; private init; } public T Bump() => this with { Version = Version + 1 }; }", "T.Version")]
    [InlineData("another constructor", "public sealed class T { public T(string id) { Id = id; } private T(string id, int closed) : this(id) { Closed = closed; } public string Id { get; } public int Closed { get; } public T Close(int at) => new(Id, at); }", "T.Closed")]
    [InlineData("constant from the constructor", "public sealed class T { public T(int id) { Id = id; At = DateTime.UnixEpoch; } public int Id { get; } public DateTime At { get; } }", "T.At")]
    [InlineData("constant initializer", "public sealed record T(int N) { public int Twice { get; } = 2; }", "T.Twice")]
    [InlineData("public field", "public sealed class T { public int Count; }", "T.Count")]
    [InlineData("a constant passed to base", "public class P { protected P(int id) { Id = id; } public int Id { get; } } public sealed class T : P { public T(int n) : base(0) { } }", "P.Id")]
    public void AShownValueWithNoPlaceInTheRawForm_IsVER210(string branch, string declarations, string member)
    {
        var (_, diagnostics, _) = Compile(Program("T", declarations));
        Assert.True(diagnostics is [{ Id: "VER210" }] && diagnostics[0].GetMessage(CultureInfo.InvariantCulture).Contains(member, StringComparison.Ordinal), branch + ": " + string.Join('\n', diagnostics));
    }

    [Fact]
    public void TheAdviceForAMemberABaseConstructorAssigns_IsCarried()
    {
        const string refused = "public class P { protected P() { Id = 7; } public int Id { get; } } public sealed class T : P { public T(int n) { } }";
        var message = Assert.Single(Compile(Program("T", refused)).Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("a parameter `id` that it stores in `P.Id`", message, StringComparison.Ordinal);
        dynamic carried = AssertCarried("T", "public class P { protected P(int id) { Id = id; } public int Id { get; } } public sealed class T : P { public T(int id) : base(id) { } }", """{"Id":5}""");
        Assert.Equal(5, (int)carried.Id);
    }

    /// <summary>
    /// A limit, pinned: a port asks only about auto-properties and public fields, so what a getter hands out of a private
    /// field is lost without a message. A change that reports it must change this test and the guide.
    /// </summary>
    [Fact]
    public void Limit_AFieldAGetterHandsOut_IsLostWithoutAMessage()
    {
        dynamic carried = AssertCarried("T", "public sealed class T { private readonly List<int> _items = new(); public IReadOnlyList<int> Items => _items; public void Add(int x) => _items.Add(x); }", """{"Items":[1,2]}""");
        Assert.Equal(0, (int)carried.Items.Count);
    }

    /// <summary>A value the constructor chain takes from the input is not asked for a second time, under a base's name.</summary>
    [Theory]
    [InlineData("public class P { protected P(int id) { Id = id; } public int Id { get; init; } } public sealed class T : P { public T(int customerId) : base(customerId) { } }")]
    [InlineData("public class P { protected P(int id) { Id = id; } public int Id { get; set; } } public sealed class T : P { public T(int customerId) : base(customerId) { } }")]
    [InlineData("public record P(int Id); public sealed record T(int CustomerId) : P(CustomerId);")]
    public void AnInheritedSettableProperty_MadeFromTheInput_KeepsItsValue(string declarations)
    {
        dynamic carried = AssertCarried("T", declarations, """{"CustomerId":5}""");
        Assert.Equal(5, (int)carried.Id);
    }

    /// <summary>
    /// A referenced base has no body to read, so a property it declares is left out only when it is handed an input. A
    /// property of the type itself stays in the raw form, as before: left out of the JSON, its default is what arrives.
    /// </summary>
    [Theory]
    [InlineData("public sealed class T : Lib.P { public T(int customerId) : base(customerId) { } }", false)]
    [InlineData("public sealed class T : Lib.P { public T(int customerId) : base(0) { } }", true)]
    [InlineData("public sealed class T { public T(int key) { Id = key; } public int Id { get; init; } }", true)]
    public void ASettablePropertyIsLeftOut_OnlyWhenABaseTakesTheInput(string declarations, bool inTheRawForm)
    {
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var library = CSharpCompilation.Create("Lib" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText("namespace Lib; public class P { public P(int id) { Id = id; } public int Id { get; init; } }")], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var (output, diagnostics, errors) = Compile(Program("T", declarations), library.ToMetadataReference());
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.Equal(inTheRawForm, output.GetTypeByMetadataName("Domain.RawT")!.GetMembers().OfType<IPropertySymbol>().Any(static p => string.Equals(p.Name, "Id", StringComparison.Ordinal)));
    }

    /// <summary>Each advice compiles, and the value then arrives through JSON (0003).</summary>
    [Theory]
    [InlineData("public DateTime At { get; }", "`public DateTime At { get; init; }`", "public DateTime At { get; init; }", """{"At":"2026-01-02T00:00:00"}""", "At", "01/02/2026 00:00:00")]
    [InlineData("public int N { get; private set; } public void Bump() => N++;", "a parameter `n`", "public T(int n) { N = n; } public int N { get; private set; } public void Bump() => N++;", """{"N":7}""", "N", "7")]
    [InlineData("public int Id { get; init; } public int Twice { get; }", "`public int Twice => ...;`", "public int Id { get; init; } public int Twice => Id * 2;", """{"Id":4}""", "Twice", "8")]
    [InlineData("public int Count;", "`public int Count { get; init; }`", "public int Count { get; init; }", """{"Count":7}""", "Count", "7")]
    [InlineData("public int Count; public void Bump() => Count++;", "`public int Count { get; set; }`", "public int Count { get; set; } public void Bump() => Count++;", """{"Count":7}""", "Count", "7")]
    [InlineData("public int Id { get; } public T(int n, bool b) { Id = 7; }", "a parameter `id`", "public int Id { get; } public T(int id) { Id = id; }", """{"Id":5}""", "Id", "5")]
    [InlineData("public int Count; public void Bump() => System.Threading.Interlocked.Increment(ref Count);", "a parameter `count`",
        "public int Count; public T(int count) { Count = count; } public void Bump() => System.Threading.Interlocked.Increment(ref Count);", """{"Count":7}""", "Count", "7")]
    [InlineData("public int Count { get; private set; } public static T One() => new() { Count = 1 };", "`public int Count { get; init; }`", "public int Count { get; init; } public static T One() => new() { Count = 1 };", """{"Count":7}""", "Count", "7")]
    public void EachAdvice_Compiles_AndCarriesTheValue(string refused, string advice, string rewritten, string json, string member, string expected)
    {
        var message = Assert.Single(Compile(Program("T", "public sealed class T { " + refused + " }")).Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(advice, message, StringComparison.Ordinal);
        object carried = AssertCarried("T", "public sealed class T { " + rewritten + " }", json);
        Assert.Equal(expected, Convert.ToString(carried.GetType().GetProperty(member)?.GetValue(carried) ?? carried.GetType().GetField(member)!.GetValue(carried), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("public sealed class Dom { public Dom(int a) { A = a; } public int A { get; } }", """{"A":1}""", "")]
    [InlineData("public class Base(int n) { public int N => n; } public sealed class Dom : Base { public Dom(int n) : base(n) { } }", """{"N":1}""", "")]
    [InlineData("public sealed class Dom { private readonly System.Collections.Generic.List<int> _items = new(); public System.Collections.Generic.IReadOnlyList<int> Items => _items; }", "{}", "")]
    [InlineData("public sealed class Dom { public int At { get; } }", "", "Dom.At")]
    [InlineData("public sealed class Dom { public int At; }", "", "Dom.At")]
    public void ACompilationReference_IsAReferencedType(string declaration, string json, string left)
    {
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var library = CSharpCompilation.Create("Lib" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText("namespace Lib; " + declaration)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var (output, diagnostics, errors) = Compile(Program("Lib.Dom"), library.ToMetadataReference());
        Assert.Empty(errors);
        if (left.Length > 0)
        {
            var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains(left, message, StringComparison.Ordinal);
            Assert.Contains("declare a record of your own", message, StringComparison.Ordinal);
            return;
        }

        Assert.Empty(diagnostics);
        Assert.NotNull(output.GetTypeByMetadataName("Domain.EnginePort"));
        Assert.NotEmpty(json);
    }

    [Theory]
    [InlineData("SortedSet<int>")]
    [InlineData("SortedDictionary<int, string>")]
    [InlineData("List<int>")]
    [InlineData("Dictionary<string, List<int>>")]
    [InlineData("HashSet<int[]>")]
    [InlineData("int[]")]
    [InlineData("int[,]")]
    [InlineData("int[][]")]
    [InlineData("IEnumerable<SortedSet<string>>")]
    public void TheCollectionTypeTheMessageAdvises_IsCarried(string type)
    {
        var message = Assert.Single(Compile(Program(type)).Generator).GetMessage(CultureInfo.InvariantCulture);
        var advised = message.Split("Fix: take `", StringSplitOptions.None)[1].Split('`')[0];
        var (output, diagnostics, errors) = Compile(Program(advised));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        Assert.NotNull(output.GetTypeByMetadataName("Domain.EnginePort"));
    }

    [Theory]
    [InlineData("public sealed class Money { public string Currency { get; set; } = \"\"; public decimal Amount { get; private set; } }", "Money.Amount")]
    [InlineData("public sealed class Money { public string Currency { get; set; } = \"\"; public decimal Amount { get; } }", "Money.Amount")]
    [InlineData("public sealed class Money { public string Currency { get; set; } = \"\"; public readonly int Code; }", "Money.Code")]
    [InlineData("public sealed record Money(string Currency) { public int Upper => Currency.Length; }", "")]
    public void ATypeOfAReferencedAssembly_IsHeldToTheSameRule(string declaration, string left)
    {
        // A reference assembly, as a project reference gives: no private members, so no private setter either.
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var library = CSharpCompilation.Create("Lib" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText("namespace Lib; " + declaration)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        Assert.True(library.Emit(image, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true, includePrivateMembers: false)).Success);
        var (output, diagnostics, errors) = Compile(Program("Lib.Money"), MetadataReference.CreateFromImage(image.ToArray()));
        Assert.Empty(errors);
        if (left.Length == 0)
        {
            Assert.Empty(diagnostics);
            Assert.NotNull(output.GetTypeByMetadataName("Domain.EnginePort"));
        }
        else
        {
            var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains(left, message, StringComparison.Ordinal);
            Assert.Contains("declare a record of your own", message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("ref ")]
    [InlineData("out ")]
    public void AByReferenceParameter_IsRefused(string modifier) => AssertRefused("int", "", modifier, "by value");

    [Fact]
    public void APointerParameter_IsRefused() => AssertRefused("int*", "", "", "concrete type");

    [Fact]
    public void OtherPortsOfTheClass_AreStillWritten()
    {
        var (output, diagnostics, errors) = Compile("""
            using Verifiable.Contracts;
            public static class Engine
            {
                [InboundPort] public static int Bad(int[] rows) => 0;
                [InboundPort] public static int Good(int x) => x;
            }
            """);
        Assert.Equal("VER210", Assert.Single(diagnostics).Id);
        Assert.Empty(errors);
        Assert.Equal(["Good"], output.GetTypeByMetadataName("EnginePort")!.GetMembers().OfType<IMethodSymbol>().Select(m => m.Name), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("Child", "public record Parent { public string Name { get; init; } = \"\"; } public sealed record Child : Parent { public int Age { get; init; } }", """{"Name":"Ann","Age":3}""")]
    [InlineData("Shape", "public abstract record Shape { public string Name { get; init; } = \"\"; public sealed record Dot(int Age) : Shape; }", """{"Kind":"Dot","Dot":{"Name":"Ann","Age":3}}""")]
    public void InheritedProperties_AreCarried(string type, string declarations, string json)
    {
        var (output, diagnostics, errors) = Compile(Program(type, declarations)
            .Replace("public static int Read(", $"public static Domain.{type} Read(", StringComparison.Ordinal)
            .Replace(" p) => 0;", " p) => p;", StringComparison.Ordinal));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        dynamic result = port.Invoke(null, [JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType)])!;
        Assert.True((bool)result.IsValid);
        Assert.Equal("Ann", (string)result.Value.Name);
    }

    // ---- every kind of parameter type is carried or refused ----

    /// <summary>
    /// For each wire type of the generator's table: a parameter type, a raw JSON form of a value that is not its default,
    /// and that value. The port's result is what the proof assumes, so what comes out must be what went in.
    /// </summary>
    private static readonly Dictionary<string, (string Type, string Json, object Value)> WireSamples = new(StringComparer.Ordinal)
    {
        ["System.Guid"] = ("System.Guid", "\"0f8fad5b-d9cb-469f-a165-70867728950e\"", Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e", CultureInfo.InvariantCulture)),
        ["System.DateTimeOffset"] = ("System.DateTimeOffset", "\"2026-01-02T03:04:05+02:00\"", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))),
        ["System.DateOnly"] = ("System.DateOnly", "\"2026-01-02\"", new DateOnly(2026, 1, 2)),
        ["System.TimeOnly"] = ("System.TimeOnly", "\"03:04:05\"", new TimeOnly(3, 4, 5)),
        ["System.TimeSpan"] = ("System.TimeSpan", "\"01:02:03\"", new TimeSpan(1, 2, 3)),
        ["System.Half"] = ("System.Half", "1.5", (Half)1.5),
        ["System.Int128"] = ("System.Int128", "-7", (Int128)(-7)),
        ["System.UInt128"] = ("System.UInt128", "7", (UInt128)7),
        ["System.Index"] = ("System.Index", """{"Value":3,"IsFromEnd":true}""", ^3),
        ["System.Range"] = ("System.Range", """{"Start":{"Value":1},"End":{"Value":2,"IsFromEnd":true}}""", 1..^2),
        ["System.Text.Rune"] = ("System.Text.Rune", """{"Value":65}""", new System.Text.Rune('A')),
        ["System.Numerics.Complex"] = ("System.Numerics.Complex", """{"Real":1,"Imaginary":2}""", new System.Numerics.Complex(1, 2)),
        ["System.Numerics.Vector2"] = ("System.Numerics.Vector2", """{"X":1,"Y":2}""", new System.Numerics.Vector2(1, 2)),
        ["System.Drawing.Point"] = ("System.Drawing.Point", """{"X":1,"Y":2}""", new System.Drawing.Point(1, 2)),
        ["System.Drawing.Size"] = ("System.Drawing.Size", """{"Width":1,"Height":2}""", new System.Drawing.Size(1, 2)),
        ["System.ReadOnlyMemory<T>"] = ("ReadOnlyMemory<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableList<T>"] = ("ImmutableList<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableArray<T>"] = ("ImmutableArray<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableHashSet<T>"] = ("ImmutableHashSet<int>", "[1]", new[] { 1 }),
        ["System.Collections.Immutable.ImmutableSortedSet<T>"] = ("ImmutableSortedSet<int>", "[2,1]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableStack<T>"] = ("ImmutableStack<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableQueue<T>"] = ("ImmutableQueue<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.IImmutableList<T>"] = ("IImmutableList<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Generic.IReadOnlyList<T>"] = ("IReadOnlyList<int>", "[1,2]", new[] { 1, 2 }),
        ["System.Collections.Immutable.ImmutableDictionary<TKey, TValue>"] = ("ImmutableDictionary<string, int>", """{"a":1}""", new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }),
        ["System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>"] = ("ImmutableSortedDictionary<string, int>", """{"a":1}""", new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }),
        ["System.Collections.Generic.KeyValuePair<TKey, TValue>"] = ("KeyValuePair<string, int>", """{"Key":"a","Value":1}""", new KeyValuePair<string, int>("a", 1)),
        ["System.Tuple<T1>"] = ("Tuple<int>", """{"Item1":1}""", Tuple.Create(1)),
        ["System.Tuple<T1, T2>"] = ("Tuple<int, string>", """{"Item1":1,"Item2":"a"}""", Tuple.Create(1, "a")),
        ["System.Tuple<T1, T2, T3>"] = ("Tuple<int, int, int>", """{"Item1":1,"Item2":2,"Item3":3}""", Tuple.Create(1, 2, 3)),
        ["System.Tuple<T1, T2, T3, T4>"] = ("Tuple<int, int, int, int>", """{"Item1":1,"Item2":2,"Item3":3,"Item4":4}""", Tuple.Create(1, 2, 3, 4)),
        ["System.Tuple<T1, T2, T3, T4, T5>"] = ("Tuple<int, int, int, int, int>", """{"Item1":1,"Item2":2,"Item3":3,"Item4":4,"Item5":5}""", Tuple.Create(1, 2, 3, 4, 5)),
        ["System.Tuple<T1, T2, T3, T4, T5, T6>"] = ("Tuple<int, int, int, int, int, int>", """{"Item1":1,"Item2":2,"Item3":3,"Item4":4,"Item5":5,"Item6":6}""", Tuple.Create(1, 2, 3, 4, 5, 6)),
        ["System.Tuple<T1, T2, T3, T4, T5, T6, T7>"] = ("Tuple<int, int, int, int, int, int, int>", """{"Item1":1,"Item2":2,"Item3":3,"Item4":4,"Item5":5,"Item6":6,"Item7":7}""", Tuple.Create(1, 2, 3, 4, 5, 6, 7)),
    };

    /// <summary>A parameter type for each way the generator carries one.</summary>
    private static readonly Dictionary<string, (string Type, string Declarations, string Json)> KindSamples = new(StringComparer.Ordinal)
    {
        ["ScalarOrKnownBcl"] = ("int", "", "1"),
        ["String"] = ("string", "", "\"a\""),
        ["Enum"] = ("E", "public enum E { A, B }", "1"),
        ["Constrained"] = ("Id", "[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Id { public static bool IsValid(int v) => v > 0; }", "1"),
        ["NullableValue"] = ("int?", "", "1"),
        ["NullableReference"] = ("string?", "", "\"a\""),
        ["Collection"] = ("ImmutableList<int>", "", "[1]"),
        ["ReadOnlyMemory"] = ("ReadOnlyMemory<char>", "", "\"a\""),
        ["Composite"] = ("R", "public sealed record R(int X);", """{"X":1}"""),
        ["ClosedUnion"] = ("U", "public abstract record U { public sealed record A(int X) : U; }", """{"Kind":"A","A":{"X":1}}"""),
        ["Result"] = ("Result<int, string>", "", """{"IsSuccess":true,"Value":1}"""),
    };

    private static object AssertCarried(string type, string declarations, string json)
    {
        var (output, diagnostics, errors) = Compile(Program(type, declarations)
            .Replace("public static int Read(", $"public static {type} Read(", StringComparison.Ordinal)
            .Replace(" p) => 0;", " p) => p;", StringComparison.Ordinal));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        var raw = JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType);
        dynamic result = port.Invoke(null, [raw])!;
        Assert.True((bool)result.IsValid, type);
        return result.Value;
    }

    [Fact]
    public void EveryWireTypeOfTheGenerator_ComesOutAsItWentIn()
    {
        var table = (IDictionary)typeof(InboundPortGenerator).Assembly.GetType("Verifiable.Generators.TypeRefHelper")!
            .GetField("WireTypes", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        foreach (string name in table.Keys)
        {
            Assert.True(WireSamples.ContainsKey(name), "No sample for the wire type " + name);
            var (type, json, value) = WireSamples[name];
            var (output, diagnostics, errors) = Compile(Program(type)
                .Replace("public static int Read(", $"public static {type} Read(", StringComparison.Ordinal)
                .Replace(" p) => 0;", " p) => p;", StringComparison.Ordinal));
            Assert.True(diagnostics.IsEmpty && errors.Length == 0, type + ": " + string.Join('\n', diagnostics) + string.Join('\n', errors.Select(e => e.ToString())));
            var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
            dynamic result = port.Invoke(null, [JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType)])!;
            Assert.True((bool)result.IsValid, type);
            object carried = result.Value;
            if (carried is ReadOnlyMemory<int> memory)
            {
                carried = memory.ToArray();
            }

            Assert.Equal(value, carried);
        }
    }

    [Theory]
    [InlineData("System.Index", """{"Value":-1}""")]
    [InlineData("System.Text.Rune", """{"Value":55296}""")]
    public void APartTheTypeItselfRefuses_IsAViolation(string type, string json)
    {
        var (output, _, _) = Compile(Program(type));
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        dynamic result = port.Invoke(null, [JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType)])!;
        Assert.False((bool)result.IsValid);
        Assert.Equal("p", (string)result.Violations[0].Field);
    }

    [Fact]
    public void TheGeneratedCode_HasNoNullableWarning_ForAnyKind()
    {
        const string R = "public sealed record R(int X);";
        var rows = KindSamples.Values.Select(static s => (s.Type, s.Declarations)).Concat(new[]
        {
            ("Result<R?, string>?", R), ("Result<R, string?>", R), ("ImmutableList<R?>", R), ("ImmutableList<R?>?", R),
            ("ImmutableList<ImmutableList<R?>>", R), ("ImmutableList<string?>?", ""), ("ImmutableDictionary<string, R?>", R),
            ("ReadOnlyMemory<R?>", R), ("ImmutableList<Result<R?, string>?>", R), ("KeyValuePair<string?, R?>", R),
            ("W<R?>", R + " public sealed record W<T>(T Item);"), ("Tuple<R?, string?>?", R),
        });
        foreach (var (type, declarations) in rows)
        {
            var (output, diagnostics, errors) = Compile(Program(type, declarations).Replace("using System;", "#nullable enable\nusing System;", StringComparison.Ordinal));
            Assert.Empty(diagnostics);
            Assert.Empty(errors);
            var warnings = output.GetDiagnostics().Where(static d => d.Id.StartsWith("CS8", StringComparison.Ordinal) && d.Severity >= DiagnosticSeverity.Warning).ToArray();
            Assert.True(warnings.Length == 0, type + ": " + string.Join('\n', warnings.Select(static w => w.ToString())));
        }
    }

    [Theory]
    [InlineData("KeyValuePair<int, int>", "KeyValuePair<string, int>", "")]
    [InlineData("W<int>", "W<string>", "public sealed record W<T>(T Item);")]
    [InlineData("W<W<int>>", "W<int?>", "public sealed record W<T>(T Item);")]
    [InlineData("Result<W<int>, W<string>>", "Tuple<int, string>", "public sealed record W<T>(T Item);")]
    [InlineData("Tuple<int, int>", "Tuple<string, int>", "")]
    public void TwoInstantiationsOfOneGenericType_EachHaveAGate(string first, string second, string declarations)
    {
        var (_, diagnostics, errors) = Compile(Program(first, declarations).Replace(" p) => 0;", $" p, {second} q) => 0;", StringComparison.Ordinal));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
    }

    [Fact]
    public void EveryShapeKindOfTheGenerator_HasASampleThatIsCarried()
    {
        var kinds = typeof(InboundPortGenerator).GetNestedType("TypeShapeKind", BindingFlags.NonPublic)!;
        foreach (var kind in Enum.GetNames(kinds))
        {
            Assert.True(KindSamples.ContainsKey(kind), "No sample for the shape kind " + kind);
            var (type, declarations, json) = KindSamples[kind];
            AssertCarried(type, declarations, json);
        }
    }

    /// <summary>Every type the compiler knows by name, which the generator once passed through as it was.</summary>
    [Fact]
    public void EverySpecialType_IsCarriedOrRefused()
    {
        var probe = CSharpCompilation.Create("probe", references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var seen = 0;
        foreach (var special in Enum.GetValues<SpecialType>().Distinct().Where(s => s != SpecialType.None))
        {
            var symbol = probe.GetSpecialType(special);
            if (symbol.TypeKind == TypeKind.Error)
            {
                continue;
            }

            var arguments = symbol.Arity == 0 ? string.Empty : "<" + string.Join(", ", Enumerable.Repeat("int", symbol.Arity)) + ">";
            var type = "global::" + symbol.ContainingNamespace.ToDisplayString() + "." + symbol.Name + arguments;
            var source = Program(type);
            if (Compile(source.Replace("[InboundPort]", string.Empty, StringComparison.Ordinal)).Errors.Length > 0)
            {
                continue; // Not a type a parameter can have (void, a static class, an internal type).
            }

            seen++;
            var (output, diagnostics, errors) = Compile(source);
            Assert.True(errors.Length == 0, type + ": " + string.Join('\n', errors.Select(e => e.ToString())));
            var carried = output.GetTypeByMetadataName("Domain.EnginePort") is not null;
            Assert.True(carried ? diagnostics.IsEmpty : diagnostics is [{ Id: "VER210" }], type + ": " + string.Join('\n', diagnostics));
        }

        Assert.True(seen > 30, seen.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
