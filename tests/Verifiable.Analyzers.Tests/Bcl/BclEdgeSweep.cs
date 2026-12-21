using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #335: the deterministic edge sweep of every modelled <see cref="BclManifest"/> entry. The random translation-validation
/// tests (<c>Tv*.cs</c>) sample the space, and so can miss a single bad combination (#314: <c>(^1).GetOffset(int.MinValue)</c> was hit by
/// about 0.05% of the random programs). The sweep does not sample. For each entry it takes the signature of the member, chooses
/// extreme values for each parameter from its type (<see cref="Values"/>), builds the calls from them (the whole cross product when it
/// has at most <see cref="FullProductLimit"/> calls, else a deterministic cover of it: every value of every parameter, and the corners)
/// and <see cref="BclEdgeSweepRunner"/> compares what the CLR does with what the analyzer proves. No random seed is involved.
/// </summary>
internal static partial class BclEdgeSweep
{
    /// <summary>The cross product of the parameters' values is taken whole up to this many calls.</summary>
    internal const int FullProductLimit = 64;

    /// <summary>The type-argument candidates tried in turn (see <see cref="BclMemberProbe.ArgsFor"/>).</summary>
    internal const int Candidates = 9;

    /// <summary>One call. <c>Inline</c> and <c>Locals</c> are the statements of a method with no parameters, ending in a <c>return</c>.</summary>
    /// <remarks>
    /// <c>Params</c> is for a call the analyzer refuses on constants (a rotate of two constants): the values are method parameters that the
    /// verification pins with <c>Spec.Requires</c>. <c>Support</c> and <c>Outside</c> are members of the class and types beside it that
    /// a hand-written shape needs (<c>§</c> in them is the number of the call, so that each call has its own).
    /// </remarks>
    internal sealed record Case(string DocId, string Describe, string Inline, string Locals, string ResultType, string[] Args,
        string Support = "", string Outside = "", (string Type, string Value)[]? Params = null);

    /// <summary>The sweep of one entry: the values of each parameter and the calls built from them.</summary>
    internal sealed record Plan(BclEntry Entry, int Candidate, IReadOnlyList<IReadOnlyList<string>> Domains, IReadOnlyList<Case> Cases, IReadOnlyList<string>? FallbackTypes = null)
    {
        /// <summary>Whether every value of every parameter's domain is in at least one call (what the cover guarantees).</summary>
        internal bool CoversEveryValue() => Domains.Select((d, p) => d.All(v => Cases.Any(c => string.Equals(c.Args[p], v, StringComparison.Ordinal)))).All(b => b);
    }

    private static readonly Lazy<CSharpCompilation> Reference = new(() => CSharpCompilation.Create("BclSweepRefs",
        references: BclMemberProbe.LoadReferences(), options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

    internal static CSharpCompilation ReferenceCompilation => Reference.Value;

    private static readonly Lazy<(IReadOnlyDictionary<string, Plan> Plans, IReadOnlyDictionary<string, string> Unplanned)> PlanMap = new(BuildPlans);

    /// <summary>The sweep of every modelled entry (<see cref="BclModel.Opaque"/> members are total and have no model to check).</summary>
    internal static IReadOnlyDictionary<string, Plan> Plans() => PlanMap.Value.Plans;

    /// <summary>The entries the sweep could not plan, with the reason.</summary>
    internal static IReadOnlyDictionary<string, string> Unplanned => PlanMap.Value.Unplanned;

    /// <summary>
    /// The types that can only take <c>default</c> in a sweep, each with the reason. A plan that falls back to <c>default(T)</c> for any
    /// other type has no real values for it, and does not count as a sweep (<see cref="BclManifestTests.EntriesWithoutSweep"/>).
    /// </summary>
    internal static IReadOnlyDictionary<string, string> DefaultOnly { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["global::System.ValueTuple"] = "the non-generic ValueTuple has no fields and no state: default is its only value",
    };

    private static (IReadOnlyDictionary<string, Plan>, IReadOnlyDictionary<string, string>) BuildPlans()
    {
        var plans = new Dictionary<string, Plan>(StringComparer.Ordinal);
        var unplanned = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in BclManifest.Entries.Where(e => e.Model != BclModel.Opaque))
        {
            var why = "";
            for (var cand = 0; cand < Candidates && !plans.ContainsKey(entry.DocId); cand++)
            {
                var plan = Build(entry, cand, out why);
                if (plan is { Cases.Count: > 0 })
                {
                    plans[entry.DocId] = plan;
                }
            }

            if (!plans.ContainsKey(entry.DocId))
            {
                unplanned[entry.DocId] = why;
            }
        }

        return (plans, unplanned);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Planning one entry at one type-argument candidate

    internal static string Ident(string prefix, int n) => prefix + n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The plan of an entry at a type-argument candidate, or null (with the reason) when a parameter's type has no values.</summary>
    internal static Plan? Build(BclEntry entry, int candidate, out string why)
    {
        why = "";
        var comp = ReferenceCompilation;
        if (HandShape(entry, candidate) is { } hand)
        {
            return hand;
        }

        var found = BclMemberProbe.SymbolsForDocId(entry.DocId, comp);
        if (found.Length == 0 && StructConstructorPlan(entry, candidate, comp) is { } structPlan)
        {
            return structPlan;
        }

        if (found.Length != 1)
        {
            why = $"{found.Length} symbols";
            return null;
        }

        var def = found[0];
        var declared = BclMemberProbe.Construct(def.ContainingType, BclMemberProbe.ArgsFor(comp, BclMemberProbe.TotalArity(def.ContainingType), candidate), comp);
        var member = declared.GetMembers().FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, def.OriginalDefinition));
        if (member is null)
        {
            why = "member not found on the constructed type";
            return null;
        }

        if (member is IMethodSymbol { IsGenericMethod: true } generic)
        {
            member = generic.Construct(BclMemberProbe.ArgsFor(comp, generic.TypeParameters.Length, candidate));
        }

        return PlanOf(entry, candidate, new Shape(member, declared, comp), out why);
    }

    /// <summary>A struct's implicit parameterless constructor has no symbol: its one call is <c>new T()</c>.</summary>
    private static Plan? StructConstructorPlan(BclEntry entry, int candidate, Compilation comp)
    {
        if (!entry.DocId.EndsWith(".#ctor", StringComparison.Ordinal) ||
            DocumentationCommentId.GetSymbolsForDeclarationId("T:" + entry.DocId[2..^6], comp) is not [INamedTypeSymbol structType])
        {
            return null;
        }

        var shown = BclMemberProbe.Show(structType);
        var body = $"return new {shown}();";
        return new Plan(entry, candidate, [], [new Case(entry.DocId, $"new {shown}()", body, body, shown, [])]);
    }

    /// <summary>The member of one call, the type it is on, and what the call needs besides its parameters (a receiver, an extension this).</summary>
    private sealed record Shape(ISymbol Member, INamedTypeSymbol Declared, Compilation Comp)
    {
        internal ImmutableArray<IParameterSymbol> Parameters => Member switch
        {
            IMethodSymbol m => m.Parameters,
            IPropertySymbol p => p.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };

        internal bool IsExtension => Member is IMethodSymbol { IsExtensionMethod: true };

        internal bool IsOperator => Member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion };

        internal bool HasReceiver =>
            (!Member.IsStatic || IsExtension) && !IsOperator && Member is not IMethodSymbol { MethodKind: MethodKind.Constructor };

        /// <summary>The type of the receiver: an extension's first parameter, else the type; an enum's is a concrete enum.</summary>
        internal ITypeSymbol ReceiverType(ITypeSymbol ownType)
        {
            if (ownType.SpecialType == SpecialType.System_Enum)
            {
                return Comp.GetTypeByMetadataName("System.DayOfWeek")!;
            }

            return IsExtension ? Parameters[0].Type : ownType;
        }
    }

    private static Plan? PlanOf(BclEntry entry, int candidate, Shape shape, out string why)
    {
        why = "";
        var fallbacks = new List<string>();
        var ctx = new ValueContext(shape.Comp, entry.Throws.Any(t => t.Heavy is not null), shape.Declared, fallbacks);

        // The slots: the receiver first, then each parameter that is passed in (an out parameter has no value to choose).
        var slots = new List<(string Name, string? ParameterName, ITypeSymbol Type)>();
        if (shape.HasReceiver)
        {
            slots.Add(("a0", null, shape.ReceiverType(shape.Declared)));
        }

        for (var i = shape.IsExtension ? 1 : 0; i < shape.Parameters.Length; i++)
        {
            if (shape.Parameters[i].RefKind != RefKind.Out)
            {
                slots.Add((Ident("a", i + 1), shape.Parameters[i].Name, shape.Parameters[i].Type));
            }
        }

        var domains = new List<IReadOnlyList<string>>();
        foreach (var (name, parameterName, type) in slots)
        {
            var values = Values(type, ctx with { ParameterName = parameterName, Owner = shape.Member.Name }, 0);
            if (values is null || values.Count == 0)
            {
                why = $"no values for {BclMemberProbe.Show(type)} ({name})";
                return null;
            }

            domains.Add(values);
        }

        var cases = new List<Case>();
        foreach (var combo in Combinations(domains))
        {
            var call = shape.Member is IMethodSymbol { Name: "RotateLeft" or "RotateRight", IsStatic: true } rotate
                ? RotateCase(entry.DocId, rotate, slots.Select(x => x.Type).ToList(), combo)
                : Render(entry.DocId, shape, combo);
            if (call is null)
            {
                why = "unsupported member shape";
                return null;
            }

            cases.Add(call);
        }

        return new Plan(entry, candidate, domains, cases, fallbacks.Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>The prover refuses a rotate of two constants (a JIT folding bug), so each value is a parameter pinned by a precondition.</summary>
    private static Case RotateCase(string docId, IMethodSymbol rotate, List<ITypeSymbol> types, string[] combo)
    {
        var ps = types.Select((t, k) => (LocalType(t), combo[k])).ToArray();
        var call = $"return {BclMemberProbe.Show(rotate.ContainingType)}.{rotate.Name}({string.Join(", ", ps.Select((_, k) => Ident("p", k)))});";
        return new Case(docId, $"{rotate.Name}({string.Join(", ", combo)})", call, call, BclMemberProbe.Show(rotate.ReturnType), combo, Params: ps);
    }

    /// <summary>The whole cross product when small; else every value of every domain, and the corners, in a fixed order.</summary>
    internal static List<string[]> Combinations(IReadOnlyList<IReadOnlyList<string>> domains)
    {
        if (domains.Count == 0)
        {
            return [[]];
        }

        long product = 1;
        foreach (var d in domains)
        {
            product = Math.Min(product * d.Count, 1_000_000);
        }

        return product <= FullProductLimit ? CrossProduct(domains, (int)product) : Cover(domains);
    }

    private static List<string[]> CrossProduct(IReadOnlyList<IReadOnlyList<string>> domains, int product)
    {
        var result = new List<string[]>();
        var index = new int[domains.Count];
        for (var n = 0; n < product; n++)
        {
            result.Add(index.Select((v, p) => domains[p][v]).ToArray());
            for (var p = domains.Count - 1; p >= 0; p--)
            {
                if (++index[p] < domains[p].Count)
                {
                    break;
                }

                index[p] = 0;
            }
        }

        return result;
    }

    private static List<string[]> Cover(IReadOnlyList<IReadOnlyList<string>> domains)
    {
        var result = new List<string[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string[] combo)
        {
            if (seen.Add(string.Join('\u0001', combo)))
            {
                result.Add(combo);
            }
        }

        Add(domains.Select(d => d[0]).ToArray());
        Add(domains.Select(d => d[^1]).ToArray());
        for (var i = 0; i < domains.Max(d => d.Count); i++)
        {
            Add(domains.Select((d, p) => d[(i + p * 2) % d.Count]).ToArray());
        }

        // Every value of every domain must be there, each next to the first value of the other domains too.
        for (var p = 0; p < domains.Count; p++)
        {
            foreach (var v in domains[p].Where(v => !result.Exists(c => string.Equals(c[p], v, StringComparison.Ordinal))))
            {
                Add(domains.Select((d, q) => q == p ? v : d[0]).ToArray());
            }
        }

        return result;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Rendering a call

    private static Case? Render(string docId, Shape shape, string[] combo)
    {
        var inline = Compose(shape, combo, locals: false);
        var withLocals = Compose(shape, combo, locals: true);
        if (inline is null || withLocals is null)
        {
            return null;
        }

        var outTypes = shape.Parameters.Where(p => p.RefKind == RefKind.Out).Select(p => p.Type).ToList();
        var ret = shape.Member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor } c => (ITypeSymbol)c.ContainingType,
            IMethodSymbol m => m.ReturnType,
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => shape.Comp.GetSpecialType(SpecialType.System_Object),
        };
        var resultType = ResultTypeOf(ret, outTypes, out var wrap);
        return new Case(docId, $"{shape.Member.Name}({string.Join(", ", combo)})", Finish(inline, wrap), Finish(withLocals, wrap), resultType, combo);
    }

    /// <summary>
    /// The statements before the call, the call, and the out variables, joined by <c>\u0002</c>. With <paramref name="locals"/>, each value is
    /// first assigned to a local (a decimal or integer constant expression that overflows is a compile error, the same value in a local is not);
    /// without it, a value is written where it is used (a gate that wants a constant sees one).
    /// </summary>
    private static string? Compose(Shape shape, string[] combo, bool locals)
    {
        var text = new CallText(combo, locals);
        var receiver = shape.HasReceiver ? text.Take("a0", shape.ReceiverType(shape.Member.ContainingType), forceLocal: true) : null;
        var args = new List<string>();
        var outs = new List<string>();
        for (var i = shape.IsExtension ? 1 : 0; i < shape.Parameters.Length; i++)
        {
            var p = shape.Parameters[i];
            if (p.RefKind == RefKind.Out)
            {
                args.Add(Ident("out var o", i + 1));
                outs.Add(Ident("o", i + 1));
                continue;
            }

            var arg = text.Take(Ident("a", i + 1), p.Type, forceLocal: p.RefKind != RefKind.None);
            args.Add(p.RefKind switch { RefKind.Ref => "ref " + arg, RefKind.In => "in " + arg, _ => arg });
        }

        var expr = Expression(shape, receiver, args, text.Pre);
        return expr is null ? null : string.Join('\n', text.Pre) + "\u0002" + expr + "\u0002" + string.Join(',', outs);
    }

    /// <summary>The values of one call as they are written: in place, or (when <c>locals</c>) each in a local of its own.</summary>
    private sealed class CallText(string[] combo, bool locals)
    {
        private int _next;

        internal List<string> Pre { get; } = [];

        internal string Take(string name, ITypeSymbol type, bool forceLocal)
        {
            var value = combo[_next++];
            if (!locals && !forceLocal)
            {
                return value;
            }

            Pre.Add($"{(value is "null" ? BclMemberProbe.Show(type) : LocalType(type))} {name}v = {Nullify(value, type)};");
            return name + "v";
        }
    }

    private static string? Expression(Shape shape, string? receiver, List<string> args, List<string> pre)
    {
        var type = BclMemberProbe.Show(shape.Member.ContainingType);
        var target = receiver ?? type;
        var argText = string.Join(", ", args);
        switch (shape.Member)
        {
            case IMethodSymbol { MethodKind: MethodKind.Constructor }:
                return $"new {type}({argText})";
            case IMethodSymbol { MethodKind: MethodKind.Ordinary } m:
                var targs = m.IsGenericMethod ? "<" + string.Join(", ", m.TypeArguments.Select(BclMemberProbe.Show)) + ">" : "";
                if (shape.IsExtension)
                {
                    argText = args.Count == 0 ? receiver! : receiver + ", " + argText;
                    target = type;
                }

                return $"{target}.{BclMemberProbe.Escape(m.Name)}{targs}({argText})";
            case IMethodSymbol op:
                return OperatorExpression(op, args, pre);
            case IPropertySymbol { IsIndexer: true }:
                return $"{target}[{argText}]";
            case IPropertySymbol prop:
                return $"{target}.{BclMemberProbe.Escape(prop.Name)}";
            case IFieldSymbol field:
                return $"{target}.{BclMemberProbe.Escape(field.Name)}";
            default:
                return null;
        }
    }

    private static string Nullify(string value, ITypeSymbol type) => value is "null" && !type.IsValueType ? "null!" : value;

    private static readonly HashSet<string> SequenceInterfaces = new(["IEnumerable", "IReadOnlyList", "IReadOnlyCollection", "ICollection", "IList"], StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ImmutableConcretes = new(StringComparer.Ordinal)
    {
        ["IImmutableList"] = "ImmutableList",
        ["IImmutableDictionary"] = "ImmutableDictionary",
        ["IImmutableSet"] = "ImmutableHashSet",
        ["IImmutableStack"] = "ImmutableStack",
        ["IImmutableQueue"] = "ImmutableQueue",
    };

    private static string LocalType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } seq && SequenceInterfaces.Contains(seq.OriginalDefinition.Name) &&
            string.Equals(seq.OriginalDefinition.ContainingNamespace.ToDisplayString(), "System.Collections.Generic", StringComparison.Ordinal))
        {
            return $"global::System.Collections.Immutable.ImmutableArray<{BclMemberProbe.Show(seq.TypeArguments[0])}>";
        }

        if (type is INamedTypeSymbol imm && ImmutableConcretes.TryGetValue(imm.Name, out var concrete))
        {
            return $"global::System.Collections.Immutable.{concrete}<{string.Join(", ", imm.TypeArguments.Select(BclMemberProbe.Show))}>";
        }

        return BclMemberProbe.Show(type);
    }

    private static readonly Dictionary<string, string> BinaryOperators = new(StringComparer.Ordinal)
    {
        ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/", ["op_Modulus"] = "%",
        ["op_BitwiseAnd"] = "&", ["op_BitwiseOr"] = "|", ["op_ExclusiveOr"] = "^", ["op_LeftShift"] = "<<", ["op_RightShift"] = ">>",
        ["op_UnsignedRightShift"] = ">>>", ["op_Equality"] = "==", ["op_Inequality"] = "!=", ["op_LessThan"] = "<", ["op_GreaterThan"] = ">",
        ["op_LessThanOrEqual"] = "<=", ["op_GreaterThanOrEqual"] = ">=",
    };

    private static readonly Dictionary<string, string> UnaryOperators = new(StringComparer.Ordinal)
    {
        ["op_UnaryNegation"] = "-", ["op_UnaryPlus"] = "+", ["op_OnesComplement"] = "~", ["op_LogicalNot"] = "!",
    };

    /// <summary>An argument as the operator's operand: without the <c>ref</c> or <c>in</c> it was passed with.</summary>
    private static string Operand(string argument)
    {
        if (argument.StartsWith("ref ", StringComparison.Ordinal))
        {
            return argument[4..];
        }

        return argument.StartsWith("in ", StringComparison.Ordinal) ? argument[3..] : argument;
    }

    private static string OperatorExpression(IMethodSymbol op, List<string> arguments, List<string> pre)
    {
        var name = op.Name;
        var a = arguments.Select(Operand).ToList();
        var ret = BclMemberProbe.Show(op.ReturnType);
        if (name is "op_Implicit")
        {
            pre.Add($"{ret} conv = {a[0]};");
            return "conv";
        }

        if (name is "op_Explicit" or "op_CheckedExplicit")
        {
            return $"checked(({ret}){a[0]})";
        }

        if (name is "op_Increment" or "op_Decrement" or "op_CheckedIncrement" or "op_CheckedDecrement")
        {
            return $"checked({(name.EndsWith("Increment", StringComparison.Ordinal) ? "++" : "--")}{a[0]})";
        }

        var core = name.StartsWith("op_Checked", StringComparison.Ordinal) ? "op_" + name["op_Checked".Length..] : name;
        if (a.Count == 2 && BinaryOperators.TryGetValue(core, out var binary))
        {
            return $"checked({a[0]} {binary} {a[1]})";
        }

        return a.Count == 1 && UnaryOperators.TryGetValue(core, out var unary) ? $"checked({unary}{a[0]})" : $"default({ret})";
    }

    /// <summary>How a returned value is turned into one the test can run and pin: a span becomes its text or length, a query its count.</summary>
    private enum Wrap { None, SpanText, SpanLength, MemoryText, MemoryLength, Count, Void }

    private static (Wrap Wrap, string Main) Unwrapped(ITypeSymbol ret) => ret switch
    {
        { SpecialType: SpecialType.System_Void } => (Wrap.Void, "bool"),
        INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments.Length: 1 } => (Wrap.SpanLength, "int"),
        INamedTypeSymbol { Name: "ReadOnlyMemory", TypeArguments.Length: 1 } => (Wrap.MemoryLength, "int"),
        INamedTypeSymbol { Name: "IEnumerable" or "IOrderedEnumerable" } when ret.SpecialType != SpecialType.System_String => (Wrap.Count, "int"),
        _ => (Wrap.None, BclMemberProbe.Show(ret)),
    };

    private static string ResultTypeOf(ITypeSymbol ret, List<ITypeSymbol> outs, out Wrap wrap)
    {
        string main;
        (wrap, main) = Unwrapped(ret);
        if (outs.Count == 0)
        {
            return wrap == Wrap.Void ? "void" : main;
        }

        return "(" + string.Join(", ", new[] { main }.Concat(outs.Select(BclMemberProbe.Show))) + ")";
    }

    private static string Finish(string built, Wrap wrap)
    {
        var parts = built.Split('\u0002');
        var pre = parts[0];
        var expr = parts[1];
        var outs = parts[2].Length == 0 ? [] : parts[2].Split(',');
        var project = wrap switch
        {
            Wrap.SpanText or Wrap.MemoryText => $"({expr}).ToString()",
            Wrap.SpanLength or Wrap.MemoryLength => $"({expr}).Length",
            Wrap.Count => $"global::System.Linq.Enumerable.Count({expr})",
            _ => expr,
        };
        if (outs.Length == 0)
        {
            return wrap == Wrap.Void ? $"{pre}\n{expr};" : $"{pre}\nreturn {project};";
        }

        var head = wrap == Wrap.Void ? $"{expr};\nvar res = true;" : $"var res = {project};";
        return $"{pre}\n{head}\nreturn (res, {string.Join(", ", outs)});";
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The values of a type

    internal sealed record ValueContext(Compilation Compilation, bool Heavy, INamedTypeSymbol Declared, List<string> FallbackTypes, string? ParameterName = null, string? Owner = null);

    private static List<string> Numbers(string type, IEnumerable<string> raw) => raw.Select(v => $"(({type})({v}))").ToList();

    /// <summary>The values of a primitive type. The wide integers are left out of a heavy entry's calls where they are too big to run (<see cref="Capped"/>).</summary>
    private static readonly Dictionary<SpecialType, string[]> Primitives = new()
    {
        [SpecialType.System_Int32] = ["int.MinValue", "-2147483647", "-1", "0", "1", "1073741824", "2147483646", "int.MaxValue"],
        [SpecialType.System_Int64] = ["long.MinValue", "-9223372036854775807L", "-1L", "0L", "1L", "2147483648L", "4294967296L", "4611686018427387904L", "9223372036854775806L", "long.MaxValue"],
        [SpecialType.System_Int16] = [.. Numbers("short", ["-32768", "-32767", "-1", "0", "1", "32766", "32767"])],
        [SpecialType.System_SByte] = [.. Numbers("sbyte", ["-128", "-127", "-1", "0", "1", "126", "127"])],
        [SpecialType.System_Byte] = [.. Numbers("byte", ["0", "1", "2", "127", "128", "254", "255"])],
        [SpecialType.System_UInt16] = [.. Numbers("ushort", ["0", "1", "2", "32767", "32768", "65534", "65535"])],
        [SpecialType.System_UInt32] = ["0u", "1u", "2u", "1073741824u", "2147483648u", "4294967294u", "uint.MaxValue"],
        [SpecialType.System_UInt64] = ["0ul", "1ul", "2ul", "2147483648ul", "4294967296ul", "9223372036854775808ul", "18446744073709551614ul", "ulong.MaxValue"],
        [SpecialType.System_IntPtr] = ["nint.MinValue", "(nint)(-1)", "(nint)0", "(nint)1", "nint.MaxValue"],
        [SpecialType.System_UIntPtr] = ["(nuint)0", "(nuint)1", "nuint.MaxValue"],
        [SpecialType.System_Boolean] = ["true", "false"],
        [SpecialType.System_Char] = ["'\\0'", "'a'", "' '", "'\\uD800'", "'\\uDC00'", "'\\u212A'", "char.MaxValue"],
        [SpecialType.System_Double] = ["double.NaN", "double.PositiveInfinity", "double.NegativeInfinity", "double.NegativeZero", "0.0", "1.0", "-1.0", "0.5", "-2.5", "double.MaxValue", "double.MinValue", "double.Epsilon", "-double.Epsilon", "2.2250738585072014E-308", "4503599627370496.5", "2147483648.0", "4294967296.0", "9007199254740992.0", "9223372036854775808.0", "18446744073709551616.0"],
        [SpecialType.System_Single] = ["float.NaN", "float.PositiveInfinity", "float.NegativeInfinity", "float.NegativeZero", "0.0f", "1.0f", "-1.0f", "0.5f", "-2.5f", "float.MaxValue", "float.MinValue", "float.Epsilon", "-float.Epsilon", "1.17549435E-38f", "16777216.0f", "2147483648.0f", "4294967296.0f", "9007199254740992.0f", "9223372036854775808.0f", "18446744073709551616.0f"],
        [SpecialType.System_Decimal] = ["decimal.MinValue", "decimal.MaxValue", "-1m", "0m", "1m", "0.5m", "-2.5m", "79228162514264337593543950334m", "0.0000000000000000000000000001m", "1.0m", "1234567890123456789012345678m", "1.234567890123456789012345678m", "-9.999999999999999999999999999m"],
    };

    /// <summary>The values that need more memory than a test has when an entry allocates by its argument (<see cref="BclThrow.Heavy"/>).</summary>
    private static readonly HashSet<string> Capped = new(
        ["int.MaxValue", "2147483646", "1073741824", "long.MaxValue", "9223372036854775806L", "4611686018427387904L", "4294967296L", "2147483648L", "uint.MaxValue", "4294967294u", "2147483648u", "1073741824u", "ulong.MaxValue", "18446744073709551614ul", "9223372036854775808ul", "4294967296ul", "2147483648ul"],
        StringComparer.Ordinal);

    private const string Globalization = "global::System.Globalization.";
    private const string Immutable = "global::System.Collections.Immutable.";

    private static readonly string[] DateTimeStyles =
    [
        Globalization + "DateTimeStyles.None", Globalization + "DateTimeStyles.AdjustToUniversal | " + Globalization + "DateTimeStyles.AssumeUniversal",
        Globalization + "DateTimeStyles.NoCurrentDateDefault | " + Globalization + "DateTimeStyles.AdjustToUniversal | " + Globalization + "DateTimeStyles.AssumeUniversal",
    ];

    /// <summary>The values of an enum that the plain names-and-default rule would get wrong (a flags enum needs combinations that parse).</summary>
    private static readonly Dictionary<string, string[]> SpecialEnums = new(StringComparer.Ordinal)
    {
        ["global::System.Globalization.NumberStyles"] = [Globalization + "NumberStyles.Integer", Globalization + "NumberStyles.Number", Globalization + "NumberStyles.Float"],
        ["global::System.Globalization.DateTimeStyles"] = DateTimeStyles,
        ["global::System.Globalization.TimeSpanStyles"] = [Globalization + "TimeSpanStyles.None"],
        ["global::System.StringComparison"] = ["global::System.StringComparison.Ordinal"],
        ["global::System.Text.RegularExpressions.RegexOptions"] =
            ["global::System.Text.RegularExpressions.RegexOptions.None", "global::System.Text.RegularExpressions.RegexOptions.IgnoreCase", "(global::System.Text.RegularExpressions.RegexOptions)(-1)"],
    };

    /// <summary>Types with a fixed list of values, by their display name.</summary>
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        ["System.Half"] = ["global::System.Half.NaN", "global::System.Half.PositiveInfinity", "global::System.Half.NegativeInfinity", "global::System.Half.NegativeZero", "global::System.Half.Zero", "global::System.Half.One", "global::System.Half.MaxValue", "global::System.Half.MinValue", "global::System.Half.Epsilon", "(global::System.Half)2.5"],
        ["System.Int128"] = ["global::System.Int128.MinValue", "(global::System.Int128)long.MinValue", "(global::System.Int128)(-1)", "(global::System.Int128)0", "(global::System.Int128)1", "(global::System.Int128)long.MaxValue", "global::System.Int128.MaxValue"],
        ["System.UInt128"] = ["(global::System.UInt128)0", "(global::System.UInt128)1", "(global::System.UInt128)ulong.MaxValue", "global::System.UInt128.MaxValue"],
        ["System.Guid"] = ["global::System.Guid.Empty", "default(global::System.Guid)", "new global::System.Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)"],
        ["System.DateOnly"] = ["global::System.DateOnly.MinValue", "global::System.DateOnly.MaxValue", "default(global::System.DateOnly)", "new global::System.DateOnly(2020, 2, 29)", "new global::System.DateOnly(1, 1, 1)"],
        ["System.TimeOnly"] = ["global::System.TimeOnly.MinValue", "global::System.TimeOnly.MaxValue", "new global::System.TimeOnly(12, 30, 15)", "new global::System.TimeOnly(1L)"],
        ["System.DateTime"] = ["global::System.DateTime.MinValue", "global::System.DateTime.MaxValue", "global::System.DateTime.UnixEpoch", "new global::System.DateTime(2020, 2, 29)", "new global::System.DateTime(637134336000000001L)", "new global::System.DateTime(2020, 2, 29, 1, 2, 3, global::System.DateTimeKind.Utc)", "new global::System.DateTime(2020, 2, 29, 1, 2, 3, global::System.DateTimeKind.Local)", "new global::System.DateTime(2020, 2, 29, 1, 2, 3, global::System.DateTimeKind.Unspecified)"],
        ["System.DateTimeOffset"] = ["global::System.DateTimeOffset.MinValue", "global::System.DateTimeOffset.MaxValue", "global::System.DateTimeOffset.UnixEpoch", "new global::System.DateTimeOffset(2020, 2, 29, 1, 2, 3, global::System.TimeSpan.FromHours(5))"],
        ["System.TimeSpan"] = ["global::System.TimeSpan.MinValue", "global::System.TimeSpan.MaxValue", "global::System.TimeSpan.Zero", "new global::System.TimeSpan(1L)", "new global::System.TimeSpan(-1L)", "new global::System.TimeSpan(36000000000L)"],
        ["System.Index"] = ["global::System.Index.Start", "global::System.Index.End", "default(global::System.Index)", "new global::System.Index(5)", "^1", "^2", "global::System.Index.FromEnd(int.MaxValue)", "global::System.Index.FromStart(int.MaxValue)"],
        ["System.Range"] = ["global::System.Range.All", "default(global::System.Range)", "(1..^1)", "(^2..)", "(..int.MaxValue)", "(0..0)", "(^1..^1)", "(2..1)"],
        ["System.IFormatProvider"] = [Globalization + "CultureInfo.InvariantCulture"],
        ["System.Text.RegularExpressions.Regex"] = ["new global::System.Text.RegularExpressions.Regex(\"a+\")"],
        ["System.Collections.Generic.IEqualityComparer<T>"] = ["null"],
        ["System.Collections.Generic.IComparer<T>"] = ["null"],
    };

    private static List<string>? Values(ITypeSymbol type, ValueContext ctx, int depth)
    {
        if (depth > 3)
        {
            return null;
        }

        var show = BclMemberProbe.Show(type);
        if (type.TypeKind == TypeKind.Enum)
        {
            return EnumValues(type, show);
        }

        if (Primitives.TryGetValue(type.SpecialType, out var primitive))
        {
            var values = ctx.Heavy ? primitive.Where(v => !Capped.Contains(v)).ToList() : [.. primitive];
            return type.SpecialType == SpecialType.System_Int32 && IsShiftCount(ctx) ? [.. values, .. ShiftCounts] : values;
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_String:
                return StringValues(ctx);
            case SpecialType.System_Object:
                return ObjectValues(ctx, depth);
        }

        if (type is IArrayTypeSymbol { ElementType: var element, Rank: 1 })
        {
            var items = Elements(element, ctx, depth);
            var e = BclMemberProbe.Show(element);
            return items is null ? null : ["null", $"new {e}[] {{ }}", $"new {e}[] {{ {items[0]} }}", $"new {e}[] {{ {string.Join(", ", items.Take(3))} }}"];
        }

        return type is INamedTypeSymbol named ? NamedValues(named, ctx, depth) : null;
    }

    private static readonly string[] ShiftCounts = ["7", "8", "9", "15", "16", "17", "31", "32", "33", "63", "64", "65"];

    /// <summary>A shift or rotate count: the widths of the integer types, and one either side of each, are the edges (a count is masked).</summary>
    private static bool IsShiftCount(ValueContext ctx) => ctx.ParameterName is "shiftAmount" || (ctx.ParameterName is "offset" or "rotateAmount" && ctx.Owner is "RotateLeft" or "RotateRight");

    private static List<string> EnumValues(ITypeSymbol type, string show)
    {
        if (SpecialEnums.TryGetValue(show, out var special))
        {
            return [.. special];
        }

        var names = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst).Select(f => f.Name).ToList();
        var values = new List<string> { $"default({show})" };
        if (names.Count > 0)
        {
            values.Add($"{show}.{names[0]}");
            if (names.Count > 1)
            {
                values.Add($"{show}.{names[^1]}");
            }
        }

        values.Add($"({show})(-1)");
        return values.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>A generic type with its type arguments, the context it is asked in, and how deep it is.</summary>
    private readonly record struct Generic(INamedTypeSymbol Type, ValueContext Ctx, int Depth)
    {
        internal string Show => BclMemberProbe.Show(Type);

        internal string Arg(int i) => BclMemberProbe.Show(Type.TypeArguments[i]);

        internal List<string>? Elems(int i) => Elements(Type.TypeArguments[i], Ctx, Depth);
    }

    private static readonly HashSet<string> ImmutableNames = new(
    [
        "System.Collections.Immutable.ImmutableArray<T>", "System.Collections.Immutable.ImmutableList<T>", "System.Collections.Immutable.IImmutableList<T>",
        "System.Collections.Immutable.ImmutableHashSet<T>", "System.Collections.Immutable.IImmutableSet<T>",
        "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>", "System.Collections.Immutable.IImmutableDictionary<TKey, TValue>",
        "System.Collections.Immutable.ImmutableStack<T>", "System.Collections.Immutable.IImmutableStack<T>",
        "System.Collections.Immutable.ImmutableQueue<T>", "System.Collections.Immutable.IImmutableQueue<T>",
        "System.Collections.Immutable.ImmutableSortedSet<T>", "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>",
    ], StringComparer.Ordinal);

    private static readonly HashSet<string> SequenceNames = new(
    [
        "System.Collections.Generic.IEnumerable<T>", "System.Collections.Generic.IReadOnlyList<T>", "System.Collections.Generic.IReadOnlyCollection<T>",
        "System.Collections.Generic.ICollection<T>", "System.Collections.Generic.IList<T>",
    ], StringComparer.Ordinal);

    private static List<string>? NamedValues(INamedTypeSymbol named, ValueContext ctx, int depth)
    {
        if (named.TypeKind == TypeKind.Delegate)
        {
            return Lambdas(named);
        }

        var name = named.OriginalDefinition.ToDisplayString();
        if (Known.TryGetValue(name, out var known))
        {
            return [.. known];
        }

        var g = new Generic(named, ctx, depth);
        if (named.OriginalDefinition.Name is "ValueTuple" && named.TypeArguments.Length is >= 1 and <= 7)
        {
            return TupleValues(g);
        }

        switch (name)
        {
            case "System.Nullable<T>":
                return NullableValues(g);
            case "System.Collections.Generic.KeyValuePair<TKey, TValue>":
                return PairValues(g);
            case "System.ReadOnlySpan<T>" or "System.ReadOnlyMemory<T>":
                return SpanValues(g, name);
        }

        if (ImmutableNames.Contains(name))
        {
            return ImmutableValues(g, name);
        }

        if (SequenceNames.Contains(name))
        {
            return SequenceValues(g, name);
        }

        if (named.TypeKind is not (TypeKind.Struct or TypeKind.Class or TypeKind.Interface))
        {
            return null;
        }

        ctx.FallbackTypes.Add(g.Show);
        return [$"default({g.Show})"];
    }

    private static List<string>? NullableValues(Generic g)
    {
        var inner = g.Elems(0);
        if (inner is null)
        {
            return null;
        }

        var v = new List<string> { $"default({g.Show})" };
        v.AddRange(inner.Take(4).Select(x => $"({g.Show})({x})"));
        return v;
    }

    private static List<string>? TupleValues(Generic g)
    {
        var lists = g.Type.TypeArguments.Select((_, i) => g.Elems(i)).ToList();
        if (lists.Exists(l => l is null))
        {
            return null;
        }

        return [$"default({g.Show})", $"new {g.Show}({string.Join(", ", lists.Select(l => l![0]))})", $"new {g.Show}({string.Join(", ", lists.Select(l => l![^1]))})",
            $"new {g.Show}({string.Join(", ", lists.Select((l, i) => l![i % 2 == 0 ? ^1 : 0]))})"];
    }

    private static List<string>? PairValues(Generic g)
    {
        var (k, v) = (g.Elems(0), g.Elems(1));
        return k is null || v is null ? null : [$"default({g.Show})", $"new {g.Show}({k[0]}, {v[0]})", $"new {g.Show}({k[^1]}, {v[^1]})"];
    }

    private static List<string>? SpanValues(Generic g, string name)
    {
        var items = g.Elems(0);
        if (items is null)
        {
            return null;
        }

        var span = !name.Contains("Memory", StringComparison.Ordinal);
        var conv = span ? "AsSpan" : "AsMemory";
        var list = new List<string>
        {
            $"default({g.Show})",
            $"{Immutable}ImmutableArray<{g.Arg(0)}>.Empty.{conv}()",
            $"{Immutable}ImmutableArray.Create<{g.Arg(0)}>({string.Join(", ", items.Take(3))}).{conv}()",
        };
        if (span)
        {
            list.Add($"new {g.Arg(0)}[] {{ }}");
            list.Add($"new {g.Arg(0)}[] {{ {string.Join(", ", items.Take(2))} }}");
        }

        if (g.Type.TypeArguments[0].SpecialType == SpecialType.System_Char)
        {
            list.Add($"\"abc\".{conv}()");
            list.Add($"\"\".{conv}()");
        }

        return list;
    }

    /// <summary>A single item as the argument of <c>Create</c>: a bare <c>null</c> would be read as the whole array.</summary>
    private static string Lone(Generic g, string item) => item is "null" ? $"({g.Arg(0)})null" : item;

    private static List<string>? ImmutableValues(Generic g, string name)
    {
        var items = g.Elems(0);
        var second = g.Type.TypeArguments.Length == 2 ? g.Elems(1) : null;
        if (items is null || (g.Type.TypeArguments.Length == 2 && second is null))
        {
            return null;
        }

        string C(string kind) => $"{Immutable}{kind}<{string.Join(", ", g.Type.TypeArguments.Select(BclMemberProbe.Show))}>";
        var first3 = string.Join(", ", items.Take(3));
        return name switch
        {
            "System.Collections.Immutable.ImmutableArray<T>" =>
                [$"default({g.Show})", $"{g.Show}.Empty", $"{Immutable}ImmutableArray.Create<{g.Arg(0)}>({Lone(g, items[0])})", $"{Immutable}ImmutableArray.Create<{g.Arg(0)}>({first3})"],
            "System.Collections.Immutable.ImmutableList<T>" or "System.Collections.Immutable.IImmutableList<T>" =>
                ["null", $"{C("ImmutableList")}.Empty", $"{Immutable}ImmutableList.Create<{g.Arg(0)}>({Lone(g, items[0])})", $"{Immutable}ImmutableList.Create<{g.Arg(0)}>({first3})"],
            "System.Collections.Immutable.ImmutableHashSet<T>" or "System.Collections.Immutable.IImmutableSet<T>" =>
                ["null", $"{C("ImmutableHashSet")}.Empty", $"{C("ImmutableHashSet")}.Empty.Add({items[0]})", $"{C("ImmutableHashSet")}.Empty.Add({items[0]}).Add({items[^1]})"],
            "System.Collections.Immutable.ImmutableStack<T>" or "System.Collections.Immutable.IImmutableStack<T>" =>
                [$"{C("ImmutableStack")}.Empty", $"{C("ImmutableStack")}.Empty.Push({items[0]})", $"{C("ImmutableStack")}.Empty.Push({items[0]}).Push({items[^1]})"],
            "System.Collections.Immutable.ImmutableQueue<T>" or "System.Collections.Immutable.IImmutableQueue<T>" =>
                [$"{C("ImmutableQueue")}.Empty", $"{C("ImmutableQueue")}.Empty.Enqueue({items[0]})", $"{C("ImmutableQueue")}.Empty.Enqueue({items[0]}).Enqueue({items[^1]})"],
            "System.Collections.Immutable.ImmutableSortedSet<T>" =>
                [$"{C("ImmutableSortedSet")}.Empty", $"{C("ImmutableSortedSet")}.Empty.Add({items[0]})", $"{C("ImmutableSortedSet")}.Empty.Add({items[0]}).Add({items[^1]})", $"{C("ImmutableSortedSet")}.Empty.Add({items[0]}).Add({items[items.Count / 2]}).Add({items[^1]})"],
            "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>" =>
                [$"{C("ImmutableSortedDictionary")}.Empty", $"{C("ImmutableSortedDictionary")}.Empty.Add({items[0]}, {second![0]})", $"{C("ImmutableSortedDictionary")}.Empty.Add({items[0]}, {second[0]}).Add({items[^1]}, {second[^1]})"],
            _ => ["null", $"{C("ImmutableDictionary")}.Empty", $"{C("ImmutableDictionary")}.Empty.Add({items[0]}, {second![0]})", $"{C("ImmutableDictionary")}.Empty.Add({items[0]}, {second[0]}).Add({items[^1]}, {second[^1]})"],
        };
    }

    private static List<string>? SequenceValues(Generic g, string name)
    {
        var declared = g.Ctx.Declared;
        var asDeclared = name is "System.Collections.Generic.IEnumerable<T>" &&
            (declared is { Name: "ImmutableHashSet", TypeArguments.Length: 1 } || (g.Ctx.Owner is "SetItems" && declared.Name is "ImmutableDictionary"));
        if (asDeclared)
        {
            return Values(declared, g.Ctx with { ParameterName = null }, g.Depth + 1);
        }

        var items = g.Elems(0);
        if (items is null)
        {
            return null;
        }

        var array = $"{Immutable}ImmutableArray<{g.Arg(0)}>";
        return ["null", $"default({array})", $"{array}.Empty", $"{Immutable}ImmutableArray.Create<{g.Arg(0)}>({Lone(g, items[0])})", $"{Immutable}ImmutableArray.Create<{g.Arg(0)}>({string.Join(", ", items.Take(3))})"];
    }

    private static List<string> StringValues(ValueContext ctx)
    {
        if (ctx.ParameterName is "pattern")
        {
            return ["\"a\"", "\"^a+$\"", "\"[0-9]{2}\"", "\"\""];
        }

        if (ctx.ParameterName is "format")
        {
            return ["\"d\"", "\"D\"", "\"N\"", "\"B\"", "\"O\"", "\"s\"", "\"yyyy-MM-dd\"", "\"HH:mm:ss\"", "\"F2\"", "\"G\"", "\"c\"", "\"g\"", "\"R\""];
        }

        return
        [
            "null", "\"\"", "\"a\"", "\"ab\"", "\"abc\"", "\"  A\\t\"", "\"\\uD83D\\uDE00x\"", "\"\\u212A\"", "\"0\"", "\"-1\"", "\"2147483647\"",
            "\"2147483648\"", "\"-2147483649\"", "\"1.5\"", "\"2020-02-29\"", "\"NaN\"", "\"\\uD800\"", "\"a\\uDC00b\"", "\"a\\0b\"",
        ];
    }

    private static List<string> ObjectValues(ValueContext ctx, int depth)
    {
        var values = new List<string> { "null", "(object)1", "(object)\"a\"" };
        if (depth == 0 && ctx.Declared.IsValueType && ctx.Declared.SpecialType == SpecialType.None && !ctx.Declared.IsGenericType)
        {
            var own = Values(ctx.Declared, ctx with { ParameterName = null }, 1);
            if (own is not null)
            {
                values.AddRange(own.Take(2).Select(v => $"(object)({v})"));
            }
        }

        return values;
    }

    private static List<string>? Elements(ITypeSymbol element, ValueContext ctx, int depth)
    {
        var all = Values(element, ctx with { ParameterName = null }, depth + 1);
        if (all is null || all.Count == 0)
        {
            return null;
        }

        // A few distinct values: the first, a middle one and the last.
        return all.Count <= 3 ? all : [all[0], all[all.Count / 2], all[^1]];
    }

    private static List<string>? Lambdas(INamedTypeSymbol del)
    {
        if (del.DelegateInvokeMethod is not { } invoke || invoke.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            return null;
        }

        var show = BclMemberProbe.Show(del);
        var ps = string.Join(", ", invoke.Parameters.Select(_ => "_"));
        if (invoke.ReturnsVoid)
        {
            return [$"({show})(static ({ps}) => {{ }})"];
        }

        var named = string.Join(", ", invoke.Parameters.Select((_, i) => Ident("p", i)));
        var first = invoke.Parameters.Length > 0 ? invoke.Parameters[0].Type : null;
        List<string> lambdas = invoke.ReturnType.SpecialType == SpecialType.System_Boolean
            ? [$"({show})(static ({ps}) => true)", $"({show})(static ({ps}) => false)"]
            : [$"({show})(static ({ps}) => default)"];

        // A lambda that reads its argument, so that the result is not a constant: the argument itself, or whether it is positive.
        if (first is not null && SymbolEqualityComparer.Default.Equals(first, invoke.ReturnType) && first.IsValueType)
        {
            lambdas.Add($"({show})(static ({named}) => p0)");
        }
        else if (first?.SpecialType == SpecialType.System_Int32 && invoke.ReturnType.SpecialType == SpecialType.System_Boolean)
        {
            lambdas.Add($"({show})(static ({named}) => p0 > 0)");
        }

        return lambdas;
    }
}
