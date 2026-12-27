using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>Whether what a part holds can change once it is stored, at any depth.</summary>
internal static partial class RuledShape
{
    private static void AddContentReasons(Compilation compilation, INamedTypeSymbol type, RuleReads reads, List<ShapeReason> reasons)
    {
        // The generated `Value` of an alias is not there in a generator's view, so what it holds is judged by its type.
        var alias = StorageAnalysis.TryGetConstrainedUnderlying(type, out var underlying, out _);
        if (alias && WhyContentCanChange(compilation, underlying!, NewTypeSet(), openArguments: true) is { } held)
        {
            reasons.Add(ContentReason("Value", underlying!, held, refuses: false));
        }

        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            if (cur.GetMembers().OfType<IEventSymbol>().FirstOrDefault(e => !e.IsStatic) is { } raised)
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.Event,
                    $"subscribing to the event `{raised.Name}` changes the value: remove it", Refuses: reads.Names(raised)));
            }

            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst && !(alias && IsAliasValue(f.AssociatedSymbol ?? f))))
            {
                var member = field.AssociatedSymbol ?? field;
                if (field.RefKind != RefKind.None)
                {
                    reasons.Add(new ShapeReason(ShapeReasonKind.RefField,
                        $"`{member.Name}` is a `ref` field, a window on a variable that can change: store the value itself",
                        Refuses: reads.Names(member)));
                }
                else if (WhyContentCanChange(compilation, field.Type, NewTypeSet(), openArguments: true) is { } why)
                {
                    reasons.Add(ContentReason(member.Name, field.Type, why, reads.Names(member)));
                }
            }
        }
    }

    internal static bool IsAliasValue(ISymbol member) => string.Equals(member.Name, "Value", StringComparison.Ordinal);

    private static ShapeReason ContentReason(string name, ITypeSymbol type, string why, bool refuses) =>
        new ShapeReason(ShapeReasonKind.ContentCanChange, $"`{name}` can change after the check: {Told(type, why)}", refuses);

    private const string PastTheWalk = "past the walk";

    /// <summary>A walk that gave up names the type it started from, not the one it happened to be at.</summary>
    private static string Told(ITypeSymbol start, string why) => !string.Equals(why, PastTheWalk, StringComparison.Ordinal)
        ? why
        : $"`{start.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}` holds more than can be read through (more than " +
            "256 types, or a type written with more than 64, as one that holds an ever larger type of itself is): hold less in it";

    private static void AddArgumentReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            foreach (var argument in cur.TypeArguments)
            {
                if (WhyContentCanChange(compilation, argument, NewTypeSet(), openArguments: false) is { } why)
                {
                    reasons.Add(new ShapeReason(ShapeReasonKind.TypeArgumentCanChange,
                        $"a type argument can change after the check: {Told(argument, why)}", Refuses: false));
                }
            }
        }
    }

    private static HashSet<ITypeSymbol> NewTypeSet() => [with(SymbolEqualityComparer.Default)];

    /// <summary>Whether a value of <paramref name="type"/> never changes, whatever its type arguments hold, as a library records.</summary>
    internal static bool NeverChanges(Compilation compilation, ITypeSymbol type) =>
        WhyContentCanChange(compilation, type, NewTypeSet(), openArguments: true) is null;

    /// <summary>
    /// Why a value of <paramref name="type"/> may change after it is stored, or null when it cannot. With
    /// <paramref name="openArguments"/>, a type parameter is taken as fixed: whoever gives the argument judges it.
    /// </summary>
    private static string? WhyContentCanChange(Compilation compilation, ITypeSymbol type, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        var shown = $"`{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}`";
        if (type is ITypeParameterSymbol)
        {
            return openArguments ? null : $"{shown} is a type parameter, which may be anything: use a type that cannot change";
        }

        if (WhyListed(type, shown) is { } listed)
        {
            return listed;
        }

        if (IsPlainValue(type))
        {
            return null;
        }

        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, SpecialType: SpecialType.None } named)
        {
            return $"{shown} may be any implementation or object, a mutable one too: use an immutable type, such as `ImmutableArray<T>`";
        }

        return WhyNextOfTheWalk(compilation, named, shown, visited, openArguments);
    }

    /// <summary>Each type is read once, and the walk over types has an end.</summary>
    private static string? WhyNextOfTheWalk(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        if (IsPastTheWalk(type, visited))
        {
            return PastTheWalk;
        }

        return visited.Add(type) ? WhyNamedCanChange(compilation, type, shown, visited, openArguments) : null;
    }

    private const int MaxTypesWalked = 256;

    private const int MaxTypeSize = 64;

    /// <summary>
    /// Where a walk over the types a value holds gives up, and takes the strict answer. A type such as
    /// <c>Nest&lt;T&gt; { Nest&lt;Box&lt;T&gt;&gt; Next }</c> has no end of types, each larger than the one before.
    /// </summary>
    internal static bool IsPastTheWalk(ITypeSymbol type, HashSet<ITypeSymbol> visited) =>
        visited.Count >= MaxTypesWalked || SizeUpTo(type, MaxTypeSize + 1) > MaxTypeSize;

    /// <summary>How far the sizes of two types are counted to compare them.</summary>
    private const int ComparedSize = 4 * MaxTypesWalked;

    /// <summary>
    /// How many sizes of one definition a type must be larger than, on its path, to be taken as growing. A type that grows
    /// gets a new one each time it comes round; one wide argument below a small type gives a single one.
    /// </summary>
    private const int LargerInARow = 16;

    /// <summary>What a walk's count holds once it has refused a type: from then on one smaller type above is enough.</summary>
    private const int FoundGrowth = int.MaxValue;

    /// <summary>
    /// Whether a walk that follows <paramref name="type"/> below the types of <paramref name="ancestors"/> is to stop,
    /// because the type grows as it nests: they hold <see cref="LargerInARow"/> smaller sizes of its definition, and it is
    /// written with more than <see cref="MaxTypeSize"/> types, or is one more such type than <see cref="MaxTypesWalked"/>
    /// (<paramref name="larger"/> counts them). A type written with <see cref="ComparedSize"/> types needs only one smaller
    /// type above it, since sizes are compared no further. Only the types that hold it may be given, not others the walk has
    /// read. Those sizes only say when to look: a walk stops only where <see cref="CanGrow"/> says so too, so a finite
    /// type is followed however deep or large it is. Below a type that can grow the walk will be refused whatever it
    /// meets, so it stops at the sizes alone, and does not first read every part of a large finite type there.
    /// </summary>
    internal static bool GrowsPastTheWalk(ITypeSymbol type, IEnumerable<ITypeSymbol> ancestors, ref int larger)
    {
        var size = SizeUpTo(type, ComparedSize);
        var smaller = new HashSet<int>();
        foreach (var above in ancestors.Where(a => SymbolEqualityComparer.Default.Equals(a.OriginalDefinition, type.OriginalDefinition)))
        {
            var sizeAbove = SizeUpTo(above, size);
            if (size >= ComparedSize || sizeAbove < size)
            {
                smaller.Add(sizeAbove);
            }
        }

        // After a refusal, a walk that goes on ends each further branch of a forking type at once.
        if (smaller.Count == 0 || larger == FoundGrowth)
        {
            return smaller.Count > 0 && CanGrow(type, ancestors);
        }

        if (smaller.Count < (size >= ComparedSize ? 1 : LargerInARow) || (size <= MaxTypeSize && ++larger <= MaxTypesWalked) || !CanGrow(type, ancestors))
        {
            return false;
        }

        larger = FoundGrowth;
        return true;
    }

    private static readonly ConditionalWeakTable<ITypeSymbol, object> Growth = new();

    /// <summary>
    /// Whether the declarations reached from <paramref name="type"/>, or from a type that holds it, can give ever larger
    /// types: some chain of type arguments leads a type parameter back to itself, and on the way wraps it in a larger type
    /// (the expanding cycles of ECMA-335 II.9.2). Without one there are only so many types to meet, however large they are.
    /// It reads more members than any walk follows, since a member it missed would leave a walk with no end.
    /// </summary>
    private static bool CanGrow(ITypeSymbol type, IEnumerable<ITypeSymbol> ancestors) =>
        ancestors.Prepend(type).OfType<INamedTypeSymbol>()
            .Any(t => (bool)Growth.GetValue(t.OriginalDefinition, d => HasExpandingCycle((INamedTypeSymbol)d)));

    private static bool HasExpandingCycle(INamedTypeSymbol start)
    {
        var flows = new Dictionary<ITypeSymbol, HashSet<ITypeSymbol>>(SymbolEqualityComparer.Default);
        var wrapping = new List<(ITypeSymbol From, ITypeSymbol To)>();
        var reached = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { start };
        var pending = new Stack<INamedTypeSymbol>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            var definition = pending.Pop();
            // .NET's own members give a type argument back no larger than a walk was given it.
            if (CheckedCodeRules.IsFramework(definition))
            {
                continue;
            }

            foreach (var held in HeldTypes(definition))
            {
                AddFlows(held);
            }
        }

        return wrapping.Any(edge => Leads(flows, edge.To, edge.From));

        void AddFlows(ITypeSymbol held)
        {
            if (held is IArrayTypeSymbol array)
            {
                AddFlows(array.ElementType);
                return;
            }

            if (held is not INamedTypeSymbol named)
            {
                return;
            }

            for (var cur = named; cur is not null; cur = cur.ContainingType)
            {
                for (var i = 0; i < cur.TypeArguments.Length; i++)
                {
                    var argument = cur.TypeArguments[i];
                    var into = cur.OriginalDefinition.TypeParameters[i];
                    foreach (var from in ParametersIn(argument))
                    {
                        if (!flows.TryGetValue(from, out var targets))
                        {
                            flows.Add(from, targets = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
                        }

                        targets.Add(into);
                        if (argument is not ITypeParameterSymbol)
                        {
                            wrapping.Add((from, into));
                        }
                    }

                    AddFlows(argument);
                }
            }

            if (reached.Add(named.OriginalDefinition))
            {
                pending.Push(named.OriginalDefinition);
            }
        }
    }

    // Its bases, the types of its members, and the types nested in it, which the cases of a union are.
    private static IEnumerable<ITypeSymbol> HeldTypes(INamedTypeSymbol definition)
    {
        var bases = definition.BaseType is { } parent ? definition.Interfaces.Add(parent) : definition.Interfaces;
        var invoked = definition.DelegateInvokeMethod is { } invoke
            ? invoke.Parameters.Select(p => p.Type).Append(invoke.ReturnType)
            : [];
        var members = definition.GetMembers().Where(m => !m.IsStatic).Select(m => m switch
        {
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            IEventSymbol raised => raised.Type,
            _ => null,
        }).OfType<ITypeSymbol>();
        return bases.Concat(invoked).Concat(members).Concat(definition.GetTypeMembers());
    }

    private static IEnumerable<ITypeSymbol> ParametersIn(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol parameter => [parameter],
        IArrayTypeSymbol array => ParametersIn(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.SelectMany(ParametersIn)
            .Concat(named.ContainingType is { } outer ? ParametersIn(outer) : []),
        _ => [],
    };

    private static bool Leads(Dictionary<ITypeSymbol, HashSet<ITypeSymbol>> flows, ITypeSymbol from, ITypeSymbol to)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>();
        pending.Push(from);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (SymbolEqualityComparer.Default.Equals(next, to))
            {
                return true;
            }

            if (seen.Add(next) && flows.TryGetValue(next, out var targets))
            {
                foreach (var target in targets)
                {
                    pending.Push(target);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// What to say where <see cref="GrowsPastTheWalk"/> stopped a walk: the member that makes the type grow, found among
    /// the types of <paramref name="path"/>, and what to declare instead (decision 0003).
    /// </summary>
    internal static string ToldOfGrowth(ITypeSymbol type, IEnumerable<ITypeSymbol> path)
    {
        var definitions = new HashSet<ITypeSymbol>(path.Append(type).Select(t => t.OriginalDefinition), SymbolEqualityComparer.Default);
        var member = definitions.SelectMany(d => d.GetMembers()).FirstOrDefault(m => !m.IsStatic && !m.IsImplicitlyDeclared &&
            DeclaredOf(m) is { } declared && Wraps(declared, definitions));
        const string endless = "a type that grows each time it nests, so it has no last type to read";
        if (member is null)
        {
            return $"`{type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}` holds {endless}: hold a type that does not grow";
        }

        var holder = member.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return $"`{holder}.{member.Name}` is declared `{DeclaredOf(member)!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}`, " +
            $"{endless}: declare `{member.Name}` with the type parameters themselves, not with a type built from them, such as `{holder}?`";
    }

    // A library shows no backing field, so a property stands for what it stores.
    private static ITypeSymbol? DeclaredOf(ISymbol member) => member switch
    {
        IFieldSymbol { IsConst: false } field => field.Type,
        IPropertySymbol property => property.Type,
        _ => null,
    };

    /// <summary>Whether <paramref name="declared"/> gives one of <paramref name="definitions"/> a type built from a type parameter.</summary>
    private static bool Wraps(ITypeSymbol declared, HashSet<ITypeSymbol> definitions) => declared switch
    {
        IArrayTypeSymbol array => Wraps(array.ElementType, definitions),
        INamedTypeSymbol named => (definitions.Contains(named.OriginalDefinition) &&
                named.TypeArguments.Any(a => a is not ITypeParameterSymbol && MentionsAParameter(a))) ||
            named.TypeArguments.Any(a => Wraps(a, definitions)),
        _ => false,
    };

    private static bool MentionsAParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => MentionsAParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(MentionsAParameter),
        _ => false,
    };

    /// <summary>The number of types written in <paramref name="type"/>, counted no further than <paramref name="limit"/>.</summary>
    private static int SizeUpTo(ITypeSymbol type, int limit)
    {
        if (type is IArrayTypeSymbol array)
        {
            return limit <= 1 ? 1 : 1 + SizeUpTo(array.ElementType, limit - 1);
        }

        var size = 1;
        for (var cur = type as INamedTypeSymbol; cur is not null; cur = cur.ContainingType)
        {
            foreach (var argument in cur.TypeArguments)
            {
                if (size >= limit)
                {
                    return size;
                }

                size += SizeUpTo(argument, limit - size);
            }
        }

        return size;
    }

    /// <summary>
    /// An enum, or one of the built-in values that cannot change. A list of what may pass: the root class, delegates and
    /// others are special types too.
    /// </summary>
    private static bool IsPlainValue(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum ||
        type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_UIntPtr ||
        type.SpecialType == SpecialType.System_DateTime;

    /// <summary>The types the other rules already list as mutable.</summary>
    private static string? WhyListed(ITypeSymbol type, string shown)
    {
        if (StorageAnalysis.IsView(type))
        {
            return $"{shown} is an array or a view of memory: use `ImmutableArray<T>`";
        }

        if (StorageAnalysis.IsMutableCollectionType(type, out _))
        {
            return $"{shown} is a mutable collection: use an `Immutable*` one";
        }

        return type.TypeKind == TypeKind.Delegate || StorageAnalysis.IsUnsafeType(type) || StorageAnalysis.IsSharedStateType(type, out _)
            ? $"{shown} is a delegate, a pointer or shared state: store data instead"
            : null;
    }

    private static string? WhyNamedCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.TypeArguments.Select(a => WhyContentCanChange(compilation, a, visited, openArguments)).FirstOrDefault(w => w is not null) is { } held)
            {
                return held;
            }
        }

        // The contracts library's types, and .NET's: only their type arguments, judged above, and which .NET type it is.
        if (ConstructionSets.IsTrusted(type, compilation))
        {
            return IsUnchangeableContractsType(type) || IsUnchangeableFrameworkType(type) ? null : NotKnownUnchangeable(type, shown);
        }

        // A variable that holds it can be changed by any code run on it, such as a method, `foreach` or `await`.
        if (type is { IsValueType: true, IsReadOnly: false })
        {
            return $"{shown} is a struct not declared `readonly`, so code run on it can change it: write `readonly`";
        }

        if (type is { TypeKind: TypeKind.Class, IsSealed: false })
        {
            return WhyUnsealedCanChange(compilation, type, shown, visited, openArguments);
        }

        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return IsRecorded(type, FixedRecord) ? null : NotRecorded(shown);
        }

        return WhyFieldsCanChange(compilation, type, shown, visited, openArguments);
    }

    /// <summary>
    /// An <see langword="abstract"/> class holds what one of its cases holds. It is judged by them where nothing else can
    /// be one: a closed union, with <see langword="private"/> constructors and each derived class nested in it.
    /// </summary>
    private static string? WhyUnsealedCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited,
        bool openArguments)
    {
        if (!type.IsAbstract)
        {
            return $"{shown} is not sealed, so it may be a derived class that changes: write `sealed`";
        }

        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return IsRecorded(type, FixedRecord) ? null : NotRecorded(shown);
        }

        if (!IsClosedUnion(compilation, type))
        {
            return $"{shown} is abstract and not closed, so it may be a derived class that changes: give it a `private` constructor " +
                "and declare each case as a `sealed` class nested in it";
        }

        // The cases are judged by the arguments of the union they are of, so each must have those and no other.
        var union = type.OriginalDefinition;
        if (DerivedFrom(compilation, type).FirstOrDefault(d => d.Arity > 0 || !SymbolEqualityComparer.Default.Equals(d.BaseType, union)) is { } own)
        {
            return $"{shown} has the case `{own.Name}`, which may hold a type the union does not name: put the type parameters on the union " +
                $"itself, and derive each case from `{union.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}` with none of its own";
        }

        var cases = type.GetTypeMembers().Where(t => SymbolEqualityComparer.Default.Equals(t.BaseType, type));
        return cases.Select(c => WhyContentCanChange(compilation, c, visited, openArguments)).FirstOrDefault(why => why is not null) ??
            WhyFieldsCanChange(compilation, type, shown, visited, openArguments);
    }

    // A record's own copy constructor is `protected`; a class that derives through it is found among the derived ones.
    private static bool IsClosedUnion(Compilation compilation, INamedTypeSymbol type) =>
        type.InstanceConstructors.All(c => c.DeclaredAccessibility == Accessibility.Private ||
            c is { IsImplicitlyDeclared: true, Parameters.Length: 1 } && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, type)) &&
        DerivedFrom(compilation, type).All(d => SymbolEqualityComparer.Default.Equals(d.ContainingType, type.OriginalDefinition));

    private static readonly ConditionalWeakTable<Compilation, ILookup<ISymbol?, INamedTypeSymbol>> Derived = new();

    /// <summary>The classes of this compilation that derive from <paramref name="type"/> directly.</summary>
    private static IEnumerable<INamedTypeSymbol> DerivedFrom(Compilation compilation, INamedTypeSymbol type) =>
        Derived.GetValue(compilation, c => TypesIn(c.Assembly.GlobalNamespace)
            .ToLookup(t => (ISymbol?)t.BaseType?.OriginalDefinition, SymbolEqualityComparer.Default))[type.OriginalDefinition];

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol scope) =>
        scope.GetMembers().OfType<INamespaceOrTypeSymbol>()
            .SelectMany(member => member is INamedTypeSymbol type ? TypesIn(type).Prepend(type) : TypesIn(member));

    private static string NotKnownUnchangeable(INamedTypeSymbol type, string shown)
    {
        var fix = type is { IsValueType: true, IsReadOnly: false } ? ": hold the values in a `readonly` struct of your own"
            : ": copy what you need of it into a `readonly` type of your own";
        return CheckedCodeRules.IsContracts(type)
            ? $"{shown} is a type of the contracts library with a setter: copy its values into a `readonly` type of your own"
            : $"{shown} is a .NET type not known to be unchangeable{fix}";
    }

    /// <summary>
    /// A type of the contracts library whose symbols show nothing to write: no property with a setter and no public field
    /// that is not <see langword="readonly"/>, of its own or inherited.
    /// </summary>
    internal static bool IsUnchangeableContractsType(INamedTypeSymbol type)
    {
        if (!CheckedCodeRules.IsContracts(type))
        {
            return false;
        }

        // A stored copy of a `readonly` struct cannot be written through its setters.
        if (type is { IsValueType: true, IsReadOnly: true })
        {
            return true;
        }

        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            if (cur.GetMembers().Any(IsWritable))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWritable(ISymbol member) => !member.IsStatic && member switch
    {
        IPropertySymbol property => property.SetMethod is not null,
        IFieldSymbol field => field is { IsReadOnly: false, IsConst: false, DeclaredAccessibility: Accessibility.Public },
        _ => false,
    };

    /// <summary>
    /// The .NET types that hold what they were given and no more: the immutable and frozen collections, and the <see langword="readonly"/> structs
    /// and tuples of <c>System</c> (its views of memory are listed before this). A nested one, such as an enumerator, holds a cursor.
    /// </summary>
    internal static bool IsUnchangeableFrameworkType(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null)
        {
            return false;
        }

        var space = type.ContainingNamespace.ToDisplayString();
        if (space is "System.Collections.Immutable" or "System.Collections.Frozen" || type.ToDisplayString() is "System.Uri" or "System.Version")
        {
            return true;
        }

        return (type.IsReadOnly || type.IsTupleType) && (space is "System" or "System.Numerics" || string.Equals(type.MetadataName, "KeyValuePair`2", StringComparison.Ordinal));
    }

    private static string? WhyFieldsCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        if (StorageAnalysis.TryGetConstrainedUnderlying(type, out var underlying, out _) &&
            WhyContentCanChange(compilation, underlying!, visited, openArguments) is { } held)
        {
            return held;
        }

        // Of a class only: a struct's `this` is a copy.
        if (!type.IsValueType && WhereItselfIsLetOut(compilation, type, CancellationToken.None) is { } where)
        {
            return $"{shown} lets `this` out before it has finished (in `{where}`), so it can still change in other hands: " +
                "until then, pass `this` to nothing but its own fields, properties and methods that do the same";
        }

        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            // A base of another assembly is answered whole: its private state is not seen from here.
            if (!SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly))
            {
                return WhyForeignBaseCanChange(compilation, cur);
            }

            if (WhyOwnFieldsCanChange(compilation, cur, shown, visited, openArguments) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    private static string? WhyForeignBaseCanChange(Compilation compilation, INamedTypeSymbol parent)
    {
        var shown = $"`{parent.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}`";
        if (WhyListed(parent, shown) is { } listed)
        {
            return listed;
        }

        if (ConstructionSets.IsTrusted(parent, compilation))
        {
            return IsUnchangeableContractsType(parent) || IsUnchangeableFrameworkType(parent)
                ? null
                : $"its base {shown} is a .NET type not known to be unchangeable: hold the values in the type itself, with no base class";
        }

        return IsRecorded(parent, FixedRecord) ? null : NotRecorded(shown);
    }

    private static string NotRecorded(string shown) =>
        $"the build of the library of {shown} did not record that it cannot change: in that library, mark it `[Verifiable]`, " +
        "`sealed` and get-only, and build it with this version of Verifiable, or declare the type here";

    private static string? WhyOwnFieldsCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        // A struct is stored by value, so only what its fields refer to can change. A class is one object.
        var shared = !type.IsValueType;
        if (shared && HoldsHiddenState(type))
        {
            return $"{shown} holds state that can change: remove its event, or the parameter its primary constructor captures";
        }

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst))
        {
            if (field.RefKind != RefKind.None || shared && !field.IsReadOnly)
            {
                return $"{shown} has `{field.AssociatedSymbol?.Name ?? field.Name}`, which can change: make it get-only or `readonly`";
            }

            if (WhyContentCanChange(compilation, field.Type, visited, openArguments) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    /// <summary>State no field shows: an event, or a parameter a class's primary constructor captures.</summary>
    private static bool HoldsHiddenState(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IEventSymbol>().Any(e => !e.IsStatic) ||
        !type.IsRecord && type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null });
}
