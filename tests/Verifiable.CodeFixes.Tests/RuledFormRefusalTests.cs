using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Verifiable.CodeFixes.Tests.RuledFormHarness;

namespace Verifiable.CodeFixes.Tests;

/// <summary>#366, S4: where the VER010 fix would break or change a program it is not offered, and where it is, it does not.</summary>
public class RuledFormRefusalTests
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Linq; using System.Text.Json; using System.Text.Json.Serialization; using System.Runtime.CompilerServices; using Verifiable.Contracts;\n";

    private const string Plain = "[Verifiable] public readonly record struct A(int Low, int High) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }";

    private const string Sealed = "[Verifiable] public sealed record A(int Low, int High) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }";

    private static List<Source> One(string types, string probe) =>
    [
        new("App", "Types.cs", Usings + types),
        new("App", "Probe.cs", Usings + "public static class Probe { public static string Log = \"\"; static int N(string s, int v) { Log += s; return v; } public static string Run() { Log = \"\"; var o = new List<object?>(); " + probe + " o.Add(Log); return string.Join(\"|\", o); } }"),
    ];

    [Theory]
    // A. The rewritten solution does not compile.
    [InlineData("[Verifiable] public record A(int Low, int Tag) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; } public static class H { public static T Zero<T>(T a) where T : A => a with { Tag = 0 }; }", "o.Add(H.Zero(new A(1, 2)));")]
    [InlineData(Plain + " public delegate void D(out int a, out int b);", "D d = new A(1, 2).Deconstruct; d(out var x, out var y); o.Add(x + y);")]
    [InlineData(Plain, "o.Add(nameof(A.Deconstruct));")]
    // B. Code the compiler did not see.
    [InlineData(Plain, "var a = new A(1, 2);\n#if NEVER\no.Add(a with { Low = 3 });\n#endif\n")]
    [InlineData(Plain, "\n#if NEVER\no.Add(new A(1, 2));\n#endif\n")]
    [InlineData(Plain, "var a = new A(1, 2);\n#if NEVER\na.High = 3;\n#endif\no.Add(a);")]
    [InlineData(Plain, "var a = new A(1, 2);\n#if NEVER\nvar (x, y) = a;\n#endif\no.Add(a);")]
    [InlineData(Plain, "var a = new A(1, 2); o.Add(a with {\n#if NEVER\nHigh = 9,\n#endif\nLow = 3 });")]
    // C. JSON would not read or write the same.
    [InlineData("[Verifiable] public readonly record struct A(int Low, int High = 5) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(JsonSerializer.Deserialize<A>(\"{}\"));")]
    [InlineData("[Verifiable] public readonly record struct A(int Low) { public int Extra { get; init; } = 5; [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    [InlineData("[Verifiable] public readonly record struct A(int Low, int High) { public A() : this(1, 2) { } [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(JsonSerializer.Deserialize<A>(\"{}\"));")]
    [InlineData("[Verifiable] public readonly record struct A(int Low, int High) { [JsonConstructor] public A(int low) : this(low, low) { } [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(JsonSerializer.Deserialize<A>(\"{\\\"Low\\\":1,\\\"High\\\":2}\"));")]
    [InlineData("[Verifiable] public sealed record A(int Low, int High) { public A() : this(0, 0) { } [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(JsonSerializer.Deserialize<A>(\"{\\\"Low\\\":1,\\\"High\\\":2}\"));")]
    [InlineData(Sealed, "o.Add(JsonSerializer.Serialize(new A(1, 2), new JsonSerializerOptions { IgnoreReadOnlyProperties = true }));")]
    [InlineData(Plain, "o.Add(JsonSerializer.Deserialize<A>(\"{}\", new JsonSerializerOptions { RespectRequiredConstructorParameters = false }));")]
    [InlineData(Plain, "var w = new System.IO.StringWriter(); new System.Xml.Serialization.XmlSerializer(typeof(A)).Serialize(w, new A(1, 2)); o.Add(w);")]
    [InlineData("[Verifiable] public readonly record struct A(int Low, decimal High = 0.00m) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(JsonSerializer.Deserialize<A>(\"{}\"));")]
    [InlineData(Plain, "var w = new System.IO.MemoryStream(); new System.Runtime.Serialization.DataContractSerializer(typeof(A)).WriteObject(w, new A(1, 2)); o.Add(System.Text.Encoding.UTF8.GetString(w.ToArray()));")]
    [InlineData(Plain, "var w = new System.IO.MemoryStream(); new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(A)).WriteObject(w, new A(1, 2)); o.Add(System.Text.Encoding.UTF8.GetString(w.ToArray()));")]
    [InlineData("[System.Runtime.Serialization.DataContract] " + Sealed, "o.Add(new A(1, 2));")]
    [InlineData(Sealed, "o.Add(typeof(System.Xml.Serialization.XmlSerializer).Name); o.Add(new A(1, 2));")]
    [InlineData(Sealed + " namespace Newtonsoft.Json { public sealed class JsonSerializer { } }", "o.Add(new Newtonsoft.Json.JsonSerializer().GetType().Name); o.Add(new A(1, 2));")]
    // The .NET Framework's own serializer, stood in for: any name of the family counts.
    [InlineData(Sealed + " public sealed class NetDataContractSerializer { }", "o.Add(new NetDataContractSerializer().GetType().Name); o.Add(new A(1, 2));")]
    // A warning that was not there breaks a build that treats warnings as errors.
    [InlineData("[Verifiable] public readonly record struct A(string Name, int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "var a = new A(\"n\", 1); o.Add(a.Name is null ? a with { Low = 3 } : a);")]
    [InlineData(Plain, "var a = new A(1, 2);\n#if NEVER\n(int x, int y) = a;\n#endif\no.Add(a);")]
    [InlineData(Plain, "var a = new A(1, 2);\n#if NEVER\nforeach ((int x, int y) in new[] { a }) { }\n#endif\no.Add(a);")]
    // D. A parameter name that code reads.
    [InlineData("[Verifiable] public readonly record struct A(int Value, [Of(nameof(Value))] string? Text = null) { [Invariant(\"Low.\")] public bool Ok() => Value >= 0; } public sealed class OfAttribute(string name) : Attribute { public string Name => name; }", "o.Add(new A(1).Value);")]
    // E. The receiver can change while a value is computed.
    [InlineData(Plain, "var a = new A(1, 2); int F() { (a, var y) = (new A(10, 20), 1); return y; } o.Add(a with { Low = F() });")]
    [InlineData(Plain + " public static class H { public static void Set(ref A a) => a = new A(10, 20); }", "var a = new A(1, 2); int F() { H.Set(ref a); return 7; } o.Add(a with { Low = F() });")]
    [InlineData(Plain, "var a = new A(1, 2); Func<int> f = () => { (a, _) = (new A(10, 20), 1); return 1; }; o.Add(a with { Low = f() });")]
    [InlineData(Plain + " public ref struct Keeper { ref A _a; public Keeper(ref A a) => _a = ref a; public int Change() { _a = new A(10, 20); return 7; } }", "var a = new A(1, 2); var k = new Keeper(ref a); o.Add(a with { Low = k.Change() });")]
    [InlineData(Plain, "var a = new A(1, 2); ref var r = ref a; o.Add(a with { Low = (r = new A(10, 20)).Low });")]
    [InlineData(Plain + " public sealed class Box(A a) { public A Get() => a with { Low = Change() }; int Change() { a = new A(10, 20); return 7; } }", "o.Add(new Box(new A(1, 2)).Get());")]
    [InlineData(Plain + " public struct Other { public A Get; public Other(A a) => Get = a; } public sealed class P { static A s_a; int Low { get { s_a = new A(10, 20); return 7; } } public A M(A a) { int F() { (a, _) = (s_a, 1); return 0; } return a with { Low = F() + Low }; } }", "o.Add(new P().M(new A(1, 2)));")]
    // F. A null receiver would throw after the values ran, not before.
    [InlineData(Sealed, "A? a = null; try { o.Add(a! with { Low = N(\"side\", 1) }); } catch (NullReferenceException) { o.Add(\"null\"); }")]
    [InlineData(Sealed, "A a = null!; try { o.Add(a with { Low = N(\"side\", 1) }); } catch (NullReferenceException) { o.Add(\"null\"); }")]
    [InlineData(Sealed, "A? a = null; try {\n#nullable disable\no.Add(a with { Low = N(\"side\", 1) });\n#nullable restore\n} catch (NullReferenceException) { o.Add(\"null\"); }")]
    public async Task TheFixIsNotOffered(string types, string probe)
    {
        var before = One(types, probe);
        var errors = await ErrorsAsync(before).ConfigureAwait(true);
        Assert.True(errors.Count == 0, string.Join('\n', errors));
        var (reports, after) = await FixAsync(before).ConfigureAwait(true);
        Assert.Equal(1, reports);
        Assert.True(after is null, after is null ? "" : string.Join('\n', after.Select(s => s.Text)));
    }

    private static async Task<string> AssertFixKeeps(List<Source> before)
    {
        var errors = await ErrorsAsync(before).ConfigureAwait(false);
        Assert.True(errors.Count == 0, string.Join('\n', errors));
        var after = before;
        while ((await FixAsync(after).ConfigureAwait(false)).Fixed is { } next)
        {
            after = next;
        }

        Assert.NotSame(before, after);
        errors = await ErrorsAsync(after).ConfigureAwait(false);
        Assert.True(errors.Count == 0, string.Join('\n', errors));
        Assert.Equal(Run(before), Run(after));
        Assert.Equal(0, (await FixAsync(after).ConfigureAwait(false)).Reports);
        return string.Join('\n', after.Select(s => s.Text));
    }

    [Fact]
    public async Task NamedArguments_OnAConstructedGeneric_TakeTheNewNames()
    {
        var text = await AssertFixKeeps(One(
            "public record U(int N); public sealed record V(int N) : U(N); [Verifiable] public readonly record struct A<T>(T Item, int Count) where T : U { [Invariant(\"Some.\")] public bool Ok() => Count >= 0; }",
            "o.Add(new A<U>(Item: new U(1), Count: 2)); o.Add(new A<V>(Count: 3, Item: new V(1)));")).ConfigureAwait(true);

        Assert.Contains("new A<U>(item: new U(1), count: 2)", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWarningThatWasThere_AndNowNamesTheNewParameter_DoesNotBlockTheFix() =>
        await AssertFixKeeps(One(
            "[Verifiable] public readonly record struct A(string Name, int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }",
            "string? maybe = o.Count == 0 ? \"n\" : null; o.Add(new A(maybe, 1));")).ConfigureAwait(true);

    [Fact]
    public async Task CallerArgumentExpression_TakesTheNewName()
    {
        var text = await AssertFixKeeps(One(
            "[Verifiable] public readonly record struct A(int Value, [CallerArgumentExpression(\"Value\")] string? Text = null, [CallerArgumentExpression(nameof(Value))] string? Again = null) { [Invariant(\"Low.\")] public bool Ok() => Value >= 0; }",
            "var z = 3; var a = new A(z + 1); o.Add(a); o.Add(a with { Value = z * 2 });")).ConfigureAwait(true);

        Assert.DoesNotContain("CallerArgumentExpression(\"Value\")", text, StringComparison.Ordinal);
    }

    private const string Read = "foreach (var json in new[] { \"{}\", \"{\\\"Low\\\":1}\", \"{\\\"High\\\":2}\", \"{\\\"Low\\\":1,\\\"High\\\":2,\\\"Name\\\":\\\"n\\\"}\" }) { var a = JsonSerializer.Deserialize(json, TYPE)!; o.Add(a); o.Add(JsonSerializer.Serialize(a, TYPE)); }";

    [Theory]
    [InlineData("readonly record struct A(int Low, int High = 0, string? Name = null)")]
    [InlineData("sealed record A(int Low, int High = 5, string Name = \"d\")")]
    public async Task Json_WithMissingMembers_ReadsAndWritesAsBefore(string declaration) =>
        await AssertFixKeeps(One(
            $"[Verifiable] public {declaration} {{ [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }}",
            Read.Replace("Deserialize(json, TYPE)", "Deserialize<A>(json)", StringComparison.Ordinal).Replace("Serialize(a, TYPE)", "Serialize(a)", StringComparison.Ordinal))).ConfigureAwait(true);

    [Theory]
    [InlineData("readonly record struct A(int Low, int High = 0, string? Name = null)")]
    [InlineData("sealed record A(int Low, int High = 5, string Name = \"d\")")]
    public async Task ASourceGeneratedJsonContext_ReadsAndWritesAsBefore(string declaration) =>
        await AssertFixKeeps(One(
            $"[Verifiable] public {declaration} {{ [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }} [JsonSerializable(typeof(A))] public partial class Ctx : JsonSerializerContext {{ }}",
            Read.Replace("Deserialize(json, TYPE)", "Deserialize(json, Ctx.Default.A)", StringComparison.Ordinal).Replace("Serialize(a, TYPE)", "Serialize((A)a, Ctx.Default.A)", StringComparison.Ordinal))).ConfigureAwait(true);

    [Fact]
    public async Task ValuesThatRunCode_AreRewritten_WhereNothingCanChangeTheReceiver()
    {
        var text = await AssertFixKeeps(One(
            Sealed,
            "var a = new A(1, 2); Func<int> read = () => a.Low; o.Add(a with { Low = N(\"x\", 4) }); o.Add(read()); var b = a; b = new A(5, 6); o.Add(b with { High = read() });")).ConfigureAwait(true);

        Assert.DoesNotContain(" with {", text, StringComparison.Ordinal);
    }
}
