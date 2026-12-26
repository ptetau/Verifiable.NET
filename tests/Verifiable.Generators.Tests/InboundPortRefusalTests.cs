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
    [InlineData("Ledger", "public sealed class Ledger { private readonly List<int> _items = new(); public Ledger(string name) { Name = name; } public string Name { get; } public IReadOnlyList<int> Entries => _items; }", "Ledger._items")]
    [InlineData("Cfg", "public sealed class Cfg { public string Name { get; init; } = \"\"; private int _retries; public int Retries => _retries; public void Set(int r) => _retries = r; }", "Cfg._retries")]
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
    [InlineData("public sealed record T(int N) { public int Twice { get; } = N * 2; }", """{"N":1}""")]
    [InlineData("public sealed class T { private readonly string _name; public T(string label) { _name = label; } public string Name => _name; }", """{"Label":"a"}""")]
    [InlineData("public sealed class T { public T(int balance) { Balance = balance; } public int Balance { get; private set; } }", """{"Balance":1}""")]
    [InlineData("public sealed class T { public ImmutableList<int> Fixed { get; } = ImmutableList<int>.Empty; public int Id { get; set; } }", """{"Id":1}""")]
    public void StateThatNothingCanChange_OrThatTheRawFormFeeds_IsCarried(string declarations, string json) => AssertCarried("T", declarations, json);

    // ---- where each stored value comes from: SET, STORED or FIXED. The name of each case says the branch it holds ----

    /// <summary>STORED: the chosen constructor puts its parameter in the member.</summary>
    [Theory]
    [InlineData("capture", "public sealed class T(int amount) { public int Amount => amount; }", """{"Amount":3}""", 3)]
    [InlineData("capture in a struct", "public readonly struct T(int amount) { public int Amount => amount; }", """{"Amount":3}""", 3)]
    [InlineData("positional record", "public sealed record T(int Amount);", """{"Amount":3}""", 3)]
    [InlineData("initializer", "public sealed class T(int seed) { public int Amount { get; private set; } = seed; }", """{"Seed":3}""", 3)]
    [InlineData("assignment", "public sealed class T { public T(int a) { Amount = a; } public int Amount { get; private set; } }", """{"A":3}""", 3)]
    [InlineData("field assignment", "public sealed class T { private int _x; public T(int a) { this._x = a; } public int Amount => _x; }", """{"A":3}""", 3)]
    [InlineData("parentheses, cast, ! and ??", "public sealed class T { public T(int? a) { Amount = (int)((a ?? 0)!); } public int Amount { get; private set; } }", """{"A":3}""", 3)]
    [InlineData("tuple assignment", "public sealed class T { public T(int a, int b) { (Amount, Other) = (a, b); } public int Amount { get; private set; } public int Other { get; private set; } }", """{"A":3,"B":4}""", 3)]
    [InlineData("this(...)", "public sealed class T { private T(int x) { Amount = x; } public T(int a, int b) : this(a) { Other = b; } public int Amount { get; private set; } public int Other { get; private set; } }", """{"A":3,"B":4}""", 3)]
    [InlineData("base(...)", "public class P { protected P(int x) { Amount = x; } public int Amount { get; private set; } } public sealed class T : P { public T(int a) : base(a) { } }", """{"A":3}""", 3)]
    [InlineData("primary base", "public class P(int x) { public int Amount { get; private set; } = x; } public sealed class T(int a) : P(a);", """{"A":3}""", 3)]
    [InlineData("named arguments", "public sealed class T { private T(int x, int y, bool z) { Amount = x; } public T(int a, int b) : this(y: a + b, x: a, z: true) { } public int Amount { get; private set; } }", """{"A":3,"B":4}""", 3)]
    public void AValueTheConstructorStores_IsCarried(string branch, string declarations, string json, int expected)
    {
        dynamic carried = AssertCarried("T", declarations, json);
        Assert.True((int)carried.Amount == expected, branch);
    }

    /// <summary>FIXED and SET.</summary>
    [Theory]
    [InlineData("listed type, readonly", "public sealed class T { private readonly string _a = \"x\"; public int Id { get; init; } public string A => _a; }")]
    [InlineData("listed type arguments", "public sealed class T { public ImmutableDictionary<string, int?> A { get; } = ImmutableDictionary<string, int?>.Empty; public int Id { get; init; } }")]
    [InlineData("auto-property the raw form sets", "public sealed class T { public int Id { get; set; } }")]
    [InlineData("hidden property that is not stored", "public class P { public string Id2 => \"\"; } public sealed class T : P { public int Id { get; init; } public new string Id2 { get; init; } = \"\"; }")]
    [InlineData("nullable of a listed type", "public sealed class T { private readonly int? _a; public int Id { get; init; } public int? A => _a; }")]
    [InlineData("constrained alias", "[TypeAlias<int>(\"Positive.\")] public readonly partial record struct N { public static bool IsValid(int v) => v > 0; } public sealed class T { private readonly N _a = N.From(1); public int Id { get; init; } public N A => _a; }")]
    public void AFixedOrASetValue_IsCarried(string branch, string declarations)
    {
        var (_, diagnostics, errors) = Compile(Program("T", declarations));
        Assert.True(diagnostics.IsEmpty && errors.Length == 0, branch + string.Join('\n', diagnostics));
    }

    [Theory]
    [InlineData("non-public init", "public sealed record T(string Id) { public int Version { get; private init; } public T Bump() => this with { Version = Version + 1 }; }", "T.Version")]
    [InlineData("another constructor writes it", "public sealed class T { public T(string id) { Id = id; } private T(string id, int closed) : this(id) { Closed = closed; } public string Id { get; } public int Closed { get; } public T Close(int at) => new(Id, at); }", "T.Closed")]
    [InlineData("builder", "public sealed class T { private readonly ImmutableList<int>.Builder _items = ImmutableList.CreateBuilder<int>(); public int Id { get; init; } public int Count => _items.Count; }", "T._items")]
    [InlineData("mutable object", "public sealed class C { public int N { get; set; } } public sealed class T { private readonly C _c = new(); public int Id { get; init; } public int Count => _c.N; }", "T._c")]
    [InlineData("StringBuilder", "public sealed class T { private readonly System.Text.StringBuilder _text = new(); public int Id { get; init; } public string Text => _text.ToString(); }", "T._text")]
    [InlineData("struct with a list", "public struct B { public List<int> L; } public sealed class T { private readonly B _bag = new() { L = new() }; public int Id { get; init; } public int Count => _bag.L.Count; }", "T._bag")]
    [InlineData("listed type, unlisted argument", "public sealed class C { public int N { get; set; } } public sealed class T { public ImmutableList<C> All { get; } = ImmutableList<C>.Empty; public int Id { get; init; } }", "T.All")]
    [InlineData("a name is not a source", "public sealed class T { public T(string value) { Key = value; } public string Key { get; } private string? _value; public void Set(string v) => _value = v; public string? Current => _value; }", "T._value")]
    [InlineData("hidden base property", "public class P { public string Name { get; private set; } = \"\"; public void Rename(string n) => Name = n; public string BaseName => Name; } public sealed class T : P { public new string Name { get; init; } = \"\"; }", "P.Name")]
    [InlineData("overwritten", "public sealed class T { public T(int a) { A = a; A = 0; } public int A { get; private set; } }", "T.A")]
    [InlineData("computed argument to this(...)", "public sealed class T { private T(int x) { Amount = x; } public T(int a, int b) : this(a + b) { } public int Amount { get; private set; } }", "T.Amount")]
    [InlineData("field behind a full property", "public sealed class T { private int _count; public int Count { get => _count; set => _count = value; } }", "T._count")]
    [InlineData("a parameter the raw form does not set the property with", "public sealed class T { public T(int x) { } public int X { get; set; } }", "T.X")]
    [InlineData("another constructor passes it by out", "public sealed class T { private readonly int _x; public T(int id) { Id = id; } private T(string s) : this(0) { int.TryParse(s, out _x); } public int Id { get; } public int X => _x; }", "T._x")]
    public void AValueThatDoesNotComeFromTheRawForm_IsVER210(string branch, string declarations, string member)
    {
        var (_, diagnostics, _) = Compile(Program("T", declarations));
        Assert.True(diagnostics is [{ Id: "VER210" }] && diagnostics[0].GetMessage(CultureInfo.InvariantCulture).Contains(member, StringComparison.Ordinal), branch + ": " + string.Join('\n', diagnostics));
    }

    /// <summary>The advice compiles, and is carried, where the obvious property is not the way out.</summary>
    [Theory]
    [InlineData("public sealed class T(int amount) { public T(int a, int b) : this(a + b) { } public int Get => amount; }",
        "pass `amount` on unchanged", "public sealed class T(int amount) { public int Get => amount; }")]
    [InlineData("public sealed class T { private int _retries; public int Id { get; init; } public int Retries => _retries; public void Set(int r) => _retries = r; }",
        "parameter of type `int` and store it in `T._retries`",
        "public sealed class T { private int _retries; public T(int retries) { _retries = retries; } public int Id { get; init; } public int Retries => _retries; public void Set(int r) => _retries = r; }")]
    [InlineData("public sealed class T(int n) { public int N => n; public List<int> Squares { get; } = new() { n * n }; }",
        "computed when read, `public ImmutableList<int> Squares => ...;`",
        "public sealed class T(int n) { public int N => n; public ImmutableList<int> Squares => ImmutableList.Create(n * n); }")]
    public void TheAdviceForAStoredMember_IsCarried(string refused, string advice, string rewritten)
    {
        var message = Assert.Single(Compile(Program("T", refused)).Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(advice, message, StringComparison.Ordinal);
        Assert.DoesNotContain(">P", message, StringComparison.Ordinal);
        var (output, diagnostics, errors) = Compile(Program("T", rewritten));
        Assert.True(diagnostics.IsEmpty && errors.Length == 0, string.Join('\n', diagnostics) + string.Join('\n', errors.Select(static e => e.ToString())));
        Assert.NotNull(output.GetTypeByMetadataName("Domain.EnginePort"));
    }

    /// <summary>VER210 names the member and what to make of it: the code it asks for is carried (0003).</summary>
    [Theory]
    [InlineData("public string Currency { get; set; } = \"\"; public decimal Amount { get; private set; }", "public string Currency { get; set; } = \"\"; ASKED")]
    [InlineData("public int Id { get; init; } private int _retries; public int Twice => _retries * 2; public void Set(int r) => _retries = r;", "public int Id { get; init; } ASKED public int Twice => Retries * 2;")]
    [InlineData("public int Id { get; init; } public readonly HashSet<int> Codes = new();", "public int Id { get; init; } ASKED")]
    [InlineData("public int Id { get; init; } private readonly List<int> _items = new(); public IReadOnlyList<int> Entries => _items;", "public int Id { get; init; } ASKED public IReadOnlyList<int> Entries => Items;")]
    public void TheMemberTheMessageAsksFor_IsCarried(string refused, string rewritten)
    {
        var message = Assert.Single(Compile(Program("T", "public sealed class T { " + refused + " }")).Generator).GetMessage(CultureInfo.InvariantCulture);
        var asked = message.Split("the property `", StringSplitOptions.None)[1].Split('`')[0];
        var declarations = "public sealed class T { " + rewritten.Replace("ASKED", asked, StringComparison.Ordinal) + " }";
        var (output, diagnostics, errors) = Compile(Program("T", declarations));
        Assert.True(diagnostics.IsEmpty && errors.Length == 0, declarations + string.Join('\n', diagnostics) + string.Join('\n', errors.Select(static e => e.ToString())));
        Assert.NotNull(output.GetTypeByMetadataName("Domain.EnginePort"));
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
    [InlineData("public sealed class Money { public Money(string amount) { Amount = 0; } public int Amount { get; } }", "Money.Amount")]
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
