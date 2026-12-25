using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// What a proof believes of a static (#364): a fact is believed of one only if the build that declares it proved it where
/// it is set, and nothing can change it later. Each cell is a static that holds a good or a bad value, handed by proved code
/// to a proved reader, in one assembly and across two, and run. A form or a fact with no row fails
/// <see cref="Every_cell_has_a_row"/>.
/// </summary>
public class StaticBeliefTests
{
    private static readonly (string Name, string T, string Good, string Bad, string Param, string Use)[] Facts =
    [
        ("NonNull", "Box", "new Box(1)", "default(Box)!", "", "w.V"),
        ("NonDefaultMember", "W", "new W(ImmutableArray<int>.Empty)", "default(W)", "", "w.M.Length"),
        ("NonDefaultArray", "ImmutableArray<int>", "ImmutableArray<int>.Empty", "default(ImmutableArray<int>)", "[NonDefault] ", "w.Length"),
        ("Alias", "Pos", "Pos.From(1)", "default(Pos)", "", "100 / w.Value"),
        ("Invariant", "Rule", "new Rule(1)", "new Rule(0)", "", "100 / w.V"),
        ("Enum", "Color", "Color.Red", "default(Color)", "", "100 / (w == Color.Red || w == Color.Blue ? 1 : 0)"),
    ];

    private static readonly (string Name, string Holder, string Read)[] Forms =
    [
        ("ReadonlyField", "public static class S { public static readonly {T} Z = {V}; }", "S.Z"),
        ("GetOnly", "public static class S { public static {T} Z { get; } = {V}; }", "S.Z"),
        ("StaticConstructor", "public static class S { public static {T} Z { get; } static S() { Z = {V}; } }", "S.Z"),
        ("ConstructorField", "public static class S { public static readonly {T} Z; static S() { Z = {V}; } }", "S.Z"),
        ("PrivateSetter", "public static class S { public static {T} Z { get; private set; } = {V}; }", "S.Z"),
        ("Setter", "public static class S { public static {T} Z { get; set; } = {V}; }", "S.Z"),
        ("MutableField", "public static class S { public static {T} Z = {V}; }", "S.Z"),
        ("Computed", "public static class S { public static {T} Z => {V}; }", "S.Z"),
        ("UncheckedSetter", "public static class S { public static {T} Z { get; [Unverifiable] set; } = {V}; }", "S.Z"),
        ("Interface", "public interface S { static {T} Z { get; } = {V}; }", "S.Z"),
        ("GenericType", "public static class S<TOwner> { public static {T} Z { get; } = {V}; }", "S<int>.Z"),
    ];

    private const string Types =
        "public sealed record Box(int V);\n" +
        "[Verifiable] public enum Color { Red = 1, Blue = 2 }\n" +
        "public readonly record struct Rule(int V) { [Invariant] public bool Positive => V > 0; }\n" +
        "[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }\n" +
        "public readonly record struct W([property: NonDefault] ImmutableArray<int> M);\n";

    private static string Head => "#nullable enable\nusing System.Collections.Immutable;\nusing Verifiable.Contracts;\n[assembly: Verifiable]\n";

    private static async Task<(string Verdict, byte[] Image)> Build(string source, string name, byte[]? library, bool nonDefaultArrays = false)
    {
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal);
        if (nonDefaultArrays)
        {
            properties["build_property.VerifiableNonDefaultImmutableArrays"] = "true";
        }

        var compilation = AnalyzerTestHarness.LibraryCompilation(
            source, name, buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators(),
            library is null ? null : [MetadataReference.CreateFromImage(library)]);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            return (string.Join(' ', errors.Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), []);
        }

        var diagnostics = await compilation.WithAnalyzers(
            [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer(), new InboundBoundaryAnalyzer()],
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(properties)))
            .GetAllDiagnosticsAsync().ConfigureAwait(false);
        var refused = string.Join(' ', diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        return (refused, image.ToArray());
    }

    private static bool Threw(byte[]? library, byte[] app)
    {
        var context = new AssemblyLoadContext("static-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        if (library is not null)
        {
            context.Resolving += (load, name) => string.Equals(name.Name, "Lib", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(library)) : null;
        }

        var assembly = context.LoadFromStream(new MemoryStream(app));
        try
        {
            assembly.GetType("P.A", throwOnError: true)!.GetMethod("Use")!.Invoke(obj: null, parameters: null);
            return false;
        }
        catch (TargetInvocationException ex)
        {
            var inner = ex.InnerException is TypeInitializationException t ? t.InnerException : ex.InnerException;
            Assert.True(inner is NullReferenceException or DivideByZeroException, inner?.ToString());
            return true;
        }
    }

    private static string Ran(byte[]? library, byte[] app) => Threw(library, app) ? "throws" : "runs";

    /// <summary>What refuses the library's build (or, in one assembly, the build), then the consumer's; and whether it throws.</summary>
    private static async Task<string> Observe(string form, string fact, bool good, bool across)
    {
        var h = Forms.Single(x => string.Equals(x.Name, form, StringComparison.Ordinal));
        var f = Facts.Single(x => string.Equals(x.Name, fact, StringComparison.Ordinal));
        var value = good ? f.Good : f.Bad;
        var holder = h.Holder.Replace("{T}", f.T, StringComparison.Ordinal).Replace("{V}", value, StringComparison.Ordinal);
        var declarations = $"{Types}{holder}\npublic static class L {{ public static int Read({f.Param}{f.T} w) => {f.Use}; }}\n";
        var consumer = $"public static class A {{ public static int Use() => L.Read({h.Read}); }}\n";
        if (!across)
        {
            var (verdict, image) = await Build($"{Head}namespace P;\n{declarations}{consumer}", "One", library: null).ConfigureAwait(false);
            return image.Length == 0 ? verdict : $"{verdict}|{Ran(library: null, image)}";
        }

        var (libraryVerdict, library) = await Build($"{Head}namespace P;\n{declarations}", "Lib", library: null).ConfigureAwait(false);
        if (library.Length == 0)
        {
            return libraryVerdict;
        }

        var (appVerdict, app) = await Build($"{Head}namespace P;\n{consumer}", "App", library).ConfigureAwait(false);
        return app.Length == 0 ? $"{libraryVerdict}/{appVerdict}" : $"{libraryVerdict}/{appVerdict}|{Ran(library, app)}";
    }

    /// <summary>
    /// Each form: what the form itself draws, and for each of <see cref="Facts"/> whether the good value is believed
    /// (<c>y</c>) in one assembly and across two. A bad value is refused where it is believed, by the declaring build.
    /// </summary>
    private static readonly Dictionary<string, (string Draws, string One, string Two)> Table = new(StringComparer.Ordinal)
    {
        ["ReadonlyField"] = ("", "y-----", "y-----"),
        ["GetOnly"] = ("", "y-----", "yy-yyy"),
        ["StaticConstructor"] = ("VER001", "y-----", "yy-yyy"),
        ["ConstructorField"] = ("VER001", "y-----", "y-----"),
        ["PrivateSetter"] = ("VER001", "y-----", "yy-yyy"),
        ["Setter"] = ("VER001", "y-----", "yy-yyy"),
        ["MutableField"] = ("VER004", "------", "------"),
        ["Computed"] = ("", "yy-yyy", "yy-yyy"),
        ["UncheckedSetter"] = ("VER001", "y-----", "yy-yyy"),
        ["Interface"] = ("", "y-----", "yy-yyy"),
        ["GenericType"] = ("", "y-----", "yy-yyy"),
    };

    public static IEnumerable<object[]> Cells() =>
        from h in Forms from f in Facts select new object[] { h.Name, f.Name };

    [Fact]
    public void Every_cell_has_a_row()
    {
        Assert.Equal(Forms.Select(h => h.Name).Order(StringComparer.Ordinal), Table.Keys.Order(StringComparer.Ordinal));
        Assert.All(Table.Values, row => Assert.Equal((Facts.Length, Facts.Length), (row.One.Length, row.Two.Length)));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task A_static_is_believed_only_where_it_was_asked(string form, string fact)
    {
        var (draws, one, two) = Table[form];
        var at = Array.FindIndex(Facts, f => string.Equals(f.Name, fact, StringComparison.Ordinal));
        static string With(string draws, bool refused) =>
            string.Join(' ', new[] { draws, refused ? "VER102" : "" }.Where(x => x.Length > 0));
        var readDraws = string.Equals(form, "MutableField", StringComparison.Ordinal) ? "VER004" : "";

        Assert.Equal($"{With(draws, one[at] != 'y')}|runs", await Observe(form, fact, good: true, across: false));
        Assert.Equal($"{draws}/{With(readDraws, two[at] != 'y')}|runs", await Observe(form, fact, good: true, across: true));

        var alone = await Observe(form, fact, good: false, across: false);
        Assert.EndsWith("|throws", alone, StringComparison.Ordinal);
        Assert.Contains("VER102", alone, StringComparison.Ordinal);

        var across = await Observe(form, fact, good: false, across: true);
        Assert.EndsWith("|throws", across, StringComparison.Ordinal);
        var sides = across[..across.IndexOf('|', StringComparison.Ordinal)].Split('/');
        Assert.True(sides[0].Contains("VER102", StringComparison.Ordinal) || two[at] != 'y' && sides[1].Contains("VER102", StringComparison.Ordinal), across);
    }

    /// <summary>
    /// With the setting on, the declaring build asks a bare array of a static property. Such a library is withheld
    /// (VER109), so this closes nothing across assemblies.
    /// </summary>
    [Theory]
    [InlineData("GetOnly")]
    [InlineData("GenericType")]
    public async Task With_the_setting_on_the_declaring_build_asks_a_bare_array(string form)
    {
        var holder = Forms.Single(x => string.Equals(x.Name, form, StringComparison.Ordinal)).Holder.Replace("{T}", "ImmutableArray<int>", StringComparison.Ordinal);

        var bad = await Build($"{Head}namespace P;\n{holder.Replace("{V}", "default", StringComparison.Ordinal)}\n", "Lib", library: null, nonDefaultArrays: true);
        var good = await Build($"{Head}namespace P;\n{holder.Replace("{V}", "ImmutableArray<int>.Empty", StringComparison.Ordinal)}\n", "Lib", library: null, nonDefaultArrays: true);

        Assert.Equal(("VER102", ""), (bad.Verdict, good.Verdict));
    }

    /// <summary>With the setting on, a loop assumes at its head that an array it carries is initialized, so each way in is asked.</summary>
    [Theory]
    [InlineData("ImmutableArray<int>.Empty", "s = a.Length; a = default;", true)]
    [InlineData("ImmutableArray<int>.Empty", "s = a.Length; a = ImmutableArray<int>.Empty;", false)]
    [InlineData("default", "a = ImmutableArray<int>.Empty;", true)]
    public async Task A_bare_array_that_a_loop_changes_is_asked(string start, string body, bool broken)
    {
        var (verdict, image) = await Build(
            $$"""
            {{Head}}namespace P;
            public static class A
            {
                public static int Use() => Run(1) > Run(0) ? 1 : 0;
                public static int Run(int n)
                {
                    Spec.Requires(n >= 0 && n <= 1);
                    ImmutableArray<int> a = {{start}};
                    var i = 0; var s = 0;
                    while (i < n * 2)
                    {
                        Spec.LoopInvariant(i >= 0 && i <= n * 2);
                        Spec.Decreases(n * 2 - i);
                        {{body}}
                        i = i + 1;
                    }

                    return a.Length;
                }
            }
            """,
            "One", library: null, nonDefaultArrays: true);

        Assert.Equal(broken ? "VER102" : "", verdict);
        Assert.Equal(broken, Threw(library: null, image));
    }

    /// <summary>How a consumer can read a static: what it declares in the library, and the body that reads <c>S.Z</c>.</summary>
    private static readonly (string Name, string Library, string Body)[] Reads =
    [
        ("Member", "", "return {USE};"),
        ("Method", "", "return L.Read(S.Z);"),
        ("Operator", "public readonly record struct Op(int N) { public static int operator +(Op a, {P}{T} w) => a.N + ({BODY}); }\n", "return new Op(0) + S.Z;"),
        ("Switch", "", "return S.Z switch { var x => L.Read(x) };"),
        ("In", "public static class I { public static int Read({P}in {T} w) => {BODY}; }\n", "return I.Read(in S.Z);"),
        ("Copy", "", "var copy = S.Z; return L.Read(copy);"),
        ("Nullable", "", "{T}? n = S.Z; return n.HasValue ? L.Read(n.Value) : 0;"),
        ("Element", "", "var all = ImmutableArray.Create(S.Z); return L.Read(all[0]);"),
    ];

    /// <summary>
    /// The facts a reader of a field's type assumes. Non-null is left out (the library's build refuses a null), and so is a
    /// bare array, which no type says is initialized: its row is an array of values that have the member.
    /// </summary>
    private static readonly (string Name, string T, string Good, string Bad, string Param, string Use)[] FieldFacts =
    [
        .. Facts.Where(f => f.Name is not ("NonNull" or "NonDefaultArray")),
        ("Elements", "ImmutableArray<W>", "ImmutableArray<W>.Empty", "ImmutableArray.Create(default(W))", "", "w.IsDefaultOrEmpty ? 0 : w[0].M.Length"),
    ];

    public static IEnumerable<object[]> FieldReads() =>
        from r in Reads from f in FieldFacts select new object[] { r.Name, f.Name };

    /// <summary>
    /// A library's <c>static readonly</c> field is not asked where it is set, so no consumer may believe it (non-null
    /// aside, which the library's build refuses). A change that starts to believe one accepts these programs, which throw.
    /// </summary>
    [Theory]
    [MemberData(nameof(FieldReads))]
    public async Task A_readonly_field_of_a_library_is_not_believed(string read, string fact)
    {
        var r = Reads.Single(x => string.Equals(x.Name, read, StringComparison.Ordinal));
        var f = FieldFacts.Single(x => string.Equals(x.Name, fact, StringComparison.Ordinal));
        string Fill(string text) => text.Replace("{T}", f.T, StringComparison.Ordinal).Replace("{P}", f.Param, StringComparison.Ordinal)
            .Replace("{BODY}", f.Use, StringComparison.Ordinal)
            .Replace("{USE}", f.Use.Replace("w.", "S.Z.", StringComparison.Ordinal).Replace("w ==", "S.Z ==", StringComparison.Ordinal).Replace("w[", "S.Z[", StringComparison.Ordinal), StringComparison.Ordinal);
        var holder = Fill(Forms.Single(x => string.Equals(x.Name, "ReadonlyField", StringComparison.Ordinal)).Holder).Replace("{V}", f.Bad, StringComparison.Ordinal);

        var (_, library) = await Build(
            $"{Head}namespace P;\n{Types}{holder}\npublic static class L {{ public static int Read({f.Param}{f.T} w) => {f.Use}; }}\n{Fill(r.Library)}",
            "Lib", library: null);
        var (verdict, app) = await Build(
            $"{Head}namespace P;\npublic static class A {{ public static int Use() {{ {Fill(r.Body)} }} }}\n", "App", library);

        Assert.Contains("VER102", verdict, StringComparison.Ordinal);
        Assert.True(Threw(library, app));
    }

    /// <summary>Other ways into a library's <c>static readonly</c> field, none of them believed either.</summary>
    [Theory]
    [InlineData("public static readonly ImmutableArray<W> Z = ImmutableArray.Create(default(W));", "", "S.Z.IsDefaultOrEmpty ? 0 : L.Read(S.Z[0])")]
    [InlineData("public static readonly Nest Z = new(default);", "", "S.Z.Inner.M.Length")]
    [InlineData("public static readonly Box<W> Z = new(default);", "", "L.Read(S.Z.Item)")]
    [InlineData("public static readonly W Z = default;", "using static P.S;\n", "L.Read(Z)")]
    public async Task A_readonly_field_of_a_library_is_not_believed_through(string member, string usings, string read)
    {
        var (_, library) = await Build(
            $"{Head}namespace P;\n{Types}public readonly record struct Nest(W Inner);\npublic readonly record struct Box<T>(T Item);\n" +
            $"public static class S {{ {member} }}\npublic static class L {{ public static int Read(W w) => w.M.Length; }}\n",
            "Lib", library: null);
        var (verdict, app) = await Build(
            $"{Head.Replace("[assembly", usings + "[assembly", StringComparison.Ordinal)}namespace P;\npublic static class A {{ public static int Use() => {read}; }}\n",
            "App", library);

        Assert.Contains("VER102", verdict, StringComparison.Ordinal);
        Assert.True(Threw(library, app));
    }

    private const string Status =
        "public readonly record struct Status(int Code) { [Invariant] public bool Positive => Code > 0; }\n" +
        "public readonly record struct Holds(Status Inner);\n" +
        "public readonly record struct Page(Status Kind, int N);\n" +
        "[Verifiable] public enum Color { Red = 1, Blue = 2 }\n";

    /// <summary>A <c>static readonly</c> field is not believed, so setting one from what is not proved is ordinary code.</summary>
    [Theory]
    [InlineData("public static readonly Status Active = new(1); public static readonly ImmutableArray<Status> All = [Active];")]
    [InlineData("public static readonly Status A = new(1); public static readonly Status B = A;")]
    [InlineData("public static readonly Page Default = new(new(1), 5); public static readonly Page Zero = Default with { N = 0 };")]
    [InlineData("public static readonly Status Std = new(1); public static readonly Holds H = new(Std);")]
    [InlineData("private static readonly Color None = default(Color);")]
    public async Task A_readonly_field_set_from_ordinary_code_is_accepted(string members)
    {
        var (verdict, _) = await Build($"{Head}namespace P;\n{Status}public static class S {{ {members} }}\n", "Lib", library: null);

        Assert.Equal("", verdict);
    }

    /// <summary>A get-only property is believed, so what it is set to is asked, and the message says what works.</summary>
    [Theory]
    [InlineData("public static readonly Status Active = new(1); public static ImmutableArray<Status> All { get; } = [Active];")]
    [InlineData("public static W Z { get; } = default;")]
    public async Task A_refused_property_says_what_works_in_its_first_line(string members)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(
            $"{Head}namespace P;\n{Status}public readonly record struct W([property: NonDefault] ImmutableArray<int> M);\npublic static class S {{ {members} }}\n", "Lib", buildProperties: null,
            AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: null);

        var diagnostics = await compilation.WithAnalyzers([new VerifiableSmtAnalyzer()]).GetAllDiagnosticsAsync();

        var refusal = Assert.Single(diagnostics, d => d.Id == "VER102");
        // The first line is what a build prints.
        Assert.Contains("use a `static readonly` field", refusal.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split('\n')[0], StringComparison.Ordinal);
    }
}
