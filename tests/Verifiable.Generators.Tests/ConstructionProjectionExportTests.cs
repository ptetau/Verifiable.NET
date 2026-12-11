using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// Issue #114: the contract export writes, for each constructor of a <c>[Verifiable]</c> type that other assemblies
/// can call, what it sets each stored member to (<c>Construct</c> entries), and marks records whose compiler-written
/// <c>Equals</c> compares exactly the visible stored members (<c>Equality</c>) and whose <c>with</c> copies them
/// unchanged (<c>Copy</c>), and whose <c>Deconstruct</c> is the compiler's (<c>Deconstruct</c>). A constructor that is not a plain projection gets no entries.
/// </summary>
public class ConstructionProjectionExportTests
{
    private static string Run(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "ProjectionTest",
            [CSharpSyntaxTree.ParseText(source, parse)],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new ContractMetadataGenerator().AsSourceGenerator()],
            parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
    }

    private static readonly Regex Entry = new(
        "VerifiableContractMetadata\\(\"(?<id>[^\"]+)\", \"(?<kind>Construct|Equality|Copy|Deconstruct)\", \"(?<expr>(?:[^\"\\\\]|\\\\.)*)\".*Field = \"(?<field>[^\"]*)\"\\)\\]",
        RegexOptions.Compiled);

    /// <summary>The <c>Construct</c> entries of <paramref name="ctorId"/>, as member → expression.</summary>
    private static Dictionary<string, string> Projection(string metadata, string ctorId) =>
        Entry.Matches(metadata)
            .Where(m => m.Groups["kind"].Value == "Construct" && m.Groups["id"].Value == ctorId)
            .ToDictionary(m => m.Groups["field"].Value, m => Regex.Unescape(m.Groups["expr"].Value));

    private static string? Marker(string metadata, string kind, string typeId) =>
        Entry.Matches(metadata)
            .FirstOrDefault(m => m.Groups["kind"].Value == kind && m.Groups["id"].Value == typeId)?.Groups["field"].Value;

    [Fact]
    public void PartialProperty_IsNotAStoredMember()
    {
        // The declaring part of a partial property has accessors without bodies, like an auto-property, but the
        // implementing part computes it: it is not a member a constructor sets, nor one Equals or `with` copies (#254).
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed partial class Pc
            {
                private readonly int _x;
                public Pc(int x) { _x = x; }
                public partial int X { get; }
                public partial int X { get => _x + 1; }
            }
            [Verifiable] public sealed partial record Pr(int A)
            {
                public partial int B { get; }
                public partial int B { get => A * 2; }
            }
            [Verifiable] public sealed partial record Pf(int A)
            {
                public partial int C { get; set; }
                public partial int C { get => field; set => field = value + 1; }
            }
            """);

        Assert.DoesNotContain("X", Projection(metadata, "M:Lib.Pc.#ctor(System.Int32)").Keys, StringComparer.Ordinal);
        var pr = Projection(metadata, "M:Lib.Pr.#ctor(System.Int32)");
        Assert.Equal(["A"], pr.Keys, StringComparer.Ordinal);
        Assert.Equal("A", Marker(metadata, "Equality", "T:Lib.Pr"));
        // A `field` in the implementing part is state other assemblies cannot model: Equals compares it, so there is no
        // equality marker. (`with` still copies every field, the hidden one too.)
        Assert.Null(Marker(metadata, "Equality", "T:Lib.Pf"));
        Assert.Equal("A", Marker(metadata, "Copy", "T:Lib.Pf"));
    }

    [Fact]
    public void PositionalRecord_SetsEachPropertyFromItsParameter()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed record Pair(int A, string B);
            """);

        var p = Projection(metadata, "M:Lib.Pair.#ctor(System.Int32,System.String)");
        Assert.Equal("A", p["A"]);
        Assert.Equal("B", p["B"]);
        Assert.Equal(2, p.Count);
        Assert.Equal("A,B", Marker(metadata, "Equality", "T:Lib.Pair"));
        Assert.Equal("A,B", Marker(metadata, "Copy", "T:Lib.Pair"));
        // The copy constructor is not something other assemblies call.
        Assert.DoesNotContain("#ctor(Lib.Pair)", metadata);
    }

    [Fact]
    public void InitializersAndBodies_AreFollowed()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public class I { public int X { get; init; } = 5; public int Y { get; set; } }
            [Verifiable] public record R { public R(int x) { Spec.Requires(x > 0, "positive"); X = x + 1; Y = X * 2; } public int X { get; } public int Y { get; } }
            [Verifiable] public record Q(int X) { public int X { get; } = X + 1; }
            [Verifiable] public record K(int X) { public int Y { get; init; } = X * 2; }
            [Verifiable] public sealed record Chained(int X) { public Chained() : this(7) { } }
            [Verifiable] public record BaseRec(int Z);
            [Verifiable] public sealed record Derived(int X) : BaseRec(X + 1);
            """);

        var i = Projection(metadata, "M:Lib.I.#ctor");
        Assert.Equal("5", i["X"]);
        Assert.Equal("default(int)", i["Y"]);

        var r = Projection(metadata, "M:Lib.R.#ctor(System.Int32)");
        Assert.Equal("x + 1", r["X"]);
        Assert.Equal("(x + 1) * 2", r["Y"]);

        // An explicit property declaration replaces the positional one: its initializer, not the parameter, sets it.
        Assert.Equal("X + 1", Projection(metadata, "M:Lib.Q.#ctor(System.Int32)")["X"]);

        var k = Projection(metadata, "M:Lib.K.#ctor(System.Int32)");
        Assert.Equal("X", k["X"]);
        Assert.Equal("X * 2", k["Y"]);

        Assert.Equal("(7)", Projection(metadata, "M:Lib.Chained.#ctor")["X"]);

        var d = Projection(metadata, "M:Lib.Derived.#ctor(System.Int32)");
        Assert.Equal("X", d["X"]);
        Assert.Equal("(X + 1)", d["Z"]);
        // A record with a base record is not marked: the base's Equals and copy run too.
        Assert.Null(Marker(metadata, "Equality", "T:Lib.Derived"));
    }

    [Fact]
    public void AMemberNameTwoStoredMembersShare_HasNoEntry()
    {
        // #249: HD.Size hides HB.Size. An entry names its member only by its name, so a caller would not know which of
        // the two it sets: the constructor gets no Size entry (today it gets no entries at all).
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public record HB { public int Size { get; init; } public int Other { get; init; } }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } public HD(int s) { Size = s; Other = 2; } }
            """);

        var d = Projection(metadata, "M:Lib.HD.#ctor(System.Int32)");
        Assert.False(d.ContainsKey("Size"));
    }

    [Fact]
    public void ConstructorThatIsNotAProjection_HasNoEntries()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            public static class Log { public static void Write(int x) { } }
            [Verifiable] public sealed class Logged { public Logged(int x) { Log.Write(x); X = x; } public int X { get; } }
            [Verifiable] public sealed class Branchy { public Branchy(int x) { if (x > 0) X = x; } public int X { get; } }
            [Verifiable] public sealed class Escapes { public Escapes(int x) { X = Twice(this); } public int X { get; } public static int Twice(Escapes e) => 2; }
            [Verifiable] public sealed class Computed { public Computed(int x) { X = x; } public int X { get; private set; } public int Y { get => X; set { X = value; } } }
            [Verifiable] public sealed class SetsComputed { public SetsComputed(int x) { Y = x; } public int X { get; private set; } public int Y { get => X; set { X = value; } } }
            """);

        Assert.Empty(Projection(metadata, "M:Lib.Logged.#ctor(System.Int32)"));
        Assert.Empty(Projection(metadata, "M:Lib.Branchy.#ctor(System.Int32)"));
        Assert.Empty(Projection(metadata, "M:Lib.Escapes.#ctor(System.Int32)"));
        Assert.Equal("x", Projection(metadata, "M:Lib.Computed.#ctor(System.Int32)")["X"]);
        // Assigning a property with a hand-written setter runs code: not a projection.
        Assert.Empty(Projection(metadata, "M:Lib.SetsComputed.#ctor(System.Int32)"));
    }

    [Fact]
    public void InitializerThatCannotBeExported_LeavesOnlyItsMemberUnknown()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed class C
            {
                public C(int x) { X = x; }
                public int X { get; }
                public int Y { get; } = Seed();
                private static int Seed() => 3;
            }
            """);

        var c = Projection(metadata, "M:Lib.C.#ctor(System.Int32)");
        Assert.Equal("x", c["X"]);
        Assert.False(c.ContainsKey("Y"));
    }

    [Fact]
    public void NonVerifiableTypes_AndHiddenConstructors_AreNotExported()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            public sealed record Plain(int X);
            [Verifiable] public sealed record Hidden { internal Hidden(int x) { X = x; } public Hidden() { } public int X { get; init; } }
            """) ?? string.Empty;

        // A type that is not [Verifiable] has no construction projection or markers. (Its members the compiler wrote, and
        // its trivial accessors, still get Checked and CompilerWritten entries, #250.)
        Assert.DoesNotContain(Entry.Matches(metadata), m => m.Groups["id"].Value.Contains("Lib.Plain", StringComparison.Ordinal));
        Assert.Empty(Projection(metadata, "M:Lib.Hidden.#ctor(System.Int32)"));
        Assert.Equal("default(int)", Projection(metadata, "M:Lib.Hidden.#ctor")["X"]);
    }

    [Fact]
    public void EqualityMarker_OnlyWhenEqualsComparesExactlyTheVisibleMembers()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public readonly record struct Pt(int X, int Y);
            [Verifiable] public sealed record Secret(int X) { private readonly int _hidden = X * 2; public int Hidden() => _hidden; }
            [Verifiable] public sealed record Captures(int X) { public int Twice() => X * 2; }
            [Verifiable] public sealed record Custom(int X) { public bool Equals(Custom? other) => true; public override int GetHashCode() => 0; }
            [Verifiable] public record Open(int X);
            [Verifiable] public sealed record PrivateProp(int X) { private int Y { get; init; } }
            [Verifiable] public sealed record CopyCtor(int X) { private CopyCtor(CopyCtor o) { X = o.X + 1; } }
            """);

        Assert.Equal("X,Y", Marker(metadata, "Equality", "T:Lib.Pt"));
        Assert.Null(Marker(metadata, "Copy", "T:Lib.Pt")); // a struct's `with` is a plain copy anyway
        Assert.Null(Marker(metadata, "Equality", "T:Lib.Secret"));
        Assert.Equal("X", Marker(metadata, "Equality", "T:Lib.Captures")); // X is the positional property, not a capture
        Assert.Null(Marker(metadata, "Equality", "T:Lib.Custom"));
        Assert.Null(Marker(metadata, "Equality", "T:Lib.Open"));
        Assert.Null(Marker(metadata, "Copy", "T:Lib.Open"));
        Assert.Null(Marker(metadata, "Equality", "T:Lib.PrivateProp"));
        Assert.Equal("X", Marker(metadata, "Equality", "T:Lib.CopyCtor"));
        Assert.Null(Marker(metadata, "Copy", "T:Lib.CopyCtor"));
    }

    [Fact]
    public void DeconstructMarker_OnlyForTheCompilersDeconstructOfVisiblePositionalProperties()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed record Pair(int B, int A);
            [Verifiable] public readonly record struct Pt(int X, int Y);
            [Verifiable] public sealed record Own(int X, int Y) { public void Deconstruct(out int y, out int x) { y = Y; x = X; } }
            [Verifiable] public sealed record Redeclared(int X) { public int X { get; init; } = X; }
            [Verifiable] public record Open(int X);
            [Verifiable] public sealed record Hidden(int X) { private int X { get; init; } = X; }
            [Verifiable] public sealed record Empty();
            """);

        Assert.Equal("B,A", Marker(metadata, "Deconstruct", "T:Lib.Pair")); // in parameter order
        Assert.Equal("X,Y", Marker(metadata, "Deconstruct", "T:Lib.Pt"));
        Assert.Null(Marker(metadata, "Deconstruct", "T:Lib.Own"));
        Assert.Null(Marker(metadata, "Deconstruct", "T:Lib.Redeclared")); // not the positional property
        Assert.Null(Marker(metadata, "Deconstruct", "T:Lib.Open"));
        Assert.Null(Marker(metadata, "Deconstruct", "T:Lib.Hidden"));
        Assert.Null(Marker(metadata, "Deconstruct", "T:Lib.Empty"));
    }

    [Fact]
    public void ClassPrimaryConstructor_InitializersReadTheParameters()
    {
        var metadata = Run("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed class Holder(int seed) { public int X { get; } = seed + 1; public int Read() => seed; }
            """);

        // `seed` is also captured (Read uses it), in a field other assemblies cannot see; X is still known.
        Assert.Equal("seed + 1", Projection(metadata, "M:Lib.Holder.#ctor(System.Int32)")["X"]);
    }

    /// <summary>
    /// Issue #131 (A3): a constructor that calls a framework member is projected only when the analyzer trusts that call in
    /// code and in specifications (the manifest, with its argument gate), so the generator never calls pure what the analyzer
    /// refuses: <c>int.Parse</c> and <c>string.Format</c> were pure before (all of <c>int</c> and <c>string</c> were).
    /// </summary>
    [Fact]
    public void FrameworkCalls_AreProjectedOnlyWhenTheManifestTrustsThem()
    {
        var metadata = Run("""
            using System;
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public sealed class Larger { public Larger(int a, int b) { X = Math.Max(a, b); } public int X { get; } }
            [Verifiable] public sealed class Magnitude { public Magnitude(double x) { X = double.Abs(x); } public double X { get; } }
            [Verifiable] public sealed class Cents { public Cents(decimal d) { X = Math.Round(d, 2); } public decimal X { get; } }
            [Verifiable] public sealed class Parsed { public Parsed(string s) { X = int.Parse(s); } public int X { get; } }
            [Verifiable] public sealed class Formatted { public Formatted(int a) { X = string.Format("{0}", a); } public string X { get; } }
            [Verifiable] public sealed class Rounded { public Rounded(decimal d, int n) { X = Math.Round(d, n); } public decimal X { get; } }
            [Verifiable] public sealed class Digit { public Digit(char c) { X = char.IsDigit(c); } public bool X { get; } }
            [Verifiable] public sealed class Truth { public Truth(string s) { X = bool.TryParse(s, out var b) && b; } public bool X { get; } }
            """);

        Assert.Contains("Max", Projection(metadata, "M:Lib.Larger.#ctor(System.Int32,System.Int32)")["X"]);
        Assert.Contains("Abs", Projection(metadata, "M:Lib.Magnitude.#ctor(System.Double)")["X"]);
        Assert.Contains("Round", Projection(metadata, "M:Lib.Cents.#ctor(System.Decimal)")["X"]);
        Assert.Empty(Projection(metadata, "M:Lib.Parsed.#ctor(System.String)"));
        Assert.Empty(Projection(metadata, "M:Lib.Formatted.#ctor(System.Int32)"));
        // The digits argument of Math.Round(decimal, int) must be a constant (the manifest's argument gate).
        Assert.Empty(Projection(metadata, "M:Lib.Rounded.#ctor(System.Decimal,System.Int32)"));
        // char.IsDigit is modelled in code and in specifications since #201 (exact on ASCII), so it is projected.
        Assert.Contains("IsDigit", Projection(metadata, "M:Lib.Digit.#ctor(System.Char)")["X"]);
        // bool.TryParse binds an out local, so it is trusted in code only, not in a specification, where a projection is read.
        Assert.Empty(Projection(metadata, "M:Lib.Truth.#ctor(System.String)"));
    }
}
