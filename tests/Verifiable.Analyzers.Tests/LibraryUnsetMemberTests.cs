using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>new</c> of a library's type that leaves a member at a default its type forbids (#366): each kind of stored member,
/// in each kind of type. The library is compiled with the generators that record a checked build, and every refused
/// program is also run, to show that the member really is null.
/// </summary>
public class LibraryUnsetMemberTests
{
    public enum MemberKind
    {
        InitProperty, Field, Required, SetByCaller, LibraryInitializer, ConstructorSets, ConstructorSetsOnOnePath,
        SetsRequiredMembersUnset, SetsRequiredThroughThis, PrivateSetter, PrivateFieldRead, Nullable, ThenWith,
    }

    public enum TypeForm
    {
        Record, Class, Struct, RecordStruct, Generic, LibraryDerived, CallerDerived,
    }

    private static readonly IReadOnlyDictionary<MemberKind, bool> Refused = new Dictionary<MemberKind, bool>
    {
        [MemberKind.InitProperty] = true,
        [MemberKind.Field] = true,
        [MemberKind.Required] = false,
        [MemberKind.SetByCaller] = false,
        [MemberKind.LibraryInitializer] = false,
        [MemberKind.ConstructorSets] = false,
        [MemberKind.ConstructorSetsOnOnePath] = true,
        [MemberKind.SetsRequiredMembersUnset] = true,
        [MemberKind.SetsRequiredThroughThis] = true,
        [MemberKind.PrivateSetter] = true,
        [MemberKind.PrivateFieldRead] = true,
        [MemberKind.Nullable] = false,
        [MemberKind.ThenWith] = true,
    };

    private sealed record Cell(MemberKind Member, TypeForm Form)
    {
        public string Name => $"{Form}{Member}";
        public bool IsGeneric => Form == TypeForm.Generic;

        // Not C#: a generic library cannot make a T, a struct has no derived type, and only a record has `with`.
        public bool Exists =>
            !(IsGeneric && Member is MemberKind.LibraryInitializer or MemberKind.ConstructorSets or MemberKind.ConstructorSetsOnOnePath) &&
            !(Member == MemberKind.ThenWith && Form is TypeForm.Class) && !NeedsItsOwnConstructor;

        // A derived form cannot call the library's constructor that takes an argument without declaring one.
        private bool NeedsItsOwnConstructor =>
            Member == MemberKind.SetsRequiredThroughThis && Form is TypeForm.LibraryDerived or TypeForm.CallerDerived;

        private string Declared(string name)
        {
            var type = IsGeneric ? "T" : "Square";
            return Member switch
            {
                MemberKind.Field => $"public {type} S;",
                MemberKind.Required => $"public required {type} S {{ get; init; }}",
                MemberKind.LibraryInitializer => $"public {type} S {{ get; init; }} = new Square(1); public {name}() {{ }}",
                MemberKind.ConstructorSets => $"public {type} S {{ get; init; }} public {name}() {{ S = new Square(1); }}",
                MemberKind.ConstructorSetsOnOnePath => $"public {type} S {{ get; init; }} public {name}() {{ if (Flag.Off) {{ S = new Square(1); }} }}",
                MemberKind.SetsRequiredMembersUnset => $"public required {type} S {{ get; init; }} [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public {name}() {{ }}",
                MemberKind.SetsRequiredThroughThis => $"public required {type} S {{ get; init; }} public {name}() {{ }} [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public {name}(int x) : this() {{ }}",
                MemberKind.PrivateSetter => $"public {type} S {{ get; private set; }}",
                MemberKind.PrivateFieldRead => $"private readonly {type} _s; public {type} S => _s;",
                MemberKind.Nullable => $"public {type}? S {{ get; init; }}",
                _ => $"public {type} S {{ get; init; }}",
            };
        }

        public string Declaration()
        {
            var shape = Form switch
            {
                TypeForm.Class => "sealed class",
                TypeForm.Struct => "struct",
                TypeForm.RecordStruct => "record struct",
                TypeForm.CallerDerived => "record",
                _ => "sealed record",
            };
            if (Form != TypeForm.LibraryDerived)
            {
                return $"[Verifiable] public {shape} {Name}{(IsGeneric ? "<T>" : "")} {{ {Declared(Name)} }}";
            }

            // C# makes the derived constructor repeat the attribute.
            var repeated = Member == MemberKind.SetsRequiredMembersUnset
                ? $"{{ [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public {Name}() {{ }} }}"
                : ";";
            return $"[Verifiable] public record {Name}Base {{ {Declared(Name + "Base")} }}\n" +
                $"[Verifiable] public sealed record {Name} : {Name}Base{repeated}";
        }

        public string Make()
        {
            var made = Name + (IsGeneric ? "<Square>" : "");
            if (Form == TypeForm.CallerDerived)
            {
                made = "My" + Name;
            }

            var creation = Member switch
            {
                MemberKind.Required or MemberKind.SetByCaller => $"new {made} {{ S = new Square(1) }}",
                MemberKind.SetsRequiredThroughThis => $"new {made}(1)",
                MemberKind.ThenWith => $"new {made}() with {{ S = new Square(1) }}",
                _ => $"new {made}()",
            };
            return $"public static object {Name}() => {creation};";
        }
    }

    private static IEnumerable<Cell> Cells() =>
        from member in Enum.GetValues<MemberKind>()
        from form in Enum.GetValues<TypeForm>()
        let cell = new Cell(member, form)
        where cell.Exists
        select cell;

    private const string Shared = "[Verifiable] public sealed record Square(int Side);\npublic static class Flag { public static readonly bool Off; }\n";

    private static (byte[] Image, MetadataReference Reference) Library(string source, bool checkedBuild = true, MetadataReference? on = null, string name = "Lib")
    {
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            "#nullable enable\nusing Verifiable.Contracts;\n" + source, name, buildProperties: null,
            checkedBuild ? AnalyzerTestHarness.CreateLibraryGenerators() : AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), on is null ? null : [on]);
        using var emitted = new MemoryStream();
        var result = compiled.Emit(emitted);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        return (emitted.ToArray(), MetadataReference.CreateFromImage(emitted.ToArray()));
    }

    private static CSharpCompilation Consumer(string source, params MetadataReference[] libraries)
    {
        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText("#nullable enable\nusing Verifiable.Contracts;\n" + source, path: "App.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(libraries),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return compilation;
    }

    /// <summary>The names of the members of the consumer that this rule's <c>VER008</c> is reported in; other rules of a struct aside.</summary>
    private static async Task<List<string>> RefusedIn(CSharpCompilation compilation, bool optIn, string? setting = null)
    {
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal);
        if (optIn)
        {
            properties["build_property.VerifiableEnforceInboundBoundary"] = "true";
        }

        if (setting is not null)
        {
            properties[setting] = "true";
        }

        var diagnostics = await compilation.WithAnalyzers(
            [new InboundBoundaryAnalyzer()],
            new AnalyzerOptions(additionalFiles: [], AnalyzerTestHarness.GeneratorOptions(properties))).GetAllDiagnosticsAsync().ConfigureAwait(false);
        var text = await compilation.SyntaxTrees.First().GetTextAsync().ConfigureAwait(false);
        return diagnostics.Where(d => d.Id == "VER008" &&
                (Message(d).Contains("with `new` that leaves", StringComparison.Ordinal) || Message(d).Contains("does not record", StringComparison.Ordinal)))
            .Select(d => text.Lines[d.Location.GetLineSpan().StartLinePosition.Line].ToString().Split("object ")[1].Split('(')[0])
            .Order(StringComparer.Ordinal).ToList();
    }

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EachMemberKindInEachTypeForm(bool proved)
    {
        Assert.Equal(Enum.GetValues<MemberKind>().Order(), Refused.Keys.Order());
        var cells = Cells().ToList();
        var (image, library) = Library(Shared + string.Join('\n', cells.Select(c => c.Declaration())));
        var source = new StringBuilder();
        foreach (var cell in cells.Where(c => c.Form == TypeForm.CallerDerived))
        {
            source.Append(proved ? "[Verifiable] " : "").Append("public record My").Append(cell.Name).Append(" : ").Append(cell.Name)
                .Append(cell.Member == MemberKind.SetsRequiredMembersUnset ? $" {{ [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public My{cell.Name}() {{ }} }}\n" : ";\n");
        }

        source.Append(proved ? "[Verifiable] " : "").Append("public static class Probe\n{\n")
            .AppendJoin('\n', cells.Select(c => c.Make())).Append("\n}");
        var consumer = Consumer(source.ToString(), library);

        var refused = await RefusedIn(consumer, optIn: !proved);

        // In unproved code a consumer's own type that is not proved is walked where it crosses, so it needs no rule here.
        var expected = cells.Where(c => Refused[c.Member] && (proved || c.Form != TypeForm.CallerDerived)).Select(c => c.Name).ToList();
        Assert.Equal(expected.Order(StringComparer.Ordinal).ToList(), refused, StringComparer.Ordinal);
        Witness(consumer, image, cells);
    }

    private static void Witness(CSharpCompilation consumer, byte[] library, List<Cell> cells)
    {
        using var app = new MemoryStream();
        Assert.True(consumer.Emit(app).Success);
        app.Position = 0;
        var context = new AssemblyLoadContext("unset-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (load, name) => name.Name switch
        {
            "Lib" => load.LoadFromStream(new MemoryStream(library)),
            _ => typeof(Spec).Assembly,
        };
        var probe = context.LoadFromStream(app).GetType("Probe", throwOnError: true)!;
        foreach (var cell in cells.Where(c => c.Member != MemberKind.ThenWith))
        {
            var made = probe.GetMethod(cell.Name)!.Invoke(obj: null, parameters: null)!;
            var value = made.GetType().GetProperty("S") is { } property ? property.GetValue(made) : made.GetType().GetField("S")!.GetValue(made);
            Assert.True(value is null == (Refused[cell.Member] || cell.Member == MemberKind.Nullable), cell.Name);
        }

        GC.KeepAlive(context);
    }

    [Theory]
    [InlineData("[Verifiable] public sealed record Part(int Side);", "new H()", true)]
    [InlineData("[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Part { public static bool IsValid(int value) => value > 0; }", "new H()", true)]
    [InlineData("[Verifiable] public readonly record struct Part(int Side) { [Invariant(\"Positive.\")] public bool Positive => Side > 0; }", "new H()", true)]
    [InlineData("public enum Part { One = 1 }", "new H()", false)]
    public async Task TheMemberTypeDecides(string part, string creation, bool refused)
    {
        var (_, library) = Library(part + "\n[Verifiable] public sealed record H { public Part S { get; init; } }");
        var consumer = Consumer($"[Verifiable] public static class Probe {{\n public static object Make() => {creation}; }}", library);

        Assert.Equal(refused, (await RefusedIn(consumer, optIn: false)).Count > 0);
    }

    /// <summary>A public copy constructor runs no initializer, so what it does not assign stays unset.</summary>
    [Theory]
    [InlineData("public Square S { get; init; } = new Square(1); public H() { } public H(H other) { }", "new H(new H())", "`S`")]
    [InlineData("public Square S { get; init; } = new Square(1); public H() { } public H(H other) { }", "new H()", null)]
    public async Task ACopyConstructorRunsNoInitializer(string members, string creation, string? named)
    {
        var (_, library) = Library($"#pragma warning disable CS8618\n{Shared}[Verifiable] public sealed record H {{ {members} }}");
        var consumer = Consumer($"[Verifiable] public static class Probe {{\n public static object Make() => {creation}; }}", library);

        var diagnostics = await consumer.WithAnalyzers(
            [new InboundBoundaryAnalyzer()],
            new AnalyzerOptions(additionalFiles: [], AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))).GetAllDiagnosticsAsync();

        var reports = diagnostics.Where(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal) && Message(d).Contains("with `new` that leaves", StringComparison.Ordinal)).ToList();
        if (named is null)
        {
            Assert.Empty(reports);
            return;
        }

        var report = Assert.Single(reports);
        Assert.Contains($"leaves {named} unset", Message(report), StringComparison.Ordinal);
    }

    // As in an application: the whole domain assembly is [Verifiable], so its DTOs count as made by checked code.
    private const string Ports =
        "[assembly: Verifiable]\n" +
        "[Verifiable] public sealed record Item(string Title, int Rank, System.Collections.Immutable.ImmutableArray<int> Tags);\n" +
        "public enum Hue { Red = 1 }\n" +
        "[Verifiable] public sealed record Paint(Hue Hue);\n" +
        "[Verifiable] public static class Api {\n" +
        "  [InboundPort] public static int Rank(Item item) => item.Rank;\n" +
        "  [InboundPort] public static int Coat(Paint paint) => 1; }";

    /// <summary>
    /// The DTOs a library's ports generate are recorded like its own types (#364): refused only for a member their
    /// constructor really leaves unset, and only where the library's build is one a caller believes.
    /// </summary>
    [Theory]
    [InlineData(true, "new RawItem()", null)]
    [InlineData(true, "new RawItem { Title = \"a\" }", null)]
    [InlineData(true, "new RawPaint()", null)]
    [InlineData(true, "new RawPaint()", "leaves `Hue` unset", "build_property.VerifiableClosedEnums")]
    [InlineData(true, "new RawPaint { Hue = Hue.Red }", null, "build_property.VerifiableClosedEnums")]
    [InlineData(false, "new RawItem()", "does not record")]
    public async Task APortsDtoIsRecordedByItsLibrary(bool checkedBuild, string creation, string? named, string? setting = null)
    {
        var (_, library) = Library(Ports, checkedBuild);
        var consumer = Consumer($"public static class Probe {{\n public static object Make() => {creation}; }}", library);

        AssertVer008(await Ver008Of(consumer, optIn: true, setting), named);
    }

    /// <summary>A type written by hand that only looks like a port's DTO is judged by what it is.</summary>
    [Theory]
    [InlineData(true, "leaves `Value` unset")]
    [InlineData(false, "does not record")]
    public async Task AHandWrittenLookalikeOfADtoIsNotTrusted(bool checkedBuild, string named)
    {
        var (_, library) = Library("#pragma warning disable CS8618\n[assembly: Verifiable]\n[Verifiable] public sealed class RawItem { public object Value { get; set; } }", checkedBuild);
        var consumer = Consumer("public static class Probe {\n public static object Make() => new RawItem(); }", library);

        AssertVer008(await Ver008Of(consumer, optIn: true), named);
    }

    /// <summary>A constructor chained to one of a library that recorded nothing of it is not known to set anything.</summary>
    [Theory]
    [InlineData(false, new[] { "Make" })]
    [InlineData(true, new string[0])]
    public async Task AConstructorOverAnUnrecordedBaseIsNotKnown(bool checkedBuild, string[] refused)
    {
        var (_, library) = Library("public record H { public int X; }", checkedBuild);
        var consumer = Consumer(
            "[Verifiable] public record Mine : H;\n[Verifiable] public static class Probe {\n public static object Make() => new Mine(); }", library);

        Assert.Equal(refused, await RefusedIn(consumer, optIn: false), StringComparer.Ordinal);
    }

    /// <summary>
    /// A required member is left to the caller unless the constructor says it sets it. A copy constructor that says so runs
    /// no initializer, so the member stays unset.
    /// </summary>
    [Theory]
    [InlineData("new H(h)", "leaves `S` unset")]
    [InlineData("new H { S = new Square(1) }", null)]
    public async Task ARequiredMemberACopyConstructorSaysItSetsIsUnset(string creation, string? named)
    {
        var (_, library) = Library(
            "#pragma warning disable CS8618\n[Verifiable] public sealed record Square(int Side);\n" +
            "[Verifiable] public record H { public required Square S { get; init; } = new Square(1); public H() { } " +
            "[System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public H(H other) { } }");
        var consumer = Consumer($"[Verifiable] public static class Probe {{\n public static object Make(H h) => {creation}; }}", library);

        AssertVer008(await Ver008Of(consumer), named);
    }

    /// <summary>What a library records of a constructor for another rule is not a record of what it leaves unset.</summary>
    [Theory]
    [InlineData("new Mid(1)", "does not record")]
    [InlineData("new Sets(1)", null)]
    public async Task AnotherEntryOfAConstructorIsNotItsUnsetRecord(string creation, string? named)
    {
        var (_, plain) = Library("public record H { public object O = null!; }", checkedBuild: false, name: "Plain");
        var (_, library) = Library(
            "[Verifiable] public record Mid : H { public Mid(int x) { Spec.Requires(x == 1 || x == 2, \"r\"); } }\n" +
            "[Verifiable] public sealed record Sets { public Sets(int x) { Spec.Requires(x == 1 || x == 2, \"r\"); } }",
            on: plain);
        var consumer = Consumer($"[Verifiable] public static class Probe {{\n public static object Make() => {creation}; }}", plain, library);

        AssertVer008(await Ver008Of(consumer), named);
    }

    /// <summary>
    /// <c>: Mid(M)</c> binds to the copy constructor of <c>Mid</c>, which the compiler wrote: it names no chained
    /// constructor, and over a base of a library what it leaves unset is not known.
    /// </summary>
    [Theory]
    [InlineData("new Sub(m)", "does not record")]
    [InlineData("new Mid()", null)]
    public async Task ACompilerCopyConstructorOverALibraryBaseIsNotKnown(string creation, string? named)
    {
        var (_, library) = Library("[Verifiable] public record H(int X);");
        var consumer = Consumer(
            "[Verifiable] public record Mid : H { public Mid() : base(1) { } }\n" +
            "[Verifiable] public sealed record Sub(Mid M) : Mid(M);\n" +
            $"[Verifiable] public static class Probe {{\n public static object Make(Mid m) => {creation}; }}",
            library);

        AssertVer008(await Ver008Of(consumer), named);
    }

    private static async Task<List<string>> Ver008Of(CSharpCompilation compilation, bool optIn = false, string? setting = null)
    {
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal);
        if (optIn)
        {
            properties["build_property.VerifiableEnforceInboundBoundary"] = "true";
        }

        if (setting is not null)
        {
            properties[setting] = "true";
        }

        var diagnostics = await compilation.WithAnalyzers(
            [new InboundBoundaryAnalyzer()],
            new AnalyzerOptions(additionalFiles: [], AnalyzerTestHarness.GeneratorOptions(properties))).GetAllDiagnosticsAsync().ConfigureAwait(false);
        return diagnostics.Where(d => string.Equals(d.Id, "VER008", StringComparison.Ordinal)).Select(Message).ToList();
    }

    private static void AssertVer008(List<string> messages, string? named)
    {
        if (named is null)
        {
            Assert.Empty(messages);
            return;
        }

        Assert.Contains(named, Assert.Single(messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALibraryWithNoRecordIsRefusedAsUnknown()
    {
        var (_, library) = Library("public struct H { public int X; }", checkedBuild: false);
        var consumer = Consumer("[Verifiable] public static class Probe {\n public static object Make() => new H(); }", library);

        Assert.Equal(["Make"], await RefusedIn(consumer, optIn: false));
    }

    [Fact]
    public async Task AConsumersConstructorMaySetWhatTheBaseLeaves()
    {
        var (_, library) = Library("[Verifiable] public sealed record Square(int Side);\n[Verifiable] public record H { public Square S { get; init; } }");
        var consumer = Consumer(
            """
            [Verifiable] public record Sets : H { public Sets() { S = new Square(1); } }
            [Verifiable] public record Leaves : H { public Leaves() { } }
            [Verifiable] public static class Probe {
             public static object A() => new Sets();
             public static object B() => new Leaves(); }
            """,
            library);

        Assert.Equal(["B"], await RefusedIn(consumer, optIn: false));
    }

    [Theory]
    [InlineData("private System.TimeSpan _x;", false)]
    [InlineData("private System.Guid _x;", false)]
    [InlineData("private System.DateTimeOffset _x;", false)]
    [InlineData("private System.Threading.CancellationToken _x;", false)]
    [InlineData("private int _x;", false)]
    [InlineData("private (int, string?) _x;", false)]
    [InlineData("private Ints _x;", false)]
    [InlineData("private System.Collections.Immutable.ImmutableArray<int> _x;", false)]
    [InlineData("private One _x;", false)]
    [InlineData("private Square _x;", true)]
    [InlineData("private (Square, int) _x;", true)]
    [InlineData("private Wrap _x;", true)]
    [InlineData("private Held<string> _x;", true)]
    [InlineData("private Held<int> _x;", false)]
    [InlineData("private Marked _x;", true)]
    public async Task AMemberOnlyTheLibrarySeesIsJudgedByItsType(string member, bool refused)
    {
        var (_, library) = Library(
            "#pragma warning disable CS0169, CS8618\n" + Shared +
            "public struct Wrap { public Square S; }\npublic struct Ints { public int A; }\npublic enum One { First = 1 }\npublic struct Held<T> { public T V; }\n" +
            "public record struct Marked([property: NonDefault] System.Collections.Immutable.ImmutableArray<int> A);\n" +
            $"[Verifiable] public sealed class H {{ {member} }}");
        var consumer = Consumer("[Verifiable] public static class Probe {\n public static object Make() => new H(); }", library);

        Assert.Equal(refused, (await RefusedIn(consumer, optIn: false)).Count > 0);
    }

    [Theory]
    [InlineData("build_property.VerifiableNonDefaultImmutableArrays", "System.Collections.Immutable.ImmutableArray<int>")]
    [InlineData("build_property.VerifiableClosedEnums", "One")]
    public async Task ASettingOfTheConsumerDecides(string setting, string type)
    {
        var (_, library) = Library($"#pragma warning disable CS0169\npublic enum One {{ First = 1 }}\n[Verifiable] public sealed class H {{ private {type} _x; }}");
        var consumer = Consumer("[Verifiable] public static class Probe {\n public static object Make() => new H(); }", library);

        Assert.Equal(["Make"], await RefusedIn(consumer, optIn: false, setting));
    }

    [Fact]
    public async Task AMemberOfATypeParameterIsJudgedByTheArgument()
    {
        var (_, library) = Library("#pragma warning disable CS0169, CS8618\n" + Shared + "[Verifiable] public class Gen<T> { private T _last; }\n[Verifiable] public sealed class Sub : Gen<int>;");
        var consumer = Consumer(
            """
            [Verifiable] public static class Probe {
             public static object A() => new Gen<int>();
             public static object B() => new Gen<Square>();
             public static object C() => new Sub(); }
            """,
            library);

        Assert.Equal(["B"], await RefusedIn(consumer, optIn: false));
    }

    [Fact]
    public async Task ABaseConstructorThatCSharpBindsWithNoArgumentsIsFollowed()
    {
        var (_, library) = Library(
            "[Verifiable] public class Optional { public Optional(int x = 0) { } }\n[Verifiable] public class Many { public Many(params int[] x) { } }\n" +
            "[Verifiable] public class Od : Optional { public Od() { } }\n[Verifiable] public class Od2 : Optional;\n[Verifiable] public class Pd : Many;");
        var consumer = Consumer(
            """
            [Verifiable] public class Mine : Optional;
            [Verifiable] public static class Probe {
             public static object A() => new Od();
             public static object B() => new Od2();
             public static object C() => new Pd();
             public static object D() => new Mine(); }
            """,
            library);

        Assert.Empty(await RefusedIn(consumer, optIn: false));
    }

    [Fact]
    public void ConstructorsThatChainInACircleAreNotKnown()
    {
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            "public class C { public C() : this(1) { } public C(int x) : this() { } }", "Lib", buildProperties: null,
            AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: null);

        Assert.Equal(["CS0768"], compiled.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ThePlainMessageSaysWhoCanSetTheMember()
    {
        var (_, library) = Library("#pragma warning disable CS0169, CS8618\n" + Shared + "[Verifiable] public sealed class H { private Square _x; }");
        var consumer = Consumer("[Verifiable] public static class Probe {\n public static object Make() => new H(); }", library);

        var diagnostics = await consumer.WithAnalyzers(
            [new InboundBoundaryAnalyzer()],
            new AnalyzerOptions(additionalFiles: [], AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))).GetAllDiagnosticsAsync();

        Assert.Contains("only the library can set it", Message(Assert.Single(diagnostics, d => d.Id == "VER008")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Verifiable] public sealed class H { private A<int> _m; }\npublic struct A<T> { private A<A<T>> _f; }")]
    [InlineData("[Verifiable] public sealed class H { private Grow<int> _m; }\npublic struct Grow<T> { public Grow<Grow<T>> Next => default; }")]
    public void ATypeThatExpandsForEverIsJudged(string source)
    {
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            "using Verifiable.Contracts;\n" + source, "Lib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: null);

        Assert.All(compiled.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), d => Assert.Equal("CS0523", d.Id));
    }

    [Fact]
    public async Task ANonDefaultPropertyOfAStructFromAThirdAssemblyIsSeen()
    {
        var (_, third) = Library("public record struct W([property: NonDefault] System.Collections.Immutable.ImmutableArray<int> A);");
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            "#nullable enable\nusing Verifiable.Contracts;\n[Verifiable] public sealed record H { private W P { get; init; } public int Len() => P.A.Length; }",
            "Middle", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: [third]);
        using var emitted = new MemoryStream();
        Assert.True(compiled.Emit(emitted).Success);
        var consumer = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText("using Verifiable.Contracts;\n[Verifiable] public static class Probe {\n public static object Make() => new H(); }", path: "App.cs")],
            AnalyzerTestHarness.CollectDefaultReferences([third, MetadataReference.CreateFromImage(emitted.ToArray())]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Equal(["Make"], await RefusedIn(consumer, optIn: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AComputedNonDefaultPropertyOfAnImportedStructSaysNothingOfItsDefault(bool arraysSetting)
    {
        var (_, third) = Library(
            "public struct C { public int N; [NonDefault] public System.Collections.Immutable.ImmutableArray<int> Items => System.Collections.Immutable.ImmutableArray<int>.Empty; }");
        var compiled = AnalyzerTestHarness.LibraryCompilation(
            "#nullable enable\nusing Verifiable.Contracts;\n[Verifiable] public sealed record H { private C M { get; init; } public int N => M.N; }",
            "Middle", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: [third]);
        using var emitted = new MemoryStream();
        Assert.True(compiled.Emit(emitted).Success);
        var consumer = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText("public static class Probe {\n public static object Make() => new H();\n public static C Zero() => default(C); }", path: "App.cs")],
            AnalyzerTestHarness.CollectDefaultReferences([third, MetadataReference.CreateFromImage(emitted.ToArray())]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Empty(await Unverified(consumer, arraysSetting));
    }

    [Fact]
    public async Task ADefaultWrittenOverAnImportedNonDefaultPropertyIsRefused()
    {
        var (_, third) = Library("public record struct W([property: NonDefault] System.Collections.Immutable.ImmutableArray<int> A);");
        var consumer = Consumer(
            "[Verifiable] public static class Reader { public static int Read(W w) => w.A.Length; }\n" +
            "public static class Probe {\n public static object Make() => Reader.Read(new W(System.Collections.Immutable.ImmutableArray<int>.Empty) with { A = default }); }",
            third);

        Assert.NotEmpty(await Unverified(consumer, arraysSetting: false));
    }

    /// <summary>Every <c>VER008</c> of unproved code under the boundary opt-in.</summary>
    private static async Task<List<string>> Unverified(CSharpCompilation compilation, bool arraysSetting)
    {
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal)
        {
            ["build_property.VerifiableEnforceInboundBoundary"] = "true",
            ["build_property.VerifiableNonDefaultImmutableArrays"] = arraysSetting ? "true" : "false",
        };
        var diagnostics = await compilation.WithAnalyzers(
            [new InboundBoundaryAnalyzer()],
            new AnalyzerOptions(additionalFiles: [], AnalyzerTestHarness.GeneratorOptions(properties))).GetAllDiagnosticsAsync().ConfigureAwait(false);
        return diagnostics.Where(d => d.Id == "VER008").Select(Message).ToList();
    }
}
