using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Verifiable.Generators;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Measures, for every public member of the framework types the analyzers can trust (#131, step A0), what the
/// gatekeeper and the lowerer do with a call to it. One tiny <c>[Verifiable]</c> method is compiled per member (against the
/// reference assemblies) and then:
/// <list type="bullet">
/// <item>the gatekeeper analyzer runs over the compilation (<c>accepted</c>, or <c>refused:VERxxx</c> by the diagnostics on the call);</item>
/// <item>the lowerer lowers the method directly, with no solver: <c>refused</c> (it reports an error, VER101), <c>opaque</c> (it
/// accepts the call but the result is a fresh unconstrained value) or <c>modelled</c> (anything else);</item>
/// <item>the generator's <c>IsPureCallee</c> is asked about the method, since it decides separately what a constructor may call.</item>
/// </list>
/// The probe passes its arguments as parameters; a second lowering passes literals for the numeric, string and char
/// parameters (some models need constants: <c>new DateOnly(2020, 1, 1)</c>). A member that cannot be probed (no type
/// arguments fit its constraints, a pointer in its signature, a signature the lowerer refuses even with an empty body)
/// is <c>unprobed</c>.
/// </summary>
internal static class BclMemberProbe
{
    internal sealed record Result(string DocId, string Gatekeeper, string Lowerer, string LowererConstants, string Generator);

    private static readonly string[] TypeNames =
    [
        "System.Object", "System.ValueType", "System.Enum", "System.String", "System.Char", "System.Boolean",
        "System.Byte", "System.SByte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64",
        "System.Int128", "System.UInt128", "System.IntPtr", "System.UIntPtr", "System.Half", "System.Single", "System.Double", "System.Decimal",
        "System.Math", "System.MathF", "System.Numerics.BitOperations", "System.Guid", "System.DateOnly", "System.TimeOnly", "System.DateTime",
        "System.DateTimeOffset", "System.TimeSpan", "System.Nullable", "System.Nullable`1",
        "System.ValueTuple", "System.ValueTuple`1", "System.ValueTuple`2", "System.ValueTuple`3",
        "System.ValueTuple`4", "System.ValueTuple`5", "System.ValueTuple`6", "System.ValueTuple`7",
        "System.Collections.Generic.KeyValuePair", "System.Collections.Generic.KeyValuePair`2",
        "System.Collections.Generic.CollectionExtensions",
        "System.IComparable", "System.IComparable`1", "System.IEquatable`1", "System.Collections.Generic.EqualityComparer`1",
        "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IReadOnlyCollection`1",
        "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IEnumerator`1",
        "System.Linq.Enumerable", "System.Linq.IGrouping`2", "System.Linq.ImmutableArrayExtensions",
        "System.Text.RegularExpressions.Regex",
        "System.ReadOnlySpan`1", "System.ReadOnlyMemory`1", "System.MemoryExtensions", "System.Index", "System.Range"
    ];

    private const string ImmutableNamespace = "System.Collections.Immutable";

    /// <summary>Type argument choices tried in turn until a probe compiles (constraints decide which fit).</summary>
    private const int CandidateCount = 9;

    private const int ChunkSize = 500;

    public static IReadOnlyList<Result> Run() => Run(specification: false);

    /// <summary>What the lowerer did with one probe: its verdict (as in the snapshot), the obligation kinds it emitted, and its errors.</summary>
    internal sealed record Lowering(string Verdict, IReadOnlyList<string> ObligationKinds, IReadOnlyList<string> Errors);

    /// <summary>
    /// The lowerer's detail per member (#131, A4): the probe with parameters (<see cref="Plain"/>), the probe with literals
    /// where a gate needs constants (<see cref="Constants"/>, null when the member has none), and the same signature with an
    /// empty body (<see cref="Baseline"/>), whose obligations are not the member's.
    /// </summary>
    internal sealed record Detail(Lowering? Plain, Lowering? Constants, Lowering? Baseline);

    /// <summary>The probe of <see cref="Run()"/>, also reporting the lowerer's obligations for each member that was lowered.</summary>
    public static IReadOnlyList<Result> RunWithDetails(Dictionary<string, Detail> details) => Run(specification: false, details);

    /// <summary>
    /// With <paramref name="specification"/>, each call is made inside <c>Spec.Requires(Use(call))</c> instead, and only the
    /// gatekeeper's verdict is measured (the lowerer and generator columns are <c>-</c>): what a specification may use. A
    /// member whose probe is not an expression (a void call, <c>x++</c>) is <c>unprobed</c> there.
    /// </summary>
    public static IReadOnlyList<Result> Run(bool specification) => Run(specification, null);

    private static IReadOnlyList<Result> Run(bool specification, Dictionary<string, Detail>? details)
    {
        var refs = LoadReferences();
        var baseCompilation = CSharpCompilation.Create("BclTypes", references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var types = CollectTypes(baseCompilation);
        var specs = new List<Spec>();
        foreach (var type in types)
        {
            CollectSpecs(type, specs);
        }

        var typeArgs = ResolveTypeInstantiations(baseCompilation, refs, types);
        var results = new Dictionary<string, Result>(StringComparer.Ordinal);
        var pending = specs.Where(s => typeArgs.ContainsKey(s.Type)).Select(s => new Attempt(s, typeArgs[s.Type], 0)).ToList();
        foreach (var spec in specs.Where(s => !typeArgs.ContainsKey(s.Type)))
        {
            results[spec.DocId] = new Result(spec.DocId, "unprobed", "unprobed", "same", "-");
        }

        for (var round = 0; round < CandidateCount && pending.Count > 0; round++)
        {
            var failed = new List<Attempt>();
            foreach (var chunk in pending.Chunk(ChunkSize))
            {
                RunChunk(baseCompilation, refs, chunk, round, results, failed, specification, details);
            }

            pending = failed.Select(a => a with { MethodCandidate = round + 1 }).ToList();
        }

        foreach (var a in pending)
        {
            results[a.Spec.DocId] = new Result(a.Spec.DocId, "unprobed", "unprobed", "same", "-");
        }

        return results.Values.OrderBy(r => r.DocId, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The members a documentation ID names. Roslyn finds an indexer only by the name <c>Item</c>; one renamed with
    /// <c>[IndexerName]</c> (<c>string</c>'s <c>Chars</c>) is looked up among its type's indexers by its ID.
    /// </summary>
    internal static System.Collections.Immutable.ImmutableArray<ISymbol> SymbolsForDocId(string docId, Compilation compilation)
    {
        var found = DocumentationCommentId.GetSymbolsForDeclarationId(docId, compilation);
        if (found.Length > 0 || !docId.StartsWith("P:", StringComparison.Ordinal) || docId.IndexOf('(') is var paren && paren < 0)
        {
            return found;
        }

        var name = docId[..paren];
        var typeId = "T:" + name[2..name.LastIndexOf('.')];
        return DocumentationCommentId.GetSymbolsForDeclarationId(typeId, compilation).OfType<INamedTypeSymbol>()
            .SelectMany(t => t.GetMembers().OfType<IPropertySymbol>().Where(p => p.IsIndexer && p.GetDocumentationCommentId() == docId))
            .Cast<ISymbol>().ToImmutableArray();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // References and types

    internal static List<MetadataReference> LoadReferences()
    {
        var listFile = Path.Combine(AppContext.BaseDirectory, "bcl-reference-assemblies.txt");
        if (!File.Exists(listFile))
        {
            throw new InvalidOperationException($"'{listFile}' was not written by the test project build (target WriteBclReferenceAssemblies).");
        }

        var refs = File.ReadAllLines(listFile).Where(l => l.Length > 0 && File.Exists(l))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        if (refs.Count == 0)
        {
            throw new InvalidOperationException($"'{listFile}' lists no reference assemblies.");
        }

        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));
        return refs;
    }

    private static List<INamedTypeSymbol> CollectTypes(Compilation compilation)
    {
        var types = new List<INamedTypeSymbol>();
        foreach (var name in TypeNames)
        {
            var type = compilation.GetTypeByMetadataName(name)
                ?? throw new InvalidOperationException($"Type '{name}' was not found in the reference assemblies.");
            types.Add(type);
        }

        var ns = compilation.GlobalNamespace;
        foreach (var part in ImmutableNamespace.Split('.'))
        {
            ns = ns.GetNamespaceMembers().Single(n => n.Name == part);
        }

        void AddNested(INamedTypeSymbol t)
        {
            if (t.DeclaredAccessibility != Accessibility.Public) return;
            types.Add(t);
            foreach (var nested in t.GetTypeMembers()) AddNested(nested);
        }

        foreach (var t in ns.GetTypeMembers()) AddNested(t);
        return types.Where(t => t.TypeKind != TypeKind.Delegate).ToList();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Members

    private sealed record Spec(INamedTypeSymbol Type, ISymbol Member, string DocId, string Kind);

    private sealed record Attempt(Spec Spec, ITypeSymbol[] TypeArguments, int MethodCandidate);

    private static void CollectSpecs(INamedTypeSymbol type, List<Spec> specs)
    {
        void Add(ISymbol m, string kind)
        {
            var id = m.OriginalDefinition.GetDocumentationCommentId();
            if (id is not null) specs.Add(new Spec(type, m, id, kind));
        }

        foreach (var m in type.GetMembers())
        {
            if (m.DeclaredAccessibility != Accessibility.Public || m.IsImplicitlyDeclared && m is not IMethodSymbol { MethodKind: MethodKind.Constructor }) continue;
            if (m.IsStatic && m.IsAbstract) continue;
            switch (m)
            {
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                    Add(method, "method");
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false } ctor when !type.IsAbstract && !type.IsStatic:
                    Add(ctor, "ctor");
                    break;
                case IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } op:
                    Add(op, "operator");
                    break;
                case IPropertySymbol { GetMethod.DeclaredAccessibility: Accessibility.Public } prop:
                    Add(prop, "property");
                    break;
                case IFieldSymbol { IsConst: false } field when type.TypeKind != TypeKind.Enum:
                    Add(field, "field");
                    break;
            }
        }

        // A struct without a constructor of its own: `new S()` makes the all-zero value.
        if (type.IsValueType && type.TypeKind == TypeKind.Struct &&
            !type.GetMembers().Any(m => m is IMethodSymbol { MethodKind: MethodKind.Constructor, Parameters.Length: 0, DeclaredAccessibility: Accessibility.Public }))
        {
            var id = "M:" + type.OriginalDefinition.GetDocumentationCommentId()![2..] + ".#ctor";
            specs.Add(new Spec(type, type, id, "defaultctor"));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Type instantiation

    internal static ITypeSymbol[] ArgsFor(Compilation c, int count, int candidate)
    {
        ITypeSymbol Special(SpecialType t) => c.GetSpecialType(t);
        ITypeSymbol Pick(int i) => candidate switch
        {
            0 => Special(SpecialType.System_Int32),
            1 => Special(SpecialType.System_String),
            2 => i % 2 == 0 ? Special(SpecialType.System_Int32) : Special(SpecialType.System_String),
            3 => i % 2 == 0 ? Special(SpecialType.System_String) : Special(SpecialType.System_Int32),
            4 => Special(SpecialType.System_Object),
            5 => Special(SpecialType.System_Double),
            6 => Special(SpecialType.System_Int64),
            7 => i % 2 == 0 ? Special(SpecialType.System_Int32) : Special(SpecialType.System_Boolean),
            _ => c.GetTypeByMetadataName("System.DayOfWeek")!
        };
        return Enumerable.Range(0, count).Select(Pick).ToArray();
    }

    /// <summary>The type, constructed with the first candidate type arguments that satisfy its constraints (<c>System.Enum</c> is probed on a concrete enum).</summary>
    private static Dictionary<INamedTypeSymbol, ITypeSymbol[]> ResolveTypeInstantiations(
        Compilation baseCompilation, List<MetadataReference> refs, List<INamedTypeSymbol> types)
    {
        var map = new Dictionary<INamedTypeSymbol, ITypeSymbol[]>(SymbolEqualityComparer.Default);
        var generic = new List<(INamedTypeSymbol Type, int Count)>();
        foreach (var t in types)
        {
            var count = TotalArity(t);
            if (count == 0) map[t] = [];
            else generic.Add((t, count));
        }

        var source = new StringBuilder("#nullable enable\n");
        var lines = new List<(INamedTypeSymbol Type, int Candidate)>();
        foreach (var (type, count) in generic)
        {
            for (var cand = 0; cand < CandidateCount; cand++)
            {
                var constructed = Construct(type, ArgsFor(baseCompilation, count, cand), baseCompilation);
                source.Append("class D").Append(lines.Count).Append(" { void M(").Append(Show(constructed)).Append(" a) { } }\n");
                lines.Add((type, cand));
            }
        }

        var comp = CSharpCompilation.Create("TypeCheck", [CSharpSyntaxTree.ParseText(source.ToString(), new CSharpParseOptions(LanguageVersion.Preview))],
            refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var bad = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Location.GetLineSpan().StartLinePosition.Line - 1).ToHashSet();
        for (var i = 0; i < lines.Count; i++)
        {
            var (type, cand) = lines[i];
            if (!bad.Contains(i) && !map.ContainsKey(type))
            {
                map[type] = ArgsFor(baseCompilation, TotalArity(type), cand);
            }
        }

        return map;
    }

    internal static int TotalArity(INamedTypeSymbol t) => t.Arity + (t.ContainingType is { } o ? TotalArity(o) : 0);

    internal static INamedTypeSymbol Construct(INamedTypeSymbol def, ITypeSymbol[] allArgs, Compilation compilation)
    {
        var outerCount = def.ContainingType is { } o ? TotalArity(o) : 0;
        var outer = def.ContainingType is { } oDef ? Construct(oDef.OriginalDefinition, allArgs[..outerCount], compilation) : null;
        var current = outer is null ? def.OriginalDefinition : outer.GetTypeMembers(def.Name, def.Arity).Single();
        return def.Arity == 0 ? current : current.Construct(allArgs[outerCount..]);
    }

    private static readonly SymbolDisplayFormat Format =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

    internal static string Show(ITypeSymbol type) => type.ToDisplayString(Format);

    // ---------------------------------------------------------------------------------------------------------------
    // Probe text

    private sealed record Probe(Attempt Attempt, string Signature, string Body, string? ConstBody);

    private static Probe? BuildProbe(Compilation compilation, Attempt a)
    {
        var spec = a.Spec;
        var declared = Construct(spec.Type, a.TypeArguments, compilation);
        // System.Enum members are probed on a concrete enum, as a call on one binds to them.
        var receiverType = spec.Type.SpecialType == SpecialType.System_Enum
            ? compilation.GetTypeByMetadataName("System.DayOfWeek")!
            : declared;

        if (spec.Kind == "defaultctor")
        {
            return new Probe(a, "", $"_ = new {Show(declared)}();", null);
        }

        // The member as constructed from the type's arguments.
        ISymbol? member = spec.Kind == "defaultctor" ? null : declared.GetMembers().FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, spec.Member.OriginalDefinition));
        if (member is null) return null;

        if (member is IMethodSymbol { IsGenericMethod: true } generic)
        {
            member = generic.Construct(ArgsFor(compilation, generic.TypeParameters.Length, a.MethodCandidate));
        }

        var parameters = member switch
        {
            IMethodSymbol m => m.Parameters,
            IPropertySymbol p => p.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty
        };

        if (parameters.Any(p => Unprobeable(p.Type)) || Unprobeable(member is IMethodSymbol mm ? mm.ReturnType : member is IPropertySymbol pp ? pp.Type : member is IFieldSymbol ff ? ff.Type : null))
        {
            return null;
        }

        // The operators and conversions IntPtr and UIntPtr declare are never called from C#: on nint and nuint the
        // language's own operators win (`a + 1` is an `add`, `(int)a` a `conv.i4`), so a probe would test those (#194).
        if (member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion, ContainingType.SpecialType: SpecialType.System_IntPtr or SpecialType.System_UIntPtr })
        {
            return null;
        }

        var isExtension = member is IMethodSymbol { IsExtensionMethod: true };
        var hasReceiver = !member.IsStatic || isExtension;
        var decls = new List<string>();

        if (hasReceiver)
        {
            var recvType = isExtension ? parameters[0].Type : receiverType;
            // Code passes an immutable array where a LINQ method takes IEnumerable<T>; the lowerer models only those.
            if (isExtension && spec.Type.Name == "Enumerable" && recvType is INamedTypeSymbol seq &&
                seq.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>")
            {
                recvType = compilation.GetTypeByMetadataName("System.Collections.Immutable.ImmutableArray`1")!.Construct(seq.TypeArguments[0]);
            }

            if (Unprobeable(recvType)) return null;
            decls.Add($"{Show(recvType)} a0");
        }

        var constable = false;
        string Arg(int index, IParameterSymbol p, bool constants)
        {
            var name = "a" + (index + 1);
            var prefix = p.RefKind switch { RefKind.Ref => "ref ", RefKind.In => "in ", RefKind.Out => "out ", _ => "" };
            if (p.RefKind == RefKind.Out)
            {
                return "out var o" + (index + 1);
            }

            if (p.Type.ToDisplayString() == "System.StringComparison" && p.RefKind == RefKind.None)
            {
                return "global::System.StringComparison.Ordinal";
            }

            if (p.Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate } del && del.DelegateInvokeMethod is { } invoke &&
                invoke.Parameters.All(q => q.RefKind == RefKind.None) && p.RefKind == RefKind.None)
            {
                var ps = string.Join(", ", invoke.Parameters.Select(_ => "_"));
                // Cast to the parameter's delegate type, so the call binds to this overload and not to a better one (#202:
                // Sum(x => default) would otherwise bind to Sum(Func<T, int>) for every Sum(Func<T, ...>)).
                return invoke.ReturnsVoid ? $"({Show(del)})(static ({ps}) => {{ }})" : $"({Show(del)})(static ({ps}) => default)";
            }

            if (constants && p.RefKind == RefKind.None && Literal(p.Type) is { } lit)
            {
                constable = true;
                return lit;
            }

            return prefix + name;
        }

        string Params(bool constants, out List<string> declsOut)
        {
            declsOut = new List<string>(decls);
            var args = new List<string>();
            var skip = isExtension ? 1 : 0;
            for (var i = skip; i < parameters.Length; i++)
            {
                var p = parameters[i];
                var arg = Arg(i, p, constants);
                args.Add(arg);
                if (arg == "a" + (i + 1) || arg == "ref a" + (i + 1) || arg == "in a" + (i + 1))
                {
                    declsOut.Add($"{Show(p.Type)} a{i + 1}");
                }
            }

            return string.Join(", ", args);
        }

        string Statement(bool constants, out string signature)
        {
            if (member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator, Name: "op_Increment" or "op_Decrement" or "op_CheckedIncrement" or "op_CheckedDecrement" })
            {
                constants = false;
            }

            var args = Params(constants, out var d);
            signature = string.Join(", ", d);
            var typeShown = Show(declared);
            string target = hasReceiver && !isExtension ? "a0" : typeShown;
            if (isExtension) args = args.Length == 0 ? "a0" : "a0, " + args;
            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.Constructor }:
                    return $"_ = new {typeShown}({args});";
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } m:
                {
                    var targs = m.IsGenericMethod ? "<" + string.Join(", ", m.TypeArguments.Select(Show)) + ">" : "";
                    var call = $"{target}.{Escape(m.Name)}{targs}({args})";
                    if (spec.Type.Name is "Enumerable" or "ImmutableArrayExtensions" && m.ReturnType is INamedTypeSymbol { Name: "IEnumerable" or "IOrderedEnumerable" })
                    {
                        // The lazy result of a query is not a value the lowerer follows until something consumes it.
                        call = $"global::System.Linq.Enumerable.Count({call})";
                    }

                    return m.ReturnsVoid ? call + ";" : "_ = " + call + ";";
                }
                case IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } op:
                    return OperatorStatement(op, args);
                case IPropertySymbol { IsIndexer: true }:
                    return $"_ = {target}[{args}];";
                case IPropertySymbol prop:
                    return $"_ = {target}.{Escape(prop.Name)};";
                case IFieldSymbol field:
                    return $"_ = {target}.{Escape(field.Name)};";
                default:
                    throw new InvalidOperationException(member.ToDisplayString());
            }
        }

        string OperatorStatement(IMethodSymbol op, string args)
        {
            var name = op.Name;
            var a = args.Split(", ");
            if (name is "op_Implicit")
            {
                return $"{Show(op.ReturnType)} r_ = {a[0]};";
            }

            if (name is "op_Explicit")
            {
                return $"_ = ({Show(op.ReturnType)}){a[0]};";
            }

            if (name is "op_CheckedExplicit")
            {
                return $"_ = checked(({Show(op.ReturnType)}){a[0]});";
            }

            if (name is "op_Increment" or "op_Decrement" or "op_CheckedIncrement" or "op_CheckedDecrement")
            {
                var sym = name.EndsWith("Increment", StringComparison.Ordinal) ? "++" : "--";
                var s = $"{a[0].Replace("ref ", "")}{sym};";
                return name.StartsWith("op_Checked", StringComparison.Ordinal) ? $"checked {{ {s} }}" : s;
            }

            var checkedOp = name.StartsWith("op_Checked", StringComparison.Ordinal);
            var core = checkedOp ? "op_" + name["op_Checked".Length..] : name;
            string? binary = core switch
            {
                "op_Addition" => "+",
                "op_Subtraction" => "-",
                "op_Multiply" => "*",
                "op_Division" => "/",
                "op_Modulus" => "%",
                "op_BitwiseAnd" => "&",
                "op_BitwiseOr" => "|",
                "op_ExclusiveOr" => "^",
                "op_LeftShift" => "<<",
                "op_RightShift" => ">>",
                "op_UnsignedRightShift" => ">>>",
                "op_Equality" => "==",
                "op_Inequality" => "!=",
                "op_LessThan" => "<",
                "op_GreaterThan" => ">",
                "op_LessThanOrEqual" => "<=",
                "op_GreaterThanOrEqual" => ">=",
                _ => null
            };
            string? unary = core switch
            {
                "op_UnaryNegation" => "-",
                "op_UnaryPlus" => "+",
                "op_OnesComplement" => "~",
                "op_LogicalNot" => "!",
                _ => null
            };
            string expr;
            if (binary is not null && a.Length == 2) expr = $"{a[0]} {binary} {a[1]}";
            else if (unary is not null && a.Length == 1) expr = $"{unary}{a[0]}";
            else return "/* unsupported operator */ _ = default(int);";
            return checkedOp ? $"_ = checked({expr});" : $"_ = {expr};";
        }

        var body = Statement(false, out var signature);
        string? constBody = null;
        var constantBody = Statement(true, out _);
        if (constable)
        {
            constBody = constantBody;
        }

        return new Probe(a, signature, body, constBody);
    }

    internal static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static string? Literal(ITypeSymbol type) => type.TypeKind == TypeKind.Enum ? $"default({Show(type)})" : type.SpecialType switch
    {
        SpecialType.System_Int32 => "1",
        SpecialType.System_Int64 => "1L",
        SpecialType.System_IntPtr => "(nint)1",
        SpecialType.System_UIntPtr => "(nuint)1",
        SpecialType.System_UInt32 => "1u",
        SpecialType.System_UInt64 => "1ul",
        SpecialType.System_Int16 => "(short)1",
        SpecialType.System_UInt16 => "(ushort)1",
        SpecialType.System_Byte => "(byte)1",
        SpecialType.System_SByte => "(sbyte)1",
        SpecialType.System_Double => "1.0",
        SpecialType.System_Single => "1.0f",
        SpecialType.System_Decimal => "1m",
        SpecialType.System_Boolean => "true",
        SpecialType.System_Char => "'a'",
        SpecialType.System_String => "\"a\"",
        _ => null
    };

    internal static bool Unprobeable(ITypeSymbol? type) => type switch
    {
        null => false,
        IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
        IArrayTypeSymbol arr => Unprobeable(arr.ElementType),
        INamedTypeSymbol named => named.Name is "TypedReference" or "ArgIterator" or "RuntimeArgumentHandle" || named.TypeArguments.Any(Unprobeable),
        _ => false
    };

    // ---------------------------------------------------------------------------------------------------------------
    // Running a chunk of probes

    private static void RunChunk(
        Compilation baseCompilation,
        List<MetadataReference> refs,
        Attempt[] chunk,
        int round,
        Dictionary<string, Result> results,
        List<Attempt> failed,
        bool specification,
        Dictionary<string, Detail>? details)
    {
        var probes = new List<(Probe Probe, int Line)>();
        var source = new StringBuilder();
        source.Append("#nullable enable\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing Verifiable.Contracts;\n[Verifiable]\npublic static class Probes\n{\n");
        var line = 8; // zero-based line of the next text
        if (specification)
        {
            source.Append("public static bool Use<T>(T value) => true;\n");
            line++;
        }

        var signatures = new Dictionary<string, int>(StringComparer.Ordinal);
        var baselines = new List<(string Signature, int Line)>();

        foreach (var a in chunk)
        {
            Probe? probe;
            try
            {
                probe = BuildProbe(baseCompilation, a);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                probe = null;
            }

            if (probe is not null && specification)
            {
                probe = SpecificationBody(probe.Body) is { } specBody
                    ? probe with { Body = specBody, ConstBody = probe.ConstBody is null ? null : SpecificationBody(probe.ConstBody) }
                    : null;
            }

            if (probe is null)
            {
                // Retrying with other type arguments cannot help a member that has no probe at all.
                results[a.Spec.DocId] = new Result(a.Spec.DocId, "unprobed", "unprobed", "same", "-");
                continue;
            }

            probes.Add((probe, line));
            source.Append("public static void P").Append(probes.Count - 1).Append('(').Append(probe.Signature).Append(")\n");
            source.Append("{ ").Append(probe.Body).Append(" }\n");
            line += 2;
            if (probe.ConstBody is not null)
            {
                source.Append("public static void Q").Append(probes.Count - 1).Append('(').Append(probe.Signature).Append(")\n");
                source.Append("{ ").Append(probe.ConstBody).Append(" }\n");
                line += 2;
            }
        }

        // An empty method with each distinct signature: what the lowerer and gatekeeper make of the parameters alone.
        var sigLines = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sig in probes.Select(p => p.Probe.Signature).Distinct(StringComparer.Ordinal))
        {
            sigLines[sig] = line;
            source.Append("public static void B").Append(sigLines.Count - 1).Append('(').Append(sig).Append(")\n{ }\n");
            line += 2;
        }

        source.Append("}\n");

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source.ToString(), parseOptions, path: "Probes.cs");
        var compilation = CSharpCompilation.Create("BclProbes", [tree], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var errorLines = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Location.GetLineSpan().StartLinePosition.Line).ToHashSet();

        var gatekeeperDiagnostics = compilation.WithAnalyzers([new VerifiableGatekeeperAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (gatekeeperDiagnostics.Any(d => d.Id == "AD0001"))
        {
            throw new InvalidOperationException("The gatekeeper crashed on a probe: " + gatekeeperDiagnostics.First(d => d.Id == "AD0001").GetMessage());
        }

        var gatekeeper = gatekeeperDiagnostics
            .GroupBy(d => d.Location.GetLineSpan().StartLinePosition.Line)
            .ToDictionary(g => g.Key, g => g.Select(d => d.Id).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToArray());

        var model = compilation.GetSemanticModel(tree);
        var methods = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().ToDictionary(m => m.Identifier.Text);

        var sigVerdict = new Dictionary<string, (string Gatekeeper, string Lowerer, Lowering? Detail)>(StringComparer.Ordinal);
        foreach (var (sig, sigLine) in sigLines)
        {
            var name = "B" + sigLines.Keys.ToList().IndexOf(sig);
            var gk = errorLines.Contains(sigLine) || errorLines.Contains(sigLine + 1) ? "unprobed" : GatekeeperVerdict(gatekeeper, sigLine, sigLine + 1);
            Lowering? lowering = errorLines.Contains(sigLine) || specification ? null : Lower(compilation, model, methods[name]);
            var lw = errorLines.Contains(sigLine) ? "unprobed" : specification ? "-" : lowering!.Verdict;
            sigVerdict[sig] = (gk, lw, lowering);
        }

        for (var i = 0; i < probes.Count; i++)
        {
            var (probe, start) = probes[i];
            var docId = probe.Attempt.Spec.DocId;
            if (errorLines.Contains(start) || errorLines.Contains(start + 1) ||
                (probe.ConstBody is not null && (errorLines.Contains(start + 2) || errorLines.Contains(start + 3))))
            {
                if (round + 1 < CandidateCount && probe.Attempt.Spec.Member is IMethodSymbol { IsGenericMethod: true })
                {
                    failed.Add(probe.Attempt);
                }
                else
                {
                    results[docId] = new Result(docId, "unprobed", "unprobed", "same", "-");
                }

                continue;
            }

            var sigLw = sigVerdict[probe.Signature].Lowerer;
            // Diagnostics of the signature (a parameter type the gatekeeper refuses) are reported at the signature's line.
            var gkVerdict = GatekeeperVerdict(gatekeeper, start + 1, start + 1);
            if (probe.ConstBody is not null && GatekeeperVerdict(gatekeeper, start + 3, start + 3) is var gkConst && gkConst != gkVerdict)
            {
                // A member whose argument gate needs constants (a constant date, a constant regex pattern): accepted with literals only.
                gkVerdict += "/literals:" + gkConst;
            }
            if (specification)
            {
                results[docId] = new Result(docId, gkVerdict, "-", "same", "-");
                continue;
            }

            var plain = sigLw == "refused" || sigLw == "unprobed" ? null : Lower(compilation, model, methods["P" + i]);
            var lwVerdict = plain?.Verdict ?? "unprobed";
            var lwConst = "same";
            Lowering? withConstants = null;
            if (probe.ConstBody is not null)
            {
                withConstants = sigLw == "refused" || sigLw == "unprobed" ? null : Lower(compilation, model, methods["Q" + i]);
                lwConst = withConstants?.Verdict ?? "unprobed";
                if (lwConst == lwVerdict) lwConst = "same";
            }

            if (details is not null)
            {
                details[docId] = new Detail(plain, withConstants, sigVerdict[probe.Signature].Detail);
            }

            results[docId] = new Result(docId, gkVerdict, lwVerdict, lwConst, GeneratorVerdict(compilation, model, methods["P" + i]));
        }
    }

    private static readonly Regex ImplicitConversionStatement = new(@"^(?<type>\S+) r_ = (?<value>.+);$", RegexOptions.CultureInvariant);

    /// <summary>The probe statement as a specification: <c>Spec.Requires(Use(value))</c>, or null when it is not a value.</summary>
    private static string? SpecificationBody(string body)
    {
        if (body.StartsWith("_ = ", StringComparison.Ordinal) && body.EndsWith(';'))
        {
            return $"global::Verifiable.Contracts.Spec.Requires(Use({body[4..^1]}));";
        }

        if (ImplicitConversionStatement.Match(body) is { Success: true } m)
        {
            return $"global::Verifiable.Contracts.Spec.Requires(Use<{m.Groups["type"].Value}>({m.Groups["value"].Value}));";
        }

        return null;
    }

    private static string GatekeeperVerdict(Dictionary<int, string[]> byLine, int firstLine, int lastLine)
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        for (var l = firstLine; l <= lastLine; l++)
        {
            if (byLine.TryGetValue(l, out var found)) ids.UnionWith(found);
        }

        return ids.Count == 0 ? "accepted" : "refused:" + string.Join("+", ids);
    }

    private static readonly Regex OpaqueDeclaration = new(
        @"\(declare-const ssa_\d+_(call_\w*|prop(_\w*)?|sprop|virt_\w*|fld|bin)\s", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string LowerVerdict(Compilation compilation, SemanticModel model, MethodDeclarationSyntax syntax) =>
        Lower(compilation, model, syntax).Verdict;

    internal static Lowering Lower(Compilation compilation, SemanticModel model, MethodDeclarationSyntax syntax)
    {
        var method = model.GetDeclaredSymbol(syntax)!;
        if (model.GetOperation(syntax) is not IMethodBodyOperation block)
        {
            return new Lowering("unprobed", [], []);
        }

        try
        {
            var lowerer = new CfgSsaLowerer(compilation, method);
            var cfg = ControlFlowGraph.Create(block);
            var outcome = lowerer.Lower(cfg, ImmutableArray.Create<IOperation>(block));
            var kinds = outcome.Obligations.Select(o => o.Kind).ToList();
            var errors = outcome.Errors.Select(e => e.Error).ToList();
            if (outcome.Errors.Count > 0)
            {
                return new Lowering("refused", kinds, errors);
            }

            return new Lowering(OpaqueDeclaration.IsMatch(lowerer.PremisePrefix(0)) ? "opaque" : "modelled", kinds, errors);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Lowering("crash:" + ex.GetType().Name, [], []);
        }
    }

    private static readonly MethodInfo? IsPureCallee =
        typeof(ContractMetadataGenerator).GetMethod("IsPureCallee", BindingFlags.NonPublic | BindingFlags.Static);

    private static string GeneratorVerdict(Compilation compilation, SemanticModel model, MethodDeclarationSyntax syntax)
    {
        // The innermost call: a LINQ operator is probed as Count(<call>), and the generator is asked about <call>.
        var call = syntax.Body!.DescendantNodes().OfType<InvocationExpressionSyntax>().LastOrDefault();
        if (call is null || IsPureCallee is null || model.GetSymbolInfo(call).Symbol is not IMethodSymbol callee)
        {
            return "-";
        }

        return (bool)IsPureCallee.Invoke(null, [callee, model.GetOperation(call)])! ? "pure" : "impure";
    }
}
