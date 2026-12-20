using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    internal sealed record Plan(BclEntry Entry, int Candidate, IReadOnlyList<IReadOnlyList<string>> Domains, IReadOnlyList<Case> Cases)
    {
        /// <summary>Whether every value of every parameter's domain is in at least one call (what the cover guarantees).</summary>
        internal bool CoversEveryValue() => Domains.Select((d, p) => d.All(v => Cases.Any(c => c.Args[p] == v))).All(b => b);
    }

    private static readonly Lazy<CSharpCompilation> Reference = new(() => CSharpCompilation.Create("BclSweepRefs",
        references: BclMemberProbe.LoadReferences(), options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

    internal static CSharpCompilation ReferenceCompilation => Reference.Value;

    private static readonly Lazy<(IReadOnlyDictionary<string, Plan> Plans, IReadOnlyDictionary<string, string> Unplanned)> PlanMap = new(BuildPlans);

    /// <summary>The sweep of every modelled entry (<see cref="BclModel.Opaque"/> members are total and have no model to check).</summary>
    internal static IReadOnlyDictionary<string, Plan> Plans() => PlanMap.Value.Plans;

    /// <summary>The entries the sweep could not plan, with the reason.</summary>
    internal static IReadOnlyDictionary<string, string> Unplanned => PlanMap.Value.Unplanned;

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
        if (found.Length == 0 && entry.DocId.EndsWith(".#ctor", StringComparison.Ordinal) &&
            DocumentationCommentId.GetSymbolsForDeclarationId("T:" + entry.DocId[2..^6], comp) is [INamedTypeSymbol structType])
        {
            var shown = BclMemberProbe.Show(structType);
            var body = $"return new {shown}();";
            return new Plan(entry, candidate, [], [new Case(entry.DocId, $"new {shown}()", body, body, shown, [])]);
        }

        if (found.Length != 1)
        {
            why = $"{found.Length} symbols";
            return null;
        }

        var def = found[0];
        var typeDef = def.ContainingType;
        var declared = BclMemberProbe.Construct(typeDef, BclMemberProbe.ArgsFor(comp, BclMemberProbe.TotalArity(typeDef), candidate), comp);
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

        var parameters = member switch
        {
            IMethodSymbol m => m.Parameters,
            IPropertySymbol p => p.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };

        var isExtension = member is IMethodSymbol { IsExtensionMethod: true };
        var isOperator = member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion };
        var hasReceiver = (!member.IsStatic || isExtension) && !isOperator && member is not IMethodSymbol { MethodKind: MethodKind.Constructor };
        var heavy = entry.Throws.Any(t => t.Heavy is not null);
        var ctx = new ValueContext(comp, heavy, declared);

        // The slots: the receiver first, then each parameter that is passed in (an out parameter has no value to choose).
        var slots = new List<(string Name, string? ParameterName, ITypeSymbol Type)>();
        if (hasReceiver)
        {
            var receiver = isExtension ? parameters[0].Type : declared;
            if (declared.SpecialType == SpecialType.System_Enum)
            {
                receiver = comp.GetTypeByMetadataName("System.DayOfWeek")!;
            }

            slots.Add(("a0", null, receiver));
        }

        var skip = isExtension ? 1 : 0;
        for (var i = skip; i < parameters.Length; i++)
        {
            if (parameters[i].RefKind != RefKind.Out)
            {
                slots.Add(("a" + (i + 1), parameters[i].Name, parameters[i].Type));
            }
        }

        var domains = new List<IReadOnlyList<string>>();
        foreach (var (name, parameterName, type) in slots)
        {
            var values = Values(type, ctx with { ParameterName = parameterName, Owner = member.Name }, 0);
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
            if (member is IMethodSymbol { Name: "RotateLeft" or "RotateRight", IsStatic: true } rotate)
            {
                // The prover refuses a rotate of two constants (a JIT folding bug), so each value is a parameter pinned by a precondition.
                var ps = slots.Select((x, k) => (LocalType(x.Type), combo[k])).ToArray();
                var call = $"return {BclMemberProbe.Show(rotate.ContainingType)}.{rotate.Name}({string.Join(", ", ps.Select((_, k) => "p" + k))});";
                cases.Add(new Case(entry.DocId, $"{rotate.Name}({string.Join(", ", combo)})", call, call, BclMemberProbe.Show(rotate.ReturnType), combo, Params: ps));
                continue;
            }

            var rendered = Render(entry.DocId, member, parameters, combo, hasReceiver, isExtension, comp);
            if (rendered is null)
            {
                why = "unsupported member shape";
                return null;
            }

            cases.Add(rendered);
        }

        return new Plan(entry, candidate, domains, cases);
    }

    /// <summary>The whole cross product when small; else every value of every domain, and the corners, in a fixed order.</summary>
    internal static List<string[]> Combinations(IReadOnlyList<IReadOnlyList<string>> domains)
    {
        var result = new List<string[]>();
        if (domains.Count == 0)
        {
            result.Add([]);
            return result;
        }

        long product = 1;
        foreach (var d in domains)
        {
            product = Math.Min(product * d.Count, 1_000_000);
        }

        if (product <= FullProductLimit)
        {
            var index = new int[domains.Count];
            for (long n = 0; n < product; n++)
            {
                result.Add(index.Select((v, p) => domains[p][v]).ToArray());
                for (var p = domains.Count - 1; p >= 0; p--)
                {
                    if (++index[p] < domains[p].Count) break;
                    index[p] = 0;
                }
            }

            return result;
        }

        var longest = domains.Max(d => d.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string[] combo)
        {
            if (seen.Add(string.Join("\u0001", combo))) result.Add(combo);
        }

        Add(domains.Select(d => d[0]).ToArray());
        Add(domains.Select(d => d[^1]).ToArray());
        for (var i = 0; i < longest; i++)
        {
            Add(domains.Select((d, p) => d[(i + p * 2) % d.Count]).ToArray());
        }

        // Every value of every domain must be there, each next to the first value of the other domains too.
        for (var p = 0; p < domains.Count; p++)
        {
            foreach (var v in domains[p])
            {
                if (result.Any(c => c[p] == v)) continue;
                Add(domains.Select((d, q) => q == p ? v : d[0]).ToArray());
            }
        }

        return result;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Rendering a call

    private static Case? Render(string docId, ISymbol member, ImmutableArray<IParameterSymbol> parameters, string[] combo, bool hasReceiver, bool isExtension, Compilation comp)
    {
        var skip = isExtension ? 1 : 0;
        var outTypes = parameters.Where(p => p.RefKind == RefKind.Out).Select(p => p.Type).ToList();

        // inline: a value is written where it is used (a gate that wants a constant sees one). locals: each value is first assigned to a
        // local (a decimal or integer constant expression that overflows is a compile error, the same value in a local is not).
        string? Build(bool locals)
        {
            var pre = new List<string>();
            var slot = 0;
            string Take(string name, ITypeSymbol type, bool forceLocal)
            {
                var value = combo[slot++];
                if (!locals && !forceLocal)
                {
                    return value;
                }

                pre.Add($"{LocalType(type)} {name}v = {Nullify(value, type)};");
                return name + "v";
            }

            string? receiver = null;
            if (hasReceiver)
            {
                var recvType = isExtension ? parameters[0].Type : member.ContainingType;
                if (member.ContainingType.SpecialType == SpecialType.System_Enum)
                {
                    recvType = comp.GetTypeByMetadataName("System.DayOfWeek")!;
                }

                receiver = Take("a0", recvType, true);
            }

            var isOperator = member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion };
            var args = new List<string>();
            var outs = new List<string>();
            for (var i = skip; i < parameters.Length; i++)
            {
                var p = parameters[i];
                var name = "a" + (i + 1);
                if (p.RefKind == RefKind.Out)
                {
                    args.Add("out var o" + (i + 1));
                    outs.Add("o" + (i + 1));
                    continue;
                }

                var arg = Take(name, p.Type, p.RefKind != RefKind.None);
                args.Add(p.RefKind switch { RefKind.Ref => "ref " + arg, RefKind.In => "in " + arg, _ => arg });
            }

            var argText = string.Join(", ", args);
            var type = BclMemberProbe.Show(member.ContainingType);
            var target = receiver ?? type;
            string expr;
            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.Constructor }:
                    expr = $"new {type}({argText})";
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } m:
                {
                    var targs = m.IsGenericMethod ? "<" + string.Join(", ", m.TypeArguments.Select(BclMemberProbe.Show)) + ">" : "";
                    if (isExtension)
                    {
                        argText = args.Count == 0 ? receiver! : receiver + ", " + argText;
                        target = type;
                    }

                    expr = $"{target}.{BclMemberProbe.Escape(m.Name)}{targs}({argText})";
                    break;
                }

                case IMethodSymbol op:
                    expr = OperatorExpression(op, args, pre);
                    break;
                case IPropertySymbol { IsIndexer: true }:
                    expr = $"{target}[{argText}]";
                    break;
                case IPropertySymbol prop:
                    expr = $"{target}.{BclMemberProbe.Escape(prop.Name)}";
                    break;
                case IFieldSymbol field:
                    expr = $"{target}.{BclMemberProbe.Escape(field.Name)}";
                    break;
                default:
                    return null;
            }

            return string.Join("\n", pre) + "\u0002" + expr + "\u0002" + string.Join(",", outs);
        }

        var inline = Build(false);
        var withLocals = Build(true);
        if (inline is null || withLocals is null)
        {
            return null;
        }

        var ret = member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor } c => (ITypeSymbol)c.ContainingType,
            IMethodSymbol m => m.ReturnType,
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => comp.GetSpecialType(SpecialType.System_Object),
        };
        var resultType = ResultTypeOf(ret, outTypes, out var wrap);
        return new Case(docId, $"{member.Name}({string.Join(", ", combo)})", Finish(inline, wrap), Finish(withLocals, wrap), resultType, combo);
    }

    private static string Nullify(string value, ITypeSymbol type) => value == "null" && !type.IsValueType ? "null!" : value;

    private static string LocalType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } seq && seq.OriginalDefinition.ContainingNamespace.ToDisplayString() == "System.Collections.Generic" &&
            seq.OriginalDefinition.Name is "IEnumerable" or "IReadOnlyList" or "IReadOnlyCollection" or "ICollection" or "IList")
        {
            return $"global::System.Collections.Immutable.ImmutableArray<{BclMemberProbe.Show(seq.TypeArguments[0])}>";
        }

        if (type is INamedTypeSymbol { Name: "IImmutableList" or "IImmutableDictionary" or "IImmutableSet" or "IImmutableStack" or "IImmutableQueue" } imm)
        {
            var concrete = imm.Name switch
            {
                "IImmutableList" => "ImmutableList",
                "IImmutableDictionary" => "ImmutableDictionary",
                "IImmutableSet" => "ImmutableHashSet",
                "IImmutableStack" => "ImmutableStack",
                _ => "ImmutableQueue",
            };
            return $"global::System.Collections.Immutable.{concrete}<{string.Join(", ", imm.TypeArguments.Select(BclMemberProbe.Show))}>";
        }

        return BclMemberProbe.Show(type);
    }

    private static string OperatorExpression(IMethodSymbol op, List<string> a, List<string> pre)
    {
        var name = op.Name;
        a = a.Select(x => x.StartsWith("ref ", StringComparison.Ordinal) ? x[4..] : x.StartsWith("in ", StringComparison.Ordinal) ? x[3..] : x).ToList();
        var ret = BclMemberProbe.Show(op.ReturnType);
        if (name == "op_Implicit")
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
            _ => null,
        };
        string? unary = core switch
        {
            "op_UnaryNegation" => "-",
            "op_UnaryPlus" => "+",
            "op_OnesComplement" => "~",
            "op_LogicalNot" => "!",
            _ => null,
        };
        if (binary is not null && a.Count == 2)
        {
            return $"checked({a[0]} {binary} {a[1]})";
        }

        return unary is not null && a.Count == 1 ? $"checked({unary}{a[0]})" : $"default({ret})";
    }

    /// <summary>How a returned value is turned into one the test can run and pin: a span becomes its text or length, a query its count.</summary>
    private enum Wrap { None, SpanText, SpanLength, MemoryText, MemoryLength, Count, Void }

    private static string ResultTypeOf(ITypeSymbol ret, List<ITypeSymbol> outs, out Wrap wrap)
    {
        wrap = Wrap.None;
        string main;
        if (ret.SpecialType == SpecialType.System_Void)
        {
            wrap = Wrap.Void;
            main = "bool";
        }
        else if (ret is INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments.Length: 1 })
        {
            wrap = Wrap.SpanLength;
            main = "int";
        }
        else if (ret is INamedTypeSymbol { Name: "ReadOnlyMemory", TypeArguments.Length: 1 })
        {
            wrap = Wrap.MemoryLength;
            main = "int";
        }
        else if (ret is INamedTypeSymbol { Name: "IEnumerable" or "IOrderedEnumerable" } && ret.SpecialType != SpecialType.System_String)
        {
            wrap = Wrap.Count;
            main = "int";
        }
        else
        {
            main = BclMemberProbe.Show(ret);
        }

        return outs.Count == 0 ? (wrap == Wrap.Void ? "void" : main) : "(" + string.Join(", ", new[] { main }.Concat(outs.Select(BclMemberProbe.Show))) + ")";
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

    internal sealed record ValueContext(Compilation Compilation, bool Heavy, INamedTypeSymbol Declared, string? ParameterName = null, string? Owner = null);

    private static readonly string[] Int32Values = ["int.MinValue", "-2147483647", "-1", "0", "1", "2147483646", "int.MaxValue"];

    private static List<string> Numbers(string type, IEnumerable<string> raw) => raw.Select(v => $"(({type})({v}))").ToList();

    private static List<string>? Values(ITypeSymbol type, ValueContext ctx, int depth)
    {
        if (depth > 3)
        {
            return null;
        }

        var show = BclMemberProbe.Show(type);
        if (type.TypeKind == TypeKind.Enum && SpecialEnum(show) is { } special)
        {
            return special;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            var names = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst).Select(f => f.Name).ToList();
            var values = new List<string> { $"default({show})" };
            if (names.Count > 0)
            {
                values.Add($"{show}.{names[0]}");
                if (names.Count > 1) values.Add($"{show}.{names[^1]}");
            }

            values.Add($"({show})(-1)");
            return values.Distinct().ToList();
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_Int32:
                return Capped(Int32Values.ToList(), ctx);
            case SpecialType.System_Int64:
                return Capped(["long.MinValue", "-9223372036854775807L", "-1L", "0L", "1L", "9223372036854775806L", "long.MaxValue"], ctx);
            case SpecialType.System_Int16:
                return Numbers("short", ["-32768", "-32767", "-1", "0", "1", "32766", "32767"]);
            case SpecialType.System_SByte:
                return Numbers("sbyte", ["-128", "-127", "-1", "0", "1", "126", "127"]);
            case SpecialType.System_Byte:
                return Numbers("byte", ["0", "1", "2", "254", "255"]);
            case SpecialType.System_UInt16:
                return Numbers("ushort", ["0", "1", "2", "65534", "65535"]);
            case SpecialType.System_UInt32:
                return Capped(["0u", "1u", "2u", "4294967294u", "uint.MaxValue"], ctx);
            case SpecialType.System_UInt64:
                return Capped(["0ul", "1ul", "2ul", "18446744073709551614ul", "ulong.MaxValue"], ctx);
            case SpecialType.System_IntPtr:
                return ["nint.MinValue", "(nint)(-1)", "(nint)0", "(nint)1", "nint.MaxValue"];
            case SpecialType.System_UIntPtr:
                return ["(nuint)0", "(nuint)1", "nuint.MaxValue"];
            case SpecialType.System_Boolean:
                return ["true", "false"];
            case SpecialType.System_Char:
                return ["'\\0'", "'a'", "' '", "'\\uD800'", "'\\u212A'", "char.MaxValue"];
            case SpecialType.System_Double:
                return ["double.NaN", "double.PositiveInfinity", "double.NegativeInfinity", "double.NegativeZero", "0.0", "1.0", "-1.0", "0.5", "-2.5", "double.MaxValue", "double.MinValue", "double.Epsilon", "4503599627370496.5", "2147483648.0"];
            case SpecialType.System_Single:
                return ["float.NaN", "float.PositiveInfinity", "float.NegativeInfinity", "float.NegativeZero", "0.0f", "1.0f", "-1.0f", "0.5f", "-2.5f", "float.MaxValue", "float.MinValue", "float.Epsilon", "2147483648.0f"];
            case SpecialType.System_Decimal:
                return ["decimal.MinValue", "decimal.MaxValue", "-1m", "0m", "1m", "0.5m", "-2.5m", "79228162514264337593543950334m", "0.0000000000000000000000000001m", "1.0m"];
            case SpecialType.System_String:
                return StringValues(ctx);
            case SpecialType.System_Object:
                return ObjectValues(ctx, depth);
        }

        if (type is IArrayTypeSymbol { ElementType: var element, Rank: 1 })
        {
            var items = Elements(element, ctx, depth);
            if (items is null) return null;
            var e = BclMemberProbe.Show(element);
            return [$"new {e}[] {{ }}", $"new {e}[] {{ {items[0]} }}", $"new {e}[] {{ {string.Join(", ", items.Take(3))} }}"];
        }

        if (type is not INamedTypeSymbol named)
        {
            return null;
        }

        var name = named.OriginalDefinition.ToDisplayString();
        var args = named.TypeArguments;
        string Arg(int i) => BclMemberProbe.Show(args[i]);
        List<string>? Elems(int i) => Elements(args[i], ctx, depth);

        if (named.TypeKind == TypeKind.Delegate)
        {
            return Lambdas(named);
        }

        switch (name)
        {
            case "System.Half":
                return ["global::System.Half.NaN", "global::System.Half.PositiveInfinity", "global::System.Half.NegativeInfinity", "global::System.Half.NegativeZero", "global::System.Half.Zero", "global::System.Half.One", "global::System.Half.MaxValue", "global::System.Half.MinValue", "global::System.Half.Epsilon", "(global::System.Half)2.5"];
            case "System.Int128":
                return ["global::System.Int128.MinValue", "(global::System.Int128)long.MinValue", "(global::System.Int128)(-1)", "(global::System.Int128)0", "(global::System.Int128)1", "(global::System.Int128)long.MaxValue", "global::System.Int128.MaxValue"];
            case "System.UInt128":
                return ["(global::System.UInt128)0", "(global::System.UInt128)1", "(global::System.UInt128)ulong.MaxValue", "global::System.UInt128.MaxValue"];
            case "System.Guid":
                return ["global::System.Guid.Empty", "default(global::System.Guid)", "new global::System.Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)"];
            case "System.DateOnly":
                return ["global::System.DateOnly.MinValue", "global::System.DateOnly.MaxValue", "default(global::System.DateOnly)", "new global::System.DateOnly(2020, 2, 29)", "new global::System.DateOnly(1, 1, 1)"];
            case "System.TimeOnly":
                return ["global::System.TimeOnly.MinValue", "global::System.TimeOnly.MaxValue", "new global::System.TimeOnly(12, 30, 15)", "new global::System.TimeOnly(1L)"];
            case "System.DateTime":
                return ["global::System.DateTime.MinValue", "global::System.DateTime.MaxValue", "global::System.DateTime.UnixEpoch", "new global::System.DateTime(2020, 2, 29)", "new global::System.DateTime(637134336000000001L)"];
            case "System.DateTimeOffset":
                return ["global::System.DateTimeOffset.MinValue", "global::System.DateTimeOffset.MaxValue", "global::System.DateTimeOffset.UnixEpoch", "new global::System.DateTimeOffset(2020, 2, 29, 1, 2, 3, global::System.TimeSpan.FromHours(5))"];
            case "System.TimeSpan":
                return ["global::System.TimeSpan.MinValue", "global::System.TimeSpan.MaxValue", "global::System.TimeSpan.Zero", "new global::System.TimeSpan(1L)", "new global::System.TimeSpan(-1L)", "new global::System.TimeSpan(36000000000L)"];
            case "System.Index":
                return ["global::System.Index.Start", "global::System.Index.End", "default(global::System.Index)", "new global::System.Index(5)", "^1", "^2", "global::System.Index.FromEnd(int.MaxValue)", "global::System.Index.FromStart(int.MaxValue)"];
            case "System.Range":
                return ["global::System.Range.All", "default(global::System.Range)", "(1..^1)", "(^2..)", "(..int.MaxValue)", "(0..0)", "(^1..^1)", "(2..1)"];
            case "System.Nullable<T>":
            {
                var inner = Elems(0);
                if (inner is null) return null;
                var v = new List<string> { $"default({show})" };
                v.AddRange(inner.Take(4).Select(x => $"({show})({x})"));
                return v;
            }

            case "System.ValueTuple<T1>":
            case "System.ValueTuple<T1, T2>":
            case "System.ValueTuple<T1, T2, T3>":
            case "System.ValueTuple<T1, T2, T3, T4>":
            case "System.ValueTuple<T1, T2, T3, T4, T5>":
            case "System.ValueTuple<T1, T2, T3, T4, T5, T6>":
            case "System.ValueTuple<T1, T2, T3, T4, T5, T6, T7>":
            {
                var lists = args.Select((_, i) => Elems(i)).ToList();
                if (lists.Any(l => l is null)) return null;
                return [$"default({show})", $"new {show}({string.Join(", ", lists.Select(l => l![0]))})", $"new {show}({string.Join(", ", lists.Select(l => l![^1]))})"];
            }

            case "System.Collections.Generic.KeyValuePair<TKey, TValue>":
            {
                var k = Elems(0);
                var v = Elems(1);
                if (k is null || v is null) return null;
                return [$"default({show})", $"new {show}({k[0]}, {v[0]})", $"new {show}({k[^1]}, {v[^1]})"];
            }

            case "System.ReadOnlySpan<T>":
            case "System.ReadOnlyMemory<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                var conv = name.Contains("Memory", StringComparison.Ordinal) ? "AsMemory" : "AsSpan";
                var list = new List<string>
                {
                    $"default({show})",
                    $"global::System.Collections.Immutable.ImmutableArray<{Arg(0)}>.Empty.{conv}()",
                    $"global::System.Collections.Immutable.ImmutableArray.Create<{Arg(0)}>({string.Join(", ", items.Take(3))}).{conv}()",
                };
                if (conv == "AsSpan")
                {
                    list.Add($"new {Arg(0)}[] {{ }}");
                    list.Add($"new {Arg(0)}[] {{ {string.Join(", ", items.Take(2))} }}");
                }

                if (args[0].SpecialType == SpecialType.System_Char)
                {
                    list.Add($"\"abc\".{conv}()");
                    list.Add($"\"\".{conv}()");
                }

                return list;
            }

            case "System.Collections.Immutable.ImmutableArray<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                return [$"default({show})", $"{show}.Empty", $"global::System.Collections.Immutable.ImmutableArray.Create<{Arg(0)}>({items[0]})",
                    $"global::System.Collections.Immutable.ImmutableArray.Create<{Arg(0)}>({string.Join(", ", items.Take(3))})"];
            }

            case "System.Collections.Immutable.ImmutableList<T>":
            case "System.Collections.Immutable.IImmutableList<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                return ["null", $"global::System.Collections.Immutable.ImmutableList<{Arg(0)}>.Empty",
                    $"global::System.Collections.Immutable.ImmutableList.Create<{Arg(0)}>({items[0]})",
                    $"global::System.Collections.Immutable.ImmutableList.Create<{Arg(0)}>({string.Join(", ", items.Take(3))})"];
            }

            case "System.Collections.Immutable.ImmutableHashSet<T>":
            case "System.Collections.Immutable.IImmutableSet<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                var set = $"global::System.Collections.Immutable.ImmutableHashSet<{Arg(0)}>";
                return ["null", $"{set}.Empty", $"{set}.Empty.Add({items[0]})", $"{set}.Empty.Add({items[0]}).Add({items[^1]})"];
            }

            case "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>":
            case "System.Collections.Immutable.IImmutableDictionary<TKey, TValue>":
            {
                var k = Elems(0);
                var v = Elems(1);
                if (k is null || v is null) return null;
                var dict = $"global::System.Collections.Immutable.ImmutableDictionary<{Arg(0)}, {Arg(1)}>";
                return ["null", $"{dict}.Empty", $"{dict}.Empty.Add({k[0]}, {v[0]})", $"{dict}.Empty.Add({k[0]}, {v[0]}).Add({k[^1]}, {v[^1]})"];
            }

            case "System.Collections.Immutable.ImmutableStack<T>":
            case "System.Collections.Immutable.IImmutableStack<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                var s = $"global::System.Collections.Immutable.ImmutableStack<{Arg(0)}>";
                return [$"{s}.Empty", $"{s}.Empty.Push({items[0]})", $"{s}.Empty.Push({items[0]}).Push({items[^1]})"];
            }

            case "System.Collections.Immutable.ImmutableQueue<T>":
            case "System.Collections.Immutable.IImmutableQueue<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                var s = $"global::System.Collections.Immutable.ImmutableQueue<{Arg(0)}>";
                return [$"{s}.Empty", $"{s}.Empty.Enqueue({items[0]})", $"{s}.Empty.Enqueue({items[0]}).Enqueue({items[^1]})"];
            }

            case "System.Collections.Generic.IEnumerable<T>" when ctx.Declared.Name == "ImmutableHashSet" && ctx.Declared.TypeArguments.Length == 1:
                return Values(ctx.Declared, ctx with { ParameterName = null }, depth + 1);
            case "System.Collections.Generic.IEnumerable<T>" when ctx.Owner is "SetItems" && ctx.Declared.Name == "ImmutableDictionary":
                return Values(ctx.Declared, ctx with { ParameterName = null }, depth + 1);
            case "System.Collections.Generic.IEnumerable<T>":
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
            case "System.Collections.Generic.ICollection<T>":
            case "System.Collections.Generic.IList<T>":
            {
                var items = Elems(0);
                if (items is null) return null;
                return [$"default(global::System.Collections.Immutable.ImmutableArray<{Arg(0)}>)", $"global::System.Collections.Immutable.ImmutableArray<{Arg(0)}>.Empty",
                    $"global::System.Collections.Immutable.ImmutableArray.Create<{Arg(0)}>({items[0]})",
                    $"global::System.Collections.Immutable.ImmutableArray.Create<{Arg(0)}>({string.Join(", ", items.Take(3))})"];
            }

            case "System.IFormatProvider":
                return ["global::System.Globalization.CultureInfo.InvariantCulture"];
            case "System.Globalization.NumberStyles":
                return ["global::System.Globalization.NumberStyles.Integer", "global::System.Globalization.NumberStyles.Number", "global::System.Globalization.NumberStyles.Float"];
            case "System.Globalization.DateTimeStyles":
                return ["global::System.Globalization.DateTimeStyles.None", "global::System.Globalization.DateTimeStyles.AdjustToUniversal | global::System.Globalization.DateTimeStyles.AssumeUniversal", "global::System.Globalization.DateTimeStyles.NoCurrentDateDefault | global::System.Globalization.DateTimeStyles.AdjustToUniversal | global::System.Globalization.DateTimeStyles.AssumeUniversal"];
            case "System.Globalization.TimeSpanStyles":
                return ["global::System.Globalization.TimeSpanStyles.None"];
            case "System.StringComparison":
                return ["global::System.StringComparison.Ordinal"];
            case "System.Text.RegularExpressions.RegexOptions":
                return ["global::System.Text.RegularExpressions.RegexOptions.None", "global::System.Text.RegularExpressions.RegexOptions.IgnoreCase", "(global::System.Text.RegularExpressions.RegexOptions)(-1)"];
            case "System.Text.RegularExpressions.Regex":
                return ["new global::System.Text.RegularExpressions.Regex(\"a+\")"];
            case "System.Collections.Generic.IEqualityComparer<T>":
            case "System.Collections.Generic.IComparer<T>":
                return ["null"];
        }

        if (named.TypeKind == TypeKind.Struct)
        {
            return [$"default({show})"];
        }

        return named.TypeKind is TypeKind.Class or TypeKind.Interface ? [$"default({show})"] : null;
    }

    private static List<string>? SpecialEnum(string show) => show switch
    {
        "global::System.IFormatProvider" => null,
        "global::System.Globalization.NumberStyles" => ["global::System.Globalization.NumberStyles.Integer", "global::System.Globalization.NumberStyles.Number", "global::System.Globalization.NumberStyles.Float"],
        "global::System.Globalization.DateTimeStyles" => ["global::System.Globalization.DateTimeStyles.None", "global::System.Globalization.DateTimeStyles.AdjustToUniversal | global::System.Globalization.DateTimeStyles.AssumeUniversal", "global::System.Globalization.DateTimeStyles.NoCurrentDateDefault | global::System.Globalization.DateTimeStyles.AdjustToUniversal | global::System.Globalization.DateTimeStyles.AssumeUniversal"],
        "global::System.Globalization.TimeSpanStyles" => ["global::System.Globalization.TimeSpanStyles.None"],
        "global::System.StringComparison" => ["global::System.StringComparison.Ordinal"],
        "global::System.Text.RegularExpressions.RegexOptions" => ["global::System.Text.RegularExpressions.RegexOptions.None", "global::System.Text.RegularExpressions.RegexOptions.IgnoreCase", "(global::System.Text.RegularExpressions.RegexOptions)(-1)"],
        _ => null,
    };

    private static List<string> Capped(List<string> values, ValueContext ctx) =>
        ctx.Heavy
            ? values.Where(v => v is not ("int.MaxValue" or "2147483646" or "long.MaxValue" or "9223372036854775806L" or "uint.MaxValue" or "4294967294u" or "ulong.MaxValue" or "18446744073709551614ul")).ToList()
            : values;

    private static List<string> StringValues(ValueContext ctx)
    {
        if (ctx.ParameterName == "pattern")
        {
            return ["\"a\"", "\"^a+$\"", "\"[0-9]{2}\"", "\"\""];
        }

        if (ctx.ParameterName == "format")
        {
            return ["\"d\"", "\"D\"", "\"N\"", "\"B\"", "\"O\"", "\"s\"", "\"yyyy-MM-dd\"", "\"HH:mm:ss\"", "\"F2\"", "\"G\"", "\"c\"", "\"g\"", "\"R\""];
        }

        return
        [
            "null", "\"\"", "\"a\"", "\"ab\"", "\"abc\"", "\"  A\\t\"", "\"\\uD83D\\uDE00x\"", "\"\\u212A\"", "\"0\"", "\"-1\"", "\"2147483647\"",
            "\"2147483648\"", "\"-2147483649\"", "\"1.5\"", "\"2020-02-29\"", "\"NaN\"",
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

        return invoke.ReturnType.SpecialType == SpecialType.System_Boolean
            ? [$"({show})(static ({ps}) => true)", $"({show})(static ({ps}) => false)"]
            : [$"({show})(static ({ps}) => default)"];
    }
}
