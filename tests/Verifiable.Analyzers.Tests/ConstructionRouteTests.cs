using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The construction route table (#366): the routes by which C# or .NET makes or changes a value, times the kinds of
/// ruled type, and what stops each one today. Every cell but <c>Limit</c> is a program that breaks the rule
/// "<c>Value</c> is above 0" that way, and the answer is observed, in this order:
/// <list type="number">
/// <item><c>Refused ID</c>: the compiler or an analyzer rejects the program with no option set.</item>
/// <item><c>Throws</c>: making the value fails in a build with no option set (or a gate reports it).</item>
/// <item><c>Refused VER008</c>: rejected only with <c>VerifiableEnforceInboundBoundary</c>.</item>
/// <item><c>Entry</c>: only the run-time entry check (<c>VerifiableRuntimeBoundaryChecks</c>) stops it, where it is made
/// or where a proved member receives it.</item>
/// <item><c>Open</c>: nothing stops it. <see cref="OpenCells"/> names the slice of #366 that closes it.</item>
/// </list>
/// A <c>Limit</c> cell is not run: <c>docs/trusted-core.md</c> lists it.
/// </summary>
public class ConstructionRouteTests(ITestOutputHelper output)
{
    public enum Route
    {
        NewWithBadArgument, NewWithNoArguments, ObjectInitializer, With, WithInUnverifiedMember, CopyConstructor,
        DefaultInUnprovedCode, DefaultInProvedCode, GenericDefault, GenericDefaultInProvedCode, GenericNew,
        CollectionExpression, ArrayElement, StackAlloc, InlineArray, LibraryMadeElement,
        UnsetMember, UnsetMemberInLibrary, StaticInitializerOrder, OutDefault, OrDefaultResult,
        UninitializedObject, ActivatorDefault, ReflectionConstructor, ReflectionWrite,
        JsonReflection, JsonSourceGenerated, JsonIncludeMember, XmlSerializer, DataContractSerializer, OtherSerializer,
        DerivedType, MutablePartChanged, WriteThroughRef, ThisReassigned, ThisEscape,
        InboundGate, MapToProjection, UncheckedAssembly, RawMemory,
    }

    /// <summary>A class or record class with an <c>[Invariant]</c>, a struct or record struct with one, and a constrained struct.</summary>
    public enum Kind
    {
        Class,
        Struct,
        Alias,
    }

    private const string Limit = "Limit";
    private const string Open = "Open";
    private const string Entry = "Entry";
    private const string Throws = "Throws";

    private static string Refused(string ids) => "Refused " + ids;

    /// <summary>The table: what happens on main to the class, struct and alias struct cell of each route.</summary>
    private static readonly IReadOnlyDictionary<Route, (string Class, string Struct, string Alias)> Table =
        new Dictionary<Route, (string, string, string)>
        {
            [Route.NewWithBadArgument] = (Refused("VER008"), Refused("VER008"), Throws),
            [Route.NewWithNoArguments] = (Refused("CS7036"), Refused("VER008"), Refused("VER008")),
            [Route.ObjectInitializer] = (Refused("VER008"), Refused("VER008"), Refused("CS0272")),
            [Route.With] = (Refused("VER008"), Refused("VER008"), Refused("CS0272")),
            [Route.WithInUnverifiedMember] = (Refused("VER008"), Refused("VER008"), Refused("VER008")),
            [Route.CopyConstructor] = (Refused("VER008"), Refused("VER008"), Refused("VER008")),
            [Route.DefaultInUnprovedCode] = (Entry, Refused("VER008"), Refused("VER008")),
            [Route.DefaultInProvedCode] = (Refused("VER003,VER102"), Refused("VER003,VER102"), Refused("VER003,VER008,VER102")),
            [Route.GenericDefault] = (Entry, Entry, Entry),
            [Route.GenericDefaultInProvedCode] = (Refused("VER102"), Refused("VER102"), Refused("VER102")),
            [Route.GenericNew] = (Refused("CS0310"), Refused("VER008"), Entry),
            [Route.CollectionExpression] = (Refused("CS9214"), Entry, Entry),
            [Route.ArrayElement] = (Entry, Refused("VER008"), Refused("VER008")),
            [Route.StackAlloc] = (Refused("CS0208"), Refused("VER008"), Refused("VER008")),
            [Route.InlineArray] = (Refused("VER008"), Refused("VER008"), Refused("VER008")),
            [Route.LibraryMadeElement] = (Entry, Entry, Entry),
            [Route.UnsetMember] = (Entry, Refused("VER008"), Refused("VER008")),
            [Route.UnsetMemberInLibrary] = (Refused("VER008"), Refused("VER008"), Refused("VER008")),
            [Route.StaticInitializerOrder] = (Refused("VER101"), Refused("VER101"), Refused("VER101")),
            [Route.OutDefault] = (Entry, Entry, Entry),
            [Route.OrDefaultResult] = (Entry, Entry, Entry),
            [Route.UninitializedObject] = (Entry, Entry, Entry),
            [Route.ActivatorDefault] = (Throws, Entry, Entry),
            [Route.ReflectionConstructor] = (Entry, Entry, Throws),
            [Route.ReflectionWrite] = (Refused("VER008"), Refused("VER008"), Entry),
            [Route.JsonReflection] = (Entry, Entry, Throws),
            [Route.JsonSourceGenerated] = (Refused("VER008"), Refused("VER008"), Refused("VER008")),
            [Route.JsonIncludeMember] = (Entry, Entry, Refused("CS0102,CS0229")),
            [Route.XmlSerializer] = (Throws, Entry, Throws),
            [Route.DataContractSerializer] = (Refused("VER008"), Refused("VER008"), Entry),
            [Route.OtherSerializer] = (Limit, Limit, Limit),
            [Route.DerivedType] = (Refused("VER008"), Refused("CS0509,CS1729"), Refused("CS0509,CS1729")),
            [Route.MutablePartChanged] = (Refused("VER002,VER006,VER101"), Refused("VER002,VER006,VER101"), Refused("VER002,VER006,VER101")),
            [Route.WriteThroughRef] = (Refused("VER001"), Refused("CS0206"), Refused("CS0206")),
            [Route.ThisReassigned] = (Refused("CS1604"), Refused("VER001,VER003"), Refused("CS1604")),
            [Route.ThisEscape] = (Refused("VER101"), Refused("VER101"), Refused("CS0027")),
            [Route.InboundGate] = (Throws, Throws, Throws),
            [Route.MapToProjection] = (Refused("CS1061,VER203"), Refused("CS1061,VER203"), Refused("CS1061,VER203")),
            [Route.UncheckedAssembly] = (Refused("VER101"), Refused("VER101"), Refused("VER101")),
            [Route.RawMemory] = (Limit, Limit, Limit),
        };

    /// <summary>
    /// The class and struct cells of a type whose constructor ends with <c>VerifiableEntry.Built(this)</c> (#366, S3), where
    /// they differ from <see cref="Table"/>.
    /// </summary>
    private static readonly Dictionary<(Route Route, Kind Kind), string> BuiltForm =
        new Dictionary<(Route, Kind), string>
        {
            [(Route.JsonIncludeMember, Kind.Class)] = Throws,
            [(Route.JsonIncludeMember, Kind.Struct)] = Throws,
            [(Route.JsonReflection, Kind.Class)] = Throws,
            [(Route.JsonReflection, Kind.Struct)] = Throws,
            [(Route.JsonSourceGenerated, Kind.Class)] = Throws,
            [(Route.JsonSourceGenerated, Kind.Struct)] = Throws,
            [(Route.NewWithBadArgument, Kind.Class)] = Throws,
            [(Route.NewWithBadArgument, Kind.Struct)] = Throws,
            [(Route.ReflectionConstructor, Kind.Class)] = Throws,
            [(Route.ReflectionConstructor, Kind.Struct)] = Throws,
            [(Route.ObjectInitializer, Kind.Class)] = Refused("CS0200"),
            [(Route.ObjectInitializer, Kind.Struct)] = Refused("CS0200"),
            [(Route.With, Kind.Class)] = Refused("CS0200"),
            [(Route.With, Kind.Struct)] = Refused("CS0200"),
            [(Route.WithInUnverifiedMember, Kind.Class)] = Refused("CS0200"),
            [(Route.WithInUnverifiedMember, Kind.Struct)] = Refused("CS0200"),
            [(Route.DerivedType, Kind.Class)] = Throws,
        };

    /// <summary>The cells nothing stops, and the slice of #366 that closes each. It may only shrink.</summary>
    private static readonly IReadOnlyDictionary<(Route Route, Kind Kind), string> OpenCells =
        new Dictionary<(Route, Kind), string>();

    /// <summary>The route that makes values with an operation of each kind that can make or change one.</summary>
    private static readonly IReadOnlyDictionary<OperationKind, Route> MakingOperations = new Dictionary<OperationKind, Route>
    {
        [OperationKind.ObjectCreation] = Route.NewWithBadArgument,
        [OperationKind.TypeParameterObjectCreation] = Route.GenericNew,
        [OperationKind.DynamicObjectCreation] = Route.NewWithBadArgument,
        [OperationKind.ObjectOrCollectionInitializer] = Route.ObjectInitializer,
        [OperationKind.With] = Route.With,
        [OperationKind.DefaultValue] = Route.DefaultInUnprovedCode,
        [OperationKind.ArrayCreation] = Route.ArrayElement,
        [OperationKind.CollectionExpression] = Route.CollectionExpression,
        [OperationKind.None] = Route.StackAlloc, // Roslyn gives `stackalloc` no kind of its own.
        [OperationKind.InlineArrayAccess] = Route.InlineArray,
        [OperationKind.DeclarationExpression] = Route.OutDefault,
        [OperationKind.FieldReference] = Route.UnsetMember,
        [OperationKind.SimpleAssignment] = Route.ThisReassigned,
        [OperationKind.Invocation] = Route.LibraryMadeElement, // and the other library calls: reflection, serializers.
    };

    /// <summary>
    /// The operation kinds that only read, copy or combine values, or hold other operations. An operator or a conversion
    /// that makes a ruled value does so in its own body, by one of the routes.
    /// </summary>
    private const string OtherOperations =
        "Invalid Block VariableDeclarationGroup Switch Loop Labeled Branch Empty Return YieldBreak YieldReturn Lock Try Using " +
        "ExpressionStatement LocalFunction Stop End RaiseEvent Literal Conversion ArrayElementReference LocalReference " +
        "ParameterReference MethodReference PropertyReference EventReference Unary Binary Conditional Coalesce AnonymousFunction " +
        "InstanceReference IsType Await CompoundAssignment Parenthesized EventAssignment ConditionalAccess ConditionalAccessInstance " +
        "InterpolatedString AnonymousObjectCreation MemberInitializer CollectionElementInitializer NameOf Tuple " +
        "DynamicMemberReference DynamicInvocation DynamicIndexerAccess TranslatedQuery DelegateCreation TypeOf SizeOf AddressOf " +
        "IsPattern Increment Decrement Throw DeconstructionAssignment OmittedArgument FieldInitializer VariableInitializer " +
        "PropertyInitializer ParameterInitializer ArrayInitializer VariableDeclarator VariableDeclaration Argument CatchClause " +
        "CaseClause InterpolatedStringText Interpolation ConstantPattern DeclarationPattern TupleBinary MethodBody " +
        "ConstructorBody Discard FlowCapture FlowCaptureReference IsNull CaughtException StaticLocalInitializationSemaphore " +
        "FlowAnonymousFunction CoalesceAssignment Range ReDim ReDimClause RecursivePattern DiscardPattern SwitchExpression " +
        "SwitchExpressionArm SwitchCase PropertySubpattern UsingDeclaration NegatedPattern BinaryPattern TypePattern RelationalPattern " +
        "InterpolatedStringHandlerCreation InterpolatedStringAddition InterpolatedStringAppendLiteral " +
        "InterpolatedStringAppendFormatted InterpolatedStringAppendInvalid InterpolatedStringHandlerArgumentPlaceholder " +
        "FunctionPointerInvocation ListPattern SlicePattern ImplicitIndexerReference Utf8String Attribute Spread";

    private static string Expected(Route route, Kind kind)
    {
        var row = Table[route];
        return kind switch { Kind.Class => row.Class, Kind.Struct => row.Struct, _ => row.Alias };
    }

    private sealed record Shape(
        string Declaration = "", string Members = "", string Attributes = "", string Make = "", string Extra = "",
        string Parameters = "int Value", string Alias = "int", string Bases = "", string Rule = "value > 0", string Invariant = "Value > 0");

    /// <summary>The ruled type. It is the one place to change when the shape of a ruled type changes.</summary>
    private static string Type(Kind kind, Shape s, bool built = false, bool closed = false)
    {
        if (kind == Kind.Alias)
        {
            return $$"""
                {{s.Attributes}}
                [TypeAlias<{{s.Alias}}>("Positive.")]
                public readonly partial record struct Amount{{s.Bases}}
                {
                    public static bool IsValid({{s.Alias}} value) => {{s.Rule}};
                    {{s.Members}}
                }
                """;
        }

        // `closed`: the class is sealed, as the shape asks.
        var usual = kind == Kind.Struct ? "public readonly record struct Amount" : closed ? "public sealed record Amount" : "public record Amount";
        var declaration = s.Declaration.Length > 0 ? s.Declaration : usual;
        if (built)
        {
            (declaration, s) = (declaration.Replace("record", "partial record", StringComparison.Ordinal), BuiltShape(s));
        }

        return $$"""
            {{s.Attributes}}
            [Verifiable]
            {{declaration}}{{(s.Parameters.Length > 0 ? "(" + s.Parameters + ")" : "")}}{{s.Bases}}
            {
                [Invariant("Positive.")]
                public bool Positive => {{s.Invariant}};
                {{s.Members}}
            }
            """;
    }

    /// <summary>The same type written with an explicit constructor that ends with its construction check.</summary>
    private static Shape BuiltShape(Shape s)
    {
        const string Call = "VerifiableEntry.Built(this);";
        if (s.Parameters.Length == 0)
        {
            return s with { Members = s.Members.Replace("Value = value; }", "Value = value; " + Call + " }", StringComparison.Ordinal) };
        }

        var type = s.Parameters.Split(' ')[0];
        var own = s.Members.Contains("int Value {", StringComparison.Ordinal);
        return s with
        {
            Parameters = "",
            Members = $"[System.Text.Json.Serialization.JsonConstructor] public Amount({type} value) {{ Value = value; {Call} }}\n" +
                (own ? s.Members.Replace(" = Value;", "", StringComparison.Ordinal) : $"public {type} Value {{ get; }}\n{s.Members}"),
        };
    }

    private static Shape Program(Route route, Kind kind)
    {
        var alias = kind == Kind.Alias;
        var isClass = kind == Kind.Class;
        static Shape Make(string body) => new(Make: body);
        return route switch
        {
            Route.NewWithBadArgument => Make("return new Amount(-1);"),
            Route.NewWithNoArguments => Make("return new Amount();"),
            Route.ObjectInitializer => Make("return new Amount(1) { Value = -1 };"),
            Route.With => Make("return new Amount(1) with { Value = -1 };"),
            Route.WithInUnverifiedMember => new(Members: "[Unverifiable] public Amount Changed() => this with { Value = -1 };", Make: "return new Amount(1).Changed();"),
            Route.CopyConstructor => isClass
                ? new(Members: "protected Amount(Amount other) { Value = -1; }", Make: "return new Amount(1) with { };")
                : new(Members: "public Amount(Amount other) : this(1) { Value = -1; }", Make: "return new Amount(new Amount(1));"),
            Route.DefaultInUnprovedCode => Make("Amount made = default!; return made;"),
            Route.DefaultInProvedCode => new(
                Extra: "[Verifiable] public static class Maker { public static Amount Zero() => default(Amount); }",
                Make: "return Maker.Zero();"),
            Route.GenericDefault => new(Extra: "public static class Generic { public static T Zero<T>() => default(T)!; }", Make: "return Generic.Zero<Amount>();"),
            Route.GenericDefaultInProvedCode => new(
                Extra: "[Verifiable] public static class Generic { public static T Zero<T>() => default(T)!; }\n" +
                    "[Verifiable] public static class Reader { public static int Take() => 100 / Generic.Zero<Amount>().Value; }",
                Make: "return Reader.Take();"),
            Route.GenericNew => new(Extra: "public static class Generic { public static T New<T>() where T : new() => new T(); }", Make: "return Generic.New<Amount>();"),
            Route.CollectionExpression => new(
                Bases: " : System.Collections.Generic.IEnumerable<int>",
                Members: """
                    [Unverifiable] public void Add(int item) { }
                    [Unverifiable] public System.Collections.Generic.IEnumerator<int> GetEnumerator() => throw new System.NotSupportedException();
                    [Unverifiable] System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
                    """,
                Make: "Amount made = []; return made;"),
            Route.ArrayElement => Make("var items = new Amount[1]; return items[0];"),
            Route.StackAlloc => Make("System.Span<Amount> items = stackalloc Amount[1]; return items[0];"),
            Route.InlineArray => new(
                Extra: "[System.Runtime.CompilerServices.InlineArray(1)] public struct Buffer1 { private Amount _item; }",
                Make: "var buffer = new Buffer1(); return buffer[0];"),
            Route.LibraryMadeElement => Make("var items = System.Array.Empty<Amount>(); System.Array.Resize(ref items, 1); return items[0];"),
            Route.UnsetMember => new(Extra: "public sealed class Holder { public Amount Item = default!; }", Make: "return new Holder().Item;"),
            Route.UnsetMemberInLibrary => new(
                Extra: "[Verifiable] public static partial class Reader { public static int Take(Holder holder) { VerifiableEntry.Take(holder); return holder.Item.Value; } }",
                Make: "return new Holder();"),
            Route.StaticInitializerOrder => new(
                Extra: """
                    [Verifiable]
                    public static class Order
                    {
                        public static readonly Amount First = Second;
                        public static readonly Amount Second = new Amount(1);
                        public static int Take() => First.Value;
                    }
                    """,
                Make: "return Order.Take();"),
            Route.OutDefault => Make("new System.Collections.Generic.Dictionary<int, Amount>().TryGetValue(0, out var item); return item;"),
            Route.OrDefaultResult => Make("return System.Linq.Enumerable.FirstOrDefault(System.Array.Empty<Amount>());"),
            Route.UninitializedObject => Make("return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Amount));"),
            Route.ActivatorDefault => Make("return System.Activator.CreateInstance<Amount>();"),
            Route.ReflectionConstructor => Make("return typeof(Amount).GetConstructor(new[] { typeof(int) })!.Invoke(new object[] { -1 });"),
            Route.ReflectionWrite => Make("""
                object box = new Amount(1);
                typeof(Amount).GetField("<Value>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(box, -1);
                return box;
                """),
            Route.JsonReflection => Make($"""return System.Text.Json.JsonSerializer.Deserialize<Amount>("{Json(alias)}");"""),
            Route.JsonSourceGenerated => new(
                Extra: "[System.Text.Json.Serialization.JsonSerializable(typeof(Amount))] public partial class Context : System.Text.Json.Serialization.JsonSerializerContext { }",
                // The alias struct's converter is generated, so this context does not see it and reads an object.
                Make: $"""return System.Text.Json.JsonSerializer.Deserialize("{(alias ? "{}" : Json(alias))}", typeof(Amount), Context.Default);"""),
            Route.JsonIncludeMember => new(
                Members: "[System.Text.Json.Serialization.JsonInclude] public int Value { get; private init; } = Value;",
                Make: """return System.Text.Json.JsonSerializer.Deserialize<Amount>("{\"Value\":-1}");"""),
            Route.XmlSerializer => Make("""
                return new System.Xml.Serialization.XmlSerializer(typeof(Amount))
                    .Deserialize(new System.IO.StringReader("<Amount><Value>-1</Value></Amount>"));
                """),
            Route.DataContractSerializer => new(Attributes: "[System.Serializable]", Make: """
                var serializer = new System.Runtime.Serialization.DataContractSerializer(typeof(Amount));
                var written = new System.IO.MemoryStream();
                serializer.WriteObject(written, new Amount(7));
                var xml = System.Text.Encoding.UTF8.GetString(written.ToArray()).Replace(">7<", ">-1<");
                return serializer.ReadObject(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)));
                """),
            Route.DerivedType => new(
                Extra: "public record Derived : Amount { public Derived() : base(-1) { } }",
                Make: "return new Derived();"),
            Route.MutablePartChanged => new(
                Parameters: "int[] Value", Alias: "int[]", Rule: "value.Length > 0 && value[0] > 0", Invariant: "Value.Length > 0 && Value[0] > 0",
                Make: "var part = new[] { 1 }; var made = new Amount(part); part[0] = -1; return made;"),
            Route.WriteThroughRef => isClass
                ? new(Members: "private int _extra = 1; public ref int Extra => ref _extra; [Invariant(\"Extra is positive.\")] public bool ExtraPositive => _extra > 0;",
                    Make: "var made = new Amount(1); made.Extra = -1; return made;")
                : Make("var made = new Amount(1); ref int value = ref made.Value; value = -1; return made;"),
            Route.ThisReassigned => new(
                Declaration: kind == Kind.Struct ? "public record struct Amount" : "",
                Members: "public void Reset() => this = default!;",
                Make: "var made = new Amount(1); made.Reset(); return made;"),
            // The constructor hands `this` to a proved member before the value is stored; that member promises a positive result.
            Route.ThisEscape => alias
                ? new(Members: "private readonly int _early = Proved.Read(this);", Make: "return new Amount(1);")
                : new(Parameters: "",
                    Members: "public int Seen { get; } public int Value { get; } public Amount(int value) { Seen = Proved.Read(this); Value = value; }",
                    Make: "return new Amount(1);"),
            Route.InboundGate => new(
                Extra: "public static class Service { [InboundPort] public static Amount Accept(Amount amount) => amount; }",
                Make: alias
                    ? "var result = ServicePort.Accept(-1); return result.IsValid ? result.Value : (object)\"rejected\";"
                    : "var result = ServicePort.Accept(new RawAmount { Value = -1 }); return result.IsValid ? result.Value : (object)\"rejected\";"),
            Route.MapToProjection => new(
                Extra: "[MapTo(typeof(Amount))] public sealed class Dto { public int Value { get; set; } }",
                Make: "return new Dto { Value = -1 }.ToAmount();"),
            Route.UncheckedAssembly => new(Make: "return Library.Make();"),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "No program for this route."),
        };
    }

    private static string Json(bool alias) => alias ? "-1" : "{\\\"Value\\\":-1}";

    private static string Source(Route route, Kind kind, bool built, bool closed = false)
    {
        var shape = Program(route, kind);
        var proved = """
            [Verifiable]
            public static partial class Proved
            {
                public static int Read(Amount amount)
                {
                    VerifiableEntry.Read(amount);
                    Spec.Ensures<int>(r => r > 0, "A positive amount.");
                    return amount.Value;
                }
            }
            """;
        if (route == Route.MutablePartChanged)
        {
            proved = proved.Replace("return amount.Value;", "return amount.Value.Length > 0 && amount.Value[0] > 0 ? amount.Value[0] : 1;", StringComparison.Ordinal);
        }

        return $$"""
            using Verifiable.Contracts;
            {{(route is Route.UncheckedAssembly or Route.UnsetMemberInLibrary ? "" : Type(kind, shape, built, closed))}}
            {{shape.Extra}}
            {{proved}}
            public static class Probe
            {
                public static object? Make()
                {
                    {{shape.Make}}
                }
            }
            """;
    }

    private sealed record Built(IReadOnlyList<string> Errors, CSharpCompilation Compilation, byte[] Library);

    internal static readonly Lazy<ISourceGenerator> JsonGenerator = new(() =>
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "System.Text.Json.SourceGeneration.dll"));
        var generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType("System.Text.Json.SourceGeneration.JsonSourceGenerator", throwOnError: true)!)!;
        return generator.AsSourceGenerator();
    });

    private static async Task<Built> Build(
        Route route, Kind kind, bool runtimeChecks, bool checkedLibrary = false, bool built = false, bool closed = false)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: runtimeChecks ? ["VERIFIABLE_RUNTIME_CHECKS"] : []);
        var source = Source(route, kind, built, closed);
        byte[] library = [];
        if (route is Route.UncheckedAssembly or Route.UnsetMemberInLibrary)
        {
            // Unchecked: a build that did not record the library as checked, as one built by another version is (#394).
            var declared = $$"""
                using Verifiable.Contracts;
                {{Type(kind, new Shape(), built, closed)}}
                [Verifiable] public sealed record Holder { public Amount Item { get; init; } }
                {{(route == Route.UncheckedAssembly ? "[Verifiable] public static class Library { public static Amount Make() => default(Amount)!; }" : "")}}
                """;
            var compiled = AnalyzerTestHarness.LibraryCompilation(
                declared, "Ruled", buildProperties: null,
                route == Route.UncheckedAssembly && !checkedLibrary ? AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null) : AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: null);
            if (route == Route.UnsetMemberInLibrary)
            {
                // The library's own build accepts it, with VER008 on.
                Assert.Equal("", await Analyze((CSharpCompilation)compiled, boundary: true).ConfigureAwait(false));
            }

            using var emitted = new MemoryStream();
            var result = compiled.Emit(emitted);
            Assert.True(result.Success, string.Join('\n', result.Diagnostics));
            library = emitted.ToArray();
        }

        if (route == Route.UncheckedAssembly)
        {
            source += "\n[Verifiable] public static class Caller { public static int Take() { Spec.Ensures<int>(r => r > 0); return Library.Make().Value; } }";
        }

        ImmutableArray<MetadataReference> libraries = library.Length > 0 ? [MetadataReference.CreateFromImage(library)] : [];
        var compilation = CSharpCompilation.Create(
            "Route",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Route.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(
                [.. libraries, MetadataReference.CreateFromFile(typeof(System.Runtime.Serialization.DataContractSerializer).Assembly.Location)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var generators = AnalyzerTestHarness.CreateDefaultGenerators(route == Route.JsonSourceGenerated ? [JsonGenerator.Value] : null);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);
        var errors = generatorDiagnostics.Concat(updated.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new Built(errors, (CSharpCompilation)updated, library);
    }

    private static async Task<string> Analyze(CSharpCompilation compilation, bool boundary)
    {
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal);
        if (boundary)
        {
            properties["build_property.VerifiableEnforceInboundBoundary"] = "true";
        }

        var diagnostics = await compilation.WithAnalyzers(
            [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer(), new InboundBoundaryAnalyzer(), new LinearObligationAnalyzer()],
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(properties))).GetAllDiagnosticsAsync().ConfigureAwait(false);
        return string.Join(',', diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>Makes the value, and hands it to the proved member when <paramref name="handOff"/>; the exception that stopped it, or what came out.</summary>
    private static (Exception? Failure, bool Broken) Run(Built built, bool handOff, bool proofReads)
    {
        using var image = new MemoryStream();
        var emit = built.Compilation.Emit(image);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        var context = new AssemblyLoadContext("route-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (load, name) => string.Equals(name.Name, "Ruled", StringComparison.Ordinal)
            ? load.LoadFromStream(new MemoryStream(built.Library))
            : Contracts(name);
        image.Position = 0;
        var assembly = context.LoadFromStream(image);
        try
        {
            var value = assembly.GetType("Probe", throwOnError: true)!.GetMethod("Make")!.Invoke(obj: null, parameters: null);
            if (value is "rejected")
            {
                return (new ArgumentException("The gate reported a violation.", nameof(built)), false);
            }

            var broken = IsBroken(value);
            if (broken && handOff && value is not int)
            {
                var reader = string.Equals(value?.GetType().Name, "Holder", StringComparison.Ordinal) ? ("Reader", "Take") : ("Proved", "Read");
                assembly.GetType(reader.Item1, throwOnError: true)!.GetMethod(reader.Item2)!.Invoke(null, [value]);
            }

            return (null, broken);
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException or TypeInitializationException && ex.InnerException is not null)
            {
                ex = ex.InnerException;
            }

            // A proved member that throws on the value it read is a broken proof, not a stop.
            return proofReads && ex is NullReferenceException or DivideByZeroException ? (null, true) : (ex, false);
        }
        finally
        {
            // Nothing else holds the collectible context: collected while its assembly runs, it refuses the next load.
            GC.KeepAlive(context);
        }
    }

    private static Assembly? Contracts(AssemblyName name) =>
        string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;

    private static bool IsBroken(object? value)
    {
        if (value is null)
        {
            return true;
        }

        if (value is int read)
        {
            return read <= 0;
        }

        var type = value.GetType();
        if (string.Equals(type.Name, "Holder", StringComparison.Ordinal))
        {
            return IsBroken(type.GetProperty("Item")!.GetValue(value));
        }

        if (type.GetProperty("Seen") is { } seen)
        {
            return (int)seen.GetValue(value)! <= 0;
        }

        if (type.GetField("_extra", BindingFlags.NonPublic | BindingFlags.Instance) is { } field && (int)field.GetValue(value)! <= 0)
        {
            return true;
        }

        return type.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance)!.GetValue(value) switch
        {
            int number => number <= 0,
            int[] numbers => numbers.Length == 0 || numbers[0] <= 0,
            _ => true,
        };
    }

    private static async Task<string> Observe(Route route, Kind kind, bool built = false)
    {
        var plain = await Build(route, kind, runtimeChecks: false, built: built).ConfigureAwait(false);
        if (plain.Errors.Count > 0)
        {
            return Refused(string.Join(',', plain.Errors));
        }

        var refused = await Analyze(plain.Compilation, boundary: false).ConfigureAwait(false);
        if (refused.Length > 0)
        {
            return Refused(refused);
        }

        var proofReads = route is Route.GenericDefaultInProvedCode or Route.StaticInitializerOrder or Route.UnsetMemberInLibrary;
        var (failure, broken) = Run(plain, handOff: false, proofReads);
        if (failure is not null)
        {
            // Not the rule, but the same answer: .NET cannot build the value this way (no such constructor).
            var stops = failure is ArgumentException or MissingMethodException or InvalidOperationException ||
                (failure is JsonException && failure.Message.Contains("IsValid", StringComparison.Ordinal));
            return stops ? Throws : "failed with " + failure;
        }

        Assert.True(broken, $"{route}/{kind}: the program made a value that keeps the rule, so it does not try the route.");
        var optIn = await Analyze(plain.Compilation, boundary: true).ConfigureAwait(false);
        if (optIn.Length > 0)
        {
            return Refused(optIn);
        }

        var withChecks = await Build(route, kind, runtimeChecks: true, built: built).ConfigureAwait(false);
        var (stopped, _) = Run(withChecks, handOff: true, proofReads);
        return stopped switch
        {
            null => Open,
            PreconditionViolationException => Entry,
            _ => "failed with " + stopped,
        };
    }

    [Theory]
    [InlineData(Kind.Class)]
    [InlineData(Kind.Struct)]
    [InlineData(Kind.Alias)]
    public async Task TheUncheckedAssemblyCellsComeFromTheLibraryBeingUnchecked(Kind kind)
    {
        var recorded = await Build(Route.UncheckedAssembly, kind, runtimeChecks: false, checkedLibrary: true).ConfigureAwait(true);
        var answer = Refused(await Analyze(recorded.Compilation, boundary: false).ConfigureAwait(true));
        Assert.NotEqual(Expected(Route.UncheckedAssembly, kind), answer, StringComparer.Ordinal);
    }

    [Fact]
    public void EveryOperationKindIsAMakingRouteOrNamedAsNotOne()
    {
        var other = OtherOperations.Split(' ').Select(Enum.Parse<OperationKind>).ToHashSet();
        Assert.DoesNotContain(MakingOperations.Keys, other.Contains);
        Assert.Equal([], Enum.GetValues<OperationKind>().Distinct().Where(kind => !other.Contains(kind) && !MakingOperations.ContainsKey(kind)).ToArray());
    }

    [Fact]
    public async Task EachMakingOperationIsInItsRoutesProgram()
    {
        // A dynamic `new` runs the same constructor as a static one, so the route's program does not write it.
        foreach (var (kind, route) in MakingOperations.Where(entry => entry.Key != OperationKind.DynamicObjectCreation))
        {
            var compilation = (await Build(route, Kind.Struct, runtimeChecks: false)).Compilation;
            var tree = compilation.SyntaxTrees.Single(t => string.Equals(t.FilePath, "Route.cs", StringComparison.Ordinal));
            var model = compilation.GetSemanticModel(tree);
            Assert.True(
                (await tree.GetRootAsync()).DescendantNodes().Any(node => model.GetOperation(node)?.Kind == kind),
                $"The program of {route} has no {kind} operation.");
        }
    }

    [Fact]
    public void TheOpenCellsOfTheTableAreTheListedOnes()
    {
        var inTable = from route in Table.Keys from kind in Enum.GetValues<Kind>() where string.Equals(Expected(route, kind), Open, StringComparison.Ordinal) select (route, kind);
        Assert.Equal(OpenCells.Keys.Order(), inTable.Order());
    }

    [Fact]
    public void TheTrustedCoreDocumentNamesEveryLimitCell()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Verifiable.NET.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("No Verifiable.NET.sln above the tests.");
        }

        var rows = File.ReadAllLines(Path.Combine(root.FullName, "docs", "trusted-core.md"))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length > 3 && cells[1].StartsWith('`') && Enum.TryParse<Route>(cells[1].Trim('`'), out _))
            .Select(cells => (cells[1].Trim('`'), cells[2]));
        var limits = Table.Keys
            .Select(route => (route.ToString(), string.Join(", ", Enum.GetValues<Kind>().Where(kind => string.Equals(Expected(route, kind), Limit, StringComparison.Ordinal)))))
            .Where(row => row.Item2.Length > 0);
        Assert.Equal(limits.Order(), rows.Order());
    }

    public static TheoryData<Route, Kind> Cells()
    {
        var cells = new TheoryData<Route, Kind>();
        foreach (var route in Enum.GetValues<Route>())
        {
            foreach (var kind in Enum.GetValues<Kind>())
            {
                cells.Add(route, kind);
            }
        }

        return cells;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task Cell(Route route, Kind kind)
    {
        Assert.True(Table.ContainsKey(route), $"{route} has no row in the table.");
        var expected = Expected(route, kind);
        if (string.Equals(expected, Limit, StringComparison.Ordinal))
        {
            return;
        }

        var observed = await Observe(route, kind);
        output.WriteLine($"CELL|{route}|{kind}|{observed}");
        Assert.True(
            string.Equals(expected, observed, StringComparison.Ordinal),
            string.Equals(expected, Open, StringComparison.Ordinal)
                ? $"{route}/{kind} no longer reproduces: it is now '{observed}'. Move it in Table and remove it from OpenCells."
                : $"{route}/{kind}: the table says '{expected}', observed '{observed}'.");
    }

    public static TheoryData<Route, Kind> BuiltCells()
    {
        var cells = new TheoryData<Route, Kind>();
        foreach (var route in Enum.GetValues<Route>())
        {
            foreach (var kind in new[] { Kind.Class, Kind.Struct }.Where(k => !string.Equals(Expected(route, k), Limit, StringComparison.Ordinal)))
            {
                cells.Add(route, kind);
            }
        }

        return cells;
    }

    [Theory]
    [MemberData(nameof(BuiltCells))]
    public async Task BuiltFormCell(Route route, Kind kind)
    {
        var expected = BuiltForm.TryGetValue((route, kind), out var own) ? own : Expected(route, kind);
        var observed = await Observe(route, kind, built: true);
        Assert.True(string.Equals(expected, observed, StringComparison.Ordinal), $"BUILT|{route}|{kind}|{expected}|{observed}");
    }

    /// <summary>The cells whose type, as its route writes it (a class sealed), does not pass the shape of #366, S5.</summary>
    private static readonly IReadOnlySet<(Route Route, Kind Kind)> FailsTheShape = new HashSet<(Route, Kind)>
    {
        (Route.CopyConstructor, Kind.Class), (Route.CopyConstructor, Kind.Struct), (Route.CopyConstructor, Kind.Alias),
        (Route.WithInUnverifiedMember, Kind.Alias), (Route.ThisReassigned, Kind.Struct),
        (Route.ThisEscape, Kind.Class), (Route.ThisEscape, Kind.Struct), (Route.WriteThroughRef, Kind.Class),
        (Route.JsonIncludeMember, Kind.Class), (Route.JsonIncludeMember, Kind.Struct),
        (Route.MutablePartChanged, Kind.Class), (Route.MutablePartChanged, Kind.Struct), (Route.MutablePartChanged, Kind.Alias),
        (Route.DataContractSerializer, Kind.Class), (Route.DataContractSerializer, Kind.Struct), (Route.DataContractSerializer, Kind.Alias),
        (Route.UncheckedAssembly, Kind.Class), (Route.UncheckedAssembly, Kind.Struct), (Route.UncheckedAssembly, Kind.Alias),
    };

    /// <summary>The routes whose value is <see langword="null"/> or <see langword="default"/>: the entry check asks those.</summary>
    private static readonly IReadOnlySet<Route> MakesADefault = new HashSet<Route>
    {
        Route.NewWithNoArguments, Route.DefaultInUnprovedCode, Route.DefaultInProvedCode, Route.GenericDefault,
        Route.GenericDefaultInProvedCode, Route.GenericNew, Route.CollectionExpression, Route.ArrayElement, Route.StackAlloc,
        Route.InlineArray, Route.LibraryMadeElement, Route.UnsetMember, Route.UnsetMemberInLibrary, Route.StaticInitializerOrder,
        Route.OutDefault, Route.OrDefaultResult, Route.ActivatorDefault, Route.XmlSerializer,
    };

    /// <summary>Reflection, which #366 leaves out of scope: an entry that stops at the type no longer catches these.</summary>
    private static readonly IReadOnlySet<Route> ByReflection = new HashSet<Route> { Route.UninitializedObject, Route.ReflectionWrite };

    public static TheoryData<Route, Kind> AllCells() => Cells();

    /// <summary>
    /// The column "passes the shape" (#366, S5): it agrees with the answers. Where a type passes, its route cannot give a
    /// broken value that is not a <see langword="default"/>, which is all an entry that no longer walks it still asks.
    /// <see cref="ByReflection"/> is the exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllCells))]
    public async Task PassesTheShape(Route route, Kind kind)
    {
        if (string.Equals(Expected(route, kind), Limit, StringComparison.Ordinal))
        {
            return;
        }

        var built = await Build(route, kind, runtimeChecks: false, checkedLibrary: false, built: kind != Kind.Alias, closed: true);
        var type = built.Compilation.GetTypeByMetadataName("Amount")!;
        var shape = RuledShape.Of(built.Compilation, type, System.Threading.CancellationToken.None);
        output.WriteLine($"SHAPE|{route}|{kind}|{shape.Passes}|{string.Join(" / ", shape.Reasons)}");

        Assert.True(shape.Passes != FailsTheShape.Contains((route, kind)), $"SHAPE|{route}|{kind}|{shape.Passes}|{string.Join(" / ", shape.Reasons)}");
        var answer = BuiltForm.TryGetValue((route, kind), out var own) && kind != Kind.Alias ? own : Expected(route, kind);
        // A source-generated context does not see the alias's generated converter, and makes its default.
        if (shape.Passes && !MakesADefault.Contains(route) && !ByReflection.Contains(route) && (route, kind) != (Route.JsonSourceGenerated, Kind.Alias))
        {
            Assert.True(answer == Throws || answer.StartsWith("Refused CS", StringComparison.Ordinal), $"AGREE|{route}|{kind}|{answer}");
        }
    }
}
