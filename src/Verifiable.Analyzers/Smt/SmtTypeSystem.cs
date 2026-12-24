using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

internal sealed record SmtFieldInfo(
    string Name,
    ITypeSymbol Type,
    string AccessorName,
    bool IsNonDefault = false)
{
    /// <summary>
    /// The member whose storage this slot is: a field, a stored property or a captured primary-constructor parameter,
    /// declared on the type or on one of its base types. Null for a slot the model makes up (a tuple element, the parts of
    /// a <c>Result</c>, a constrained type's <c>Value</c>), whose names are unique. Two members of one hierarchy can share a
    /// name (a member hidden with <c>new</c>, an overridden auto-property, two private fields), and each has a slot of its
    /// own, so a slot is found by the member the compiler bound, never by its name alone (#249).
    /// </summary>
    public ISymbol? Member { get; init; }
}

internal sealed record SmtCompositeInfo(
    string SortName,
    string ConstructorName,
    IReadOnlyList<SmtFieldInfo> Fields,
    ITypeSymbol Symbol)
{
    /// <summary>The sort each field was declared with. A field whose type was still being declared (a cycle) is <c>Int</c>.</summary>
    public IReadOnlyList<string> FieldSorts { get; init; } = Array.Empty<string>();

    /// <summary>
    /// For a reference type, the datatype's second, field-less constructor that stands for <c>null</c>. It is a case of
    /// its own, so <c>null</c> is never equal to a value that a constructor builds, however few values the type has.
    /// </summary>
    public string? NullConstructorName { get; init; }

    /// <summary>
    /// The slot that stores <paramref name="member"/>, matched by symbol (the definition, so that a member of a generic
    /// type matches in every construction of it), or null when the type stores no such member: it is computed, or it is
    /// not a member of this type. A slot the model made up has no member and is matched by name. A compiler-written
    /// backing field (the <c>field</c> keyword) stands for its property. Never matched by name alone: a member of the
    /// same name declared on another type of the hierarchy is another slot (#249).
    /// </summary>
    public SmtFieldInfo? SlotOf(ISymbol member)
    {
        if (member is IFieldSymbol { AssociatedSymbol: IPropertySymbol property })
        {
            member = property;
        }

        var definition = member.OriginalDefinition;
        SmtFieldInfo? madeUp = null;
        foreach (var f in Fields)
        {
            if (f.Member is { } m)
            {
                if (SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, definition))
                {
                    return f;
                }
            }
            else if (f.Name == member.Name)
            {
                madeUp = f;
            }
        }

        return madeUp;
    }

    /// <summary>True when more than one slot is named <paramref name="name"/> (one member hides, overrides or repeats another, #249).</summary>
    public bool IsSharedName(string name) => Fields.Count(f => f.Name == name) > 1;

    /// <summary>True when two slots share a name (see <see cref="IsSharedName"/>).</summary>
    public bool HasSharedNames => Fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != Fields.Count;

    /// <summary>
    /// The one slot named <paramref name="name"/>, for code that knows a member only by its name (a constructor parameter, a
    /// <c>Deconstruct</c> parameter, an exported construction projection), or null when there is none. When two members of
    /// the hierarchy share the name, which of them is meant is not known from the name, so this refuses (#249).
    /// </summary>
    public SmtFieldInfo? SlotNamed(string name, string what)
    {
        SmtFieldInfo? found = null;
        foreach (var f in Fields)
        {
            if (f.Name != name) continue;
            if (found is not null)
            {
                throw new ContractLoweringException(SharedNameReason(name, what));
            }
            found = f;
        }

        return found;
    }

    /// <summary>
    /// The slot a constructor parameter named <paramref name="name"/> sets: a positional record's parameter sets the property
    /// of exactly its name (<see cref="SlotNamed"/>). A framework constructor's parameter (<c>item1</c> of a
    /// <c>ValueTuple</c>) is matched ignoring case when no slot has its exact name, and only when one slot matches. Each
    /// parameter sets one slot: before #249 every slot named like a parameter, ignoring case, took its argument, so the
    /// field <c>size</c> of <c>record R(int Size)</c> did too.
    /// </summary>
    public SmtFieldInfo? SlotOfParameter(string name, string what)
    {
        if (SlotNamed(name, what) is { } exact)
        {
            return exact;
        }

        var loose = Fields.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? loose[0] : null;
    }

    /// <summary>The refusal for <paramref name="what"/>, which names a member only by <paramref name="name"/>, shared by two slots.</summary>
    public string SharedNameReason(string name, string what) =>
        $"{what} names '{name}', and '{Symbol.Name}' stores two members of that name (one hides or overrides the other), so which one is meant is not known here. Give the members different names.";
}

internal sealed class SmtTypeSystem
{
    public bool UseBitVec { get; }

    private readonly Dictionary<ITypeSymbol, string> _sortCache = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<string, SmtCompositeInfo> _compositesBySort = new(StringComparer.Ordinal);
    /// <summary>The type whose stored field the datatype accessor <paramref name="accessor"/> reads, or null.</summary>
    public ITypeSymbol? AccessorOwner(string accessor) =>
        _compositesBySort.Values.FirstOrDefault(c => c.Fields.Any(f => string.Equals(f.AccessorName, accessor, StringComparison.Ordinal)))?.Symbol;
    private readonly Dictionary<ITypeSymbol, (string SortName, ITypeSymbol KeyType, ITypeSymbol ValType)> _dictTypes = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, (string SortName, ITypeSymbol ElemType, bool IsImmutableArray)> _seqTypes = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, (string SortName, ITypeSymbol ElemType)> _setTypes = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, (string SortName, ITypeSymbol InnerType)> _optTypes = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, (string SortName, ITypeSymbol ElemType, bool IsQueue)> _stackQueueTypes = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ITypeSymbol> _inProgress = new(SymbolEqualityComparer.Default);
    private readonly HashSet<string> _defaultInProgress = new(StringComparer.Ordinal);
    private readonly List<string> _declarations = new();
    private readonly Dictionary<(string From, string To), string> _upcasts = new();
    private readonly Dictionary<string, (string From, string To)> _upcastsByFunction = new(StringComparer.Ordinal);
    private bool _declaredDateTimeOffset;
    private bool _declaredRange;
    private readonly HashSet<ITypeSymbol> _spanTypes = new(SymbolEqualityComparer.Default);
    private bool _declaredGregorian;
    private int _typeCounter;

    public SmtTypeSystem(bool useBitVec)
    {
        UseBitVec = useBitVec;
        _declarations.Add("(declare-datatype VerStr ((str-null) (str-val (str-text String))))");
    }

    public IReadOnlyList<string> Declarations => _declarations;

    /// <summary>
    /// The type arguments of the generic code being expanded at a call site (#203), innermost last. A body, contract or
    /// rule of a generic member is written against its type parameters; expanded for a constructed member it must use the
    /// sorts of the type arguments, so that its terms meet the caller's (monomorphization). Only sorts are substituted:
    /// what the code does with a value of a type parameter is decided by the type parameter, as where the generic code is
    /// verified, so nothing is assumed of a type argument there that the generic code did not prove for every one.
    /// </summary>
    private readonly List<Dictionary<ITypeParameterSymbol, ITypeSymbol>> _substitutions = new();

    /// <summary>True while generic code is expanded for type arguments (see <see cref="PushTypeArguments"/>).</summary>
    public bool HasTypeArguments => _substitutions.Count > 0;

    /// <summary>
    /// Expands the code of <paramref name="member"/> for its type arguments (those of a constructed generic method and of
    /// its constructed containing types) until the result is disposed. Type arguments that mention type parameters of
    /// code already being expanded are resolved through it first. Null when <paramref name="member"/> has none.
    /// </summary>
    public IDisposable? PushTypeArguments(ISymbol member)
    {
        var map = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        if (member is IMethodSymbol { IsGenericMethod: true } method)
        {
            for (var i = 0; i < method.TypeParameters.Length && i < method.TypeArguments.Length; i++)
            {
                AddArgument(map, method.OriginalDefinition.TypeParameters[i], method.TypeArguments[i]);
            }
        }
        for (var t = member as INamedTypeSymbol ?? member.ContainingType; t is not null; t = t.ContainingType)
        {
            for (var i = 0; i < t.TypeArguments.Length && i < t.OriginalDefinition.TypeParameters.Length; i++)
            {
                AddArgument(map, t.OriginalDefinition.TypeParameters[i], t.TypeArguments[i]);
            }
        }
        if (map.Count == 0)
        {
            return null;
        }
        _substitutions.Add(map);
        return new PopSubstitution(this);
    }

    /// <summary>
    /// Expands a contract stub of another assembly (#203) for the type arguments of the member it stands for, which must
    /// be expanded: each type parameter of the stub is the member's at the same position (#228).
    /// </summary>
    public IDisposable? PushStubTypeArguments(IMethodSymbol stub)
    {
        if (!stub.IsGenericMethod || _substitutions.Count == 0)
        {
            return null;
        }
        var map = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var tp in stub.TypeParameters)
        {
            map[tp] = ResolveCore(tp, 0);
        }
        _substitutions.Add(map);
        return new PopSubstitution(this);
    }

    private void AddArgument(Dictionary<ITypeParameterSymbol, ITypeSymbol> map, ITypeParameterSymbol parameter, ITypeSymbol argument)
    {
        // A parameter that stays itself (generic code calling generic code with its own type parameter) is kept too: a
        // contract stub of another assembly finds its type parameter by name in the innermost expansion (see ResolveCore).
        map[parameter] = Resolve(argument);
    }

    private sealed class PopSubstitution(SmtTypeSystem owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            owner._substitutions.RemoveAt(owner._substitutions.Count - 1);
        }
    }

    /// <summary>
    /// <paramref name="type"/> with the type parameters of the generic code being expanded replaced by their type arguments
    /// (the type itself when nothing is expanded, or it mentions none of them).
    /// </summary>
    public ITypeSymbol Resolve(ITypeSymbol type)
    {
        if (_substitutions.Count == 0)
        {
            return type;
        }
        return ResolveCore(type, 0);
    }

    private ITypeSymbol ResolveCore(ITypeSymbol type, int depth)
    {
        if (depth > 16)
        {
            return type;
        }
        switch (type)
        {
            case ITypeParameterSymbol tp:
                for (var i = _substitutions.Count - 1; i >= 0; i--)
                {
                    if (_substitutions[i].TryGetValue(tp, out var argument))
                    {
                        return AsAnnotatedAt(tp, argument);
                    }
                }
                // A contract stub of another assembly declares the type parameters of the member it stands for, in their
                // order (CrossAssemblyContractCache.TryStubTypeParameters): it is expanded within that member's expansion,
                // and its type parameter at position i is the member's i-th, whatever its name (#228: a name may be one of
                // the caller's, or renamed where the library hid it).
                if (tp.DeclaringMethod is { } stub && CrossAssemblyContractCache.TryGetStubMember(stub, out var stubMember))
                {
                    var inScope = CrossAssemblyContractCache.StubTypeParameters(stubMember);
                    if (inScope.Count != stub.TypeParameters.Length || tp.Ordinal >= inScope.Count)
                    {
                        return type;
                    }
                    for (var i = _substitutions.Count - 1; i >= 0; i--)
                    {
                        if (_substitutions[i].TryGetValue(inScope[tp.Ordinal], out var memberArgument))
                        {
                            return AsAnnotatedAt(tp, memberArgument);
                        }
                    }
                    return type;
                }
                if (tp.DeclaringMethod?.ContainingType?.Name.StartsWith(CrossAssemblyContractCache.StubClassPrefix, StringComparison.Ordinal) == true)
                {
                    for (var i = _substitutions.Count - 1; i >= 0; i--)
                    {
                        foreach (var pair in _substitutions[i])
                        {
                            if (pair.Key.Name == tp.Name)
                            {
                                return AsAnnotatedAt(tp, pair.Value);
                            }
                        }
                    }
                }
                return type;
            case INamedTypeSymbol { IsGenericType: true } named when MentionsTypeParameter(named):
                var arguments = named.TypeArguments.Select(a => ResolveCore(a, depth + 1)).ToArray();
                if (named.ContainingType is { } outer && MentionsTypeParameter(outer))
                {
                    var resolvedOuter = (INamedTypeSymbol)ResolveCore(outer, depth + 1);
                    var nested = resolvedOuter.GetTypeMembers(named.Name, named.Arity).FirstOrDefault();
                    return nested is null ? type : nested.Construct(arguments);
                }
                return named.OriginalDefinition.Construct(arguments);
            case INamedTypeSymbol { ContainingType: { } container } nestedType when MentionsTypeParameter(container):
                var resolvedContainer = (INamedTypeSymbol)ResolveCore(container, depth + 1);
                return resolvedContainer.GetTypeMembers(nestedType.Name, nestedType.Arity).FirstOrDefault() ?? type;
            default:
                return type;
        }
    }

    /// <summary>
    /// The type argument <paramref name="argument"/> as it is where the type parameter <paramref name="use"/> stands: a
    /// <c>T?</c> may be null whatever <c>T</c> is (#268). A value type's annotation is its type (<c>int?</c> is
    /// <c>Nullable&lt;int&gt;</c>), so it is kept.
    /// </summary>
    private static ITypeSymbol AsAnnotatedAt(ITypeParameterSymbol use, ITypeSymbol argument) =>
        use.NullableAnnotation == NullableAnnotation.Annotated && !argument.IsValueType && argument.NullableAnnotation == NullableAnnotation.NotAnnotated
            ? argument.WithNullableAnnotation(NullableAnnotation.Annotated)
            : argument;

    /// <summary>True when <paramref name="type"/> is or contains a type parameter.</summary>
    public static bool MentionsTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => MentionsTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(MentionsTypeParameter) ||
                                  (named.ContainingType is { } outer && MentionsTypeParameter(outer)),
        _ => false,
    };

    /// <summary>
    /// Declares, once, the proleptic Gregorian calendar functions over day numbers (<see cref="CalendarArithmetic.GregorianFunctions"/>):
    /// macros Z3 expands as it reads them, so a term that uses them is plain linear integer arithmetic.
    /// </summary>
    public void EnsureGregorianFunctions()
    {
        if (_declaredGregorian) return;
        _declaredGregorian = true;
        _declarations.AddRange(CalendarArithmetic.GregorianFunctions);
    }

    public string GetSort(ITypeSymbol type)
    {
        type = Resolve(type);
        if (_sortCache.TryGetValue(type, out var existing))
        {
            return existing;
        }

        if (type.SpecialType == SpecialType.System_Boolean)
            return Cache(type, "Bool");

        // decimal is an exact rational (its operations' rounding is modelled where they happen); double and float are
        // IEEE binary64 and binary32 (#127, #143).
        if (type.SpecialType == SpecialType.System_Decimal)
            return Cache(type, "Real");

        if (type.SpecialType == SpecialType.System_Double)
            return Cache(type, SmtFloat.Double);

        if (type.SpecialType == SpecialType.System_Single)
            return Cache(type, SmtFloat.Single);

        // System.Half is IEEE binary16 (#194): .NET computes each operation in float and rounds back, which gives the
        // binary16 result rounded once (float has 24 >= 2 * 11 + 2 bits), and so Z3's own binary16 operations.
        if (SmtFloat.IsHalfType(type))
            return Cache(type, SmtFloat.Half);

        if (type.SpecialType == SpecialType.System_String)
            return Cache(type, "VerStr");

        // ReadOnlySpan<char> and ReadOnlyMemory<char> are strings that are never null (#203): a default span is empty, and so is the
        // span of a null string. Their other element types are sequences (below).
        if (IsCharSpanOrMemory(type))
            return Cache(type, "VerStr");

        // System.Index is one Int: a value from the start is itself (0 and up), and a value from the end, ^n, is ~n (-1 and below),
        // as the struct stores it. default(Index) is 0, the start. System.Range is its two indexes.
        if (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(type.OriginalDefinition), "System.Index", StringComparison.Ordinal))
            return Cache(type, "Int");

        if (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(type.OriginalDefinition), "System.Range", StringComparison.Ordinal))
        {
            if (!_declaredRange)
            {
                _declaredRange = true;
                _declarations.Add("(declare-datatype VerRange ((mk-VerRange (rng_start Int) (rng_end Int))))");
            }
            return Cache(type, "VerRange");
        }

        if (type.SpecialType == SpecialType.System_Int32)
            return Cache(type, UseBitVec ? "(_ BitVec 32)" : "Int");

        if (type.SpecialType == SpecialType.System_Int64)
            return Cache(type, UseBitVec ? "(_ BitVec 64)" : "Int");

        // nint and nuint are Int in every mode: their width is the process's, chosen per operation (#194).
        if (type.SpecialType is SpecialType.System_UInt32 or SpecialType.System_UInt64 or SpecialType.System_IntPtr or SpecialType.System_UIntPtr or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Char)
            return Cache(type, "Int");

        if (type.TypeKind == TypeKind.Enum)
            return Cache(type, "Int");

        // Int128 and UInt128 are Ints in their range, like uint and ulong (#194), whatever the arithmetic mode.
        if (WideIntegers.Is(type))
            return Cache(type, "Int");

        // A framework type is known by its name only when .NET declares it (#250): any assembly may name a type System.Guid.
        var fullDisplay = Verifiable.Shared.CheckedCodeRules.FrameworkName(type);
        if (fullDisplay == "System.Guid")
            return Cache(type, "Int");

        if (fullDisplay is "System.DateOnly" or "System.DateTime" or "System.TimeSpan" or "System.TimeOnly")
            return Cache(type, "Int");

        if (fullDisplay == "System.DateTimeOffset")
        {
            if (!_declaredDateTimeOffset)
            {
                _declaredDateTimeOffset = true;
                _declarations.Add("(declare-datatype VerDateTimeOffset ((mk-VerDateTimeOffset (dto_utc_ticks Int) (dto_offset_ticks Int))))");
            }
            return Cache(type, "VerDateTimeOffset");
        }

        if (type is INamedTypeSymbol nullableNamed &&
            nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            nullableNamed.TypeArguments.Length == 1)
        {
            var inner = nullableNamed.TypeArguments[0];
            var innerSort = GetSort(inner);
            var id = ++_typeCounter;
            var optSort = $"Opt_{id}";
            Cache(type, optSort);
            _optTypes[type] = (optSort, inner);
            _declarations.Add($"(declare-datatype {optSort} ((opt-none-{id}) (opt-some-{id} (opt-val-{id} {innerSort}))))");
            return optSort;
        }

        if (type is INamedTypeSymbol colNamed && colNamed.IsGenericType)
        {
            var orig = Verifiable.Shared.CheckedCodeRules.FrameworkName(colNamed);
            if (orig is "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>")
            {
                var k = colNamed.TypeArguments[0];
                var v = colNamed.TypeArguments[1];
                var kSort = GetSort(k);
                var vSort = GetSort(v);
                var id = ++_typeCounter;
                var mapSort = $"Map_{id}";
                Cache(type, mapSort);
                _dictTypes[type] = (mapSort, k, v);
                // map_id is the object's identity (#131): == and a record's Equals compare an immutable collection by
                // reference, so two dictionaries with the same entries built apart are different values.
                // map_kdflt / map_vdflt: the dictionary compares keys / values with the default comparer (#267). The caller picks a
                // dictionary's comparers, so only one built in verified code from Empty is known to use the defaults; the lookups and
                // updates the model gives the default comparer's meaning ask for these (CfgSsaLowerer.Comparers.cs).
                _declarations.Add(FormattableString.Invariant($"(declare-datatype {mapSort} ((mk-{mapSort} (map_data_{id} (Array {kSort} {vSort})) (map_has_{id} (Array {kSort} Bool)) (map_count_{id} Int) (map_id_{id} Int) (map_kdflt_{id} Bool) (map_vdflt_{id} Bool))))"));
                return mapSort;
            }

            // IReadOnlyList<T> and IImmutableList<T> may be any implementation, so they are opaque references (an Int,
            // like a delegate), not sequences (#152); an ImmutableList<T> converted to one keeps its own type.
            if (orig is "System.Collections.Immutable.IImmutableList<T>" or "System.Collections.Generic.IReadOnlyList<T>")
            {
                return Cache(type, "Int");
            }

            // A ReadOnlySpan<T> or ReadOnlyMemory<T> (not of char) is a sequence with no identity to speak of: its length and its items.
            // Span<T> is banned, so nothing aliases it or changes it (#203). It has the shape of an ImmutableList's sort, whose identity
            // is never compared: == on a span or a memory is refused (StructuralModel).
            if (orig is "System.ReadOnlySpan<T>" or "System.ReadOnlyMemory<T>")
            {
                var elem = colNamed.TypeArguments[0];
                var eSort = GetSort(elem);
                var id = ++_typeCounter;
                var seqSort = $"Seq_{id}";
                Cache(type, seqSort);
                _seqTypes[type] = (seqSort, elem, false);
                _spanTypes.Add(type);
                _declarations.Add($"(declare-datatype {seqSort} ((mk-{seqSort} (seq_elems_{id} (Array Int {eSort})) (seq_count_{id} Int) (seq_id_{id} Int))))");
                return seqSort;
            }

            if (orig is "System.Collections.Immutable.ImmutableList<T>"
                or "System.Collections.Immutable.ImmutableArray<T>")
            {
                var elem = colNamed.TypeArguments[0];
                var eSort = GetSort(elem);
                var id = ++_typeCounter;
                var seqSort = $"Seq_{id}";
                var isImmArr = orig == "System.Collections.Immutable.ImmutableArray<T>";
                Cache(type, seqSort);
                _seqTypes[type] = (seqSort, elem, isImmArr);
                if (isImmArr)
                {
                    _declarations.Add($"(declare-datatype {seqSort} ((mk-{seqSort} (seq_elems_{id} (Array Int {eSort})) (seq_count_{id} Int) (seq_is_default_{id} Bool))))");
                }
                else
                {
                    // seq_id is the list's identity (#131), as map_id is a dictionary's; an ImmutableArray is a struct
                    // whose equality is refused, so it has none.
                    _declarations.Add($"(declare-datatype {seqSort} ((mk-{seqSort} (seq_elems_{id} (Array Int {eSort})) (seq_count_{id} Int) (seq_id_{id} Int))))");
                }
                return seqSort;
            }

            // An ImmutableSortedSet<T> is a set too (#202); its members that compare items are modelled only where Comparer<T>.Default
            // is exact (the integer types), see CfgSsaLowerer.ThrowIfOrderUnmodeled.
            if (orig is "System.Collections.Immutable.ImmutableHashSet<T>" or "System.Collections.Immutable.ImmutableSortedSet<T>")
            {
                var elem = colNamed.TypeArguments[0];
                var eSort = GetSort(elem);
                var id = ++_typeCounter;
                var setSort = $"Set_{id}";
                Cache(type, setSort);
                _setTypes[type] = (setSort, elem);
                // set_dflt: the set compares (orders) its items with the default comparer (#267), as map_kdflt is for a dictionary.
                _declarations.Add(FormattableString.Invariant($"(declare-datatype {setSort} ((mk-{setSort} (set_has_{id} (Array {eSort} Bool)) (set_count_{id} Int) (set_id_{id} Int) (set_dflt_{id} Bool))))"));
                return setSort;
            }
        }

        // An ImmutableStack<T> or ImmutableQueue<T> (#202): its items and their number. A stack's top is the last item, a queue's
        // front the first. It has no identity: == on it is refused (StructuralModel).
        if (type is INamedTypeSymbol sqNamed && sqNamed.IsGenericType &&
            Verifiable.Shared.CheckedCodeRules.FrameworkName(sqNamed.OriginalDefinition) is "System.Collections.Immutable.ImmutableStack<T>" or "System.Collections.Immutable.ImmutableQueue<T>")
        {
            var elem = sqNamed.TypeArguments[0];
            var eSort = GetSort(elem);
            var id = ++_typeCounter;
            var sqSort = $"Sq_{id}";
            Cache(type, sqSort);
            _stackQueueTypes[type] = (sqSort, elem, sqNamed.Name == "ImmutableQueue");
            _declarations.Add($"(declare-datatype {sqSort} ((mk-{sqSort} (sq_elems_{id} (Array Int {eSort})) (sq_count_{id} Int))))");
            return sqSort;
        }

        // A delegate is opaque code: its Method/Target fields lead back to delegate types, so it is never unfolded.
        if (type.TypeKind == TypeKind.Delegate)
            return Cache(type, "Int");

        if (type is INamedTypeSymbol composite)
        {
            if (_inProgress.Contains(composite))
            {
                return Cache(type, "Int");
            }

            _inProgress.Add(composite);
            try
            {
                var id = ++_typeCounter;
                var safeName = SymbolPart(composite.Name);
                var dtSort = $"Dt_{safeName}_{id}";
                var ctorName = $"mk-{dtSort}";

                var fields = ExtractStoredFields(composite, dtSort);
                var fieldDecls = new StringBuilder();
                var fieldSorts = new List<string>();
                foreach (var f in fields)
                {
                    var fSort = GetSort(f.Type);
                    fieldSorts.Add(fSort);
                    fieldDecls.Append($" ({f.AccessorName} {fSort})");
                }

                // A reference type's values are its objects plus null, which gets its own constructor (#150): as a
                // constant of the object sort, null had to equal one of the objects when the type has few of them.
                var nullCtor = composite.IsReferenceType ? $"null-{dtSort}" : null;
                var nullDecl = nullCtor is null ? "" : $" ({nullCtor})";
                if (fields.Count == 0)
                {
                    _declarations.Add($"(declare-datatype {dtSort} (({ctorName}){nullDecl}))");
                }
                else
                {
                    _declarations.Add($"(declare-datatype {dtSort} (({ctorName}{fieldDecls}){nullDecl}))");
                }

                var info = new SmtCompositeInfo(dtSort, ctorName, fields, composite) { FieldSorts = fieldSorts, NullConstructorName = nullCtor };
                _compositesBySort[dtSort] = info;
                return Cache(type, dtSort);
            }
            finally
            {
                _inProgress.Remove(composite);
            }
        }

        return Cache(type, "Int");
    }

    /// <summary>
    /// True when <paramref name="baseType"/> is a base class of <paramref name="derived"/> (not itself, not <c>object</c>):
    /// the conversion from one to the other is an upcast that <see cref="Upcast"/> models (#243).
    /// </summary>
    public bool IsProperBaseClass(ITypeSymbol derived, ITypeSymbol baseType)
    {
        derived = Resolve(derived);
        baseType = Resolve(baseType);
        if (derived is not INamedTypeSymbol { TypeKind: TypeKind.Class } ||
            baseType is not INamedTypeSymbol { TypeKind: TypeKind.Class } ||
            baseType.SpecialType == SpecialType.System_Object)
        {
            return false;
        }

        for (var t = derived.BaseType; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t, baseType)) return true;
        }
        return false;
    }

    /// <summary>
    /// The term for <paramref name="term"/>, a value of the class <paramref name="derived"/>, seen as its base class
    /// <paramref name="baseType"/> (#243). The model of a class value is null or its stored fields. A value of an unsealed
    /// class may be of any class derived from it, and the model holds only the fields its static type declares: what the
    /// prover does with such a value reads nothing else (equality and <c>with</c> on it, a type test against another class
    /// and a virtual member are refused or not assumed). So the upcast keeps null, and otherwise keeps the base class's
    /// fields, which a derived class stores first and under the same names. It is refused, never approximated, when the
    /// derived class's fields do not begin with exactly the base class's (a member that hides one of them, or a field whose
    /// type was still being declared).
    /// </summary>
    public string Upcast(string term, ITypeSymbol derived, ITypeSymbol baseType)
    {
        derived = Resolve(derived);
        baseType = Resolve(baseType);
        var fromSort = GetSort(derived);
        var toSort = GetSort(baseType);
        var key = (fromSort, toSort);
        if (!_upcasts.TryGetValue(key, out var function))
        {
            if (UpcastRefusal(derived, baseType, fromSort, toSort) is { } reason)
            {
                throw new ContractLoweringException(
                    $"Using a '{derived.Name}' as its base class '{baseType.Name}' is not modelled: {reason}.");
            }

            var from = _compositesBySort[fromSort];
            var to = _compositesBySort[toSort];
            function = $"upcast_{fromSort}_{toSort}";
            var fields = to.Fields.Count == 0
                ? to.ConstructorName
                : $"({to.ConstructorName} {string.Join(" ", from.Fields.Take(to.Fields.Count).Select(f => $"({f.AccessorName} x)"))})";
            _declarations.Add($"(define-fun {function} ((x {fromSort})) {toSort} (ite (= x {from.NullConstructorName}) {to.NullConstructorName} {fields}))");
            _upcasts[key] = function;
            _upcastsByFunction[function] = (fromSort, toSort);
        }

        return $"({function} {term})";
    }

    /// <summary>
    /// The term that upcasts (see <see cref="Upcast"/>) turned into <paramref name="term"/>, as far back as the value of
    /// sort <paramref name="wantedSort"/>, or false when <paramref name="term"/> is not such an upcast. A virtual call
    /// through a reference to a base class runs the override of the object's sealed class, on the object itself.
    /// </summary>
    public bool TryUndoUpcast(string term, string wantedSort, out string original)
    {
        original = term;
        for (var depth = 0; depth < 64; depth++)
        {
            var space = original.IndexOf(' ');
            if (!original.StartsWith("(upcast_", StringComparison.Ordinal) || space < 0 || !original.EndsWith(")", StringComparison.Ordinal) ||
                !_upcastsByFunction.TryGetValue(original.Substring(1, space - 1), out var sorts))
            {
                return false;
            }

            // An upcast is `(function inner)`, one application whose last character closes it.
            original = original.Substring(space + 1, original.Length - space - 2);
            if (sorts.From == wantedSort)
            {
                return true;
            }
        }
        return false;
    }

    private string? UpcastRefusal(ITypeSymbol derived, ITypeSymbol baseType, string fromSort, string toSort)
    {
        if (!_compositesBySort.TryGetValue(fromSort, out var from) || !_compositesBySort.TryGetValue(toSort, out var to) ||
            from.NullConstructorName is null || to.NullConstructorName is null)
        {
            return $"'{derived.Name}' or '{baseType.Name}' is not a modelled class (its definition refers back to itself)";
        }

        for (var i = 0; i < to.Fields.Count; i++)
        {
            var b = to.Fields[i];
            if (i >= from.Fields.Count || i >= to.FieldSorts.Count || i >= from.FieldSorts.Count)
            {
                return $"'{derived.Name}' does not store the field '{b.Name}' of '{baseType.Name}' where the model expects it";
            }

            var d = from.Fields[i];
            if (b.Name != d.Name || !SymbolEqualityComparer.Default.Equals(Resolve(b.Type), Resolve(d.Type)) || to.FieldSorts[i] != from.FieldSorts[i])
            {
                return $"the field '{b.Name}' of '{baseType.Name}' is not stored the same way in '{derived.Name}'";
            }
        }

        // A class between the two that declares a member named like a field of the base class hides it (`new`), or
        // captures a primary-constructor parameter of the same name: the derived model holds both, as slots of their own
        // (#249), and a conversion of such a value is not modelled.
        for (var t = derived as INamedTypeSymbol; t is not null && !SymbolEqualityComparer.Default.Equals(t, baseType); t = t.BaseType)
        {
            var captured = InitializerProjection.AnalyzePrimaryConstructor(t).Captured;
            foreach (var f in to.Fields)
            {
                var hides = f.Name.StartsWith(InitializerProjection.CapturedFieldPrefix, StringComparison.Ordinal)
                    ? captured.Any(p => InitializerProjection.CapturedFieldPrefix + p.Name == f.Name)
                    : t.GetMembers(f.Name).Any(m => !m.IsStatic && m is IPropertySymbol or IFieldSymbol);
                if (hides)
                {
                    return $"'{t.Name}' declares its own '{f.Name.TrimStart('$')}' beside the one of '{baseType.Name}'";
                }
            }
        }

        return null;
    }

    public bool TryGetComposite(ITypeSymbol type, out SmtCompositeInfo? info)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (!_compositesBySort.TryGetValue(sort, out info))
        {
            return false;
        }

        info = WithFieldTypesAsUsed(type, info);
        return true;
    }

    /// <summary>The composites as used, by type with its nullable annotations (<see cref="WithFieldTypesAsUsed"/>).</summary>
    private readonly Dictionary<ITypeSymbol, SmtCompositeInfo> _compositesAsUsed = [with(SymbolEqualityComparer.IncludeNullability)];

    /// <summary>
    /// <paramref name="info"/> with the type of each field as <paramref name="type"/> has it. A sort is shared by every
    /// construction of a type whatever its nullable annotations (<c>Box&lt;Square&gt;</c>, <c>Box&lt;Square?&gt;</c>, and
    /// <c>Box&lt;Square&gt;</c> from code where annotations are off, whose <c>Square</c> says nothing of null), and the
    /// rules assumed of a value come from these types: a field is assumed not null only where its own type, in the type
    /// of the value it is read from, says so (#268). The annotations of an element, a key or a value of a collection are
    /// those of the collection's type the same way (<see cref="TypeArgumentAsUsed"/>).
    /// </summary>
    private SmtCompositeInfo WithFieldTypesAsUsed(ITypeSymbol type, SmtCompositeInfo info)
    {
        if (type is not INamedTypeSymbol named || SymbolEqualityComparer.IncludeNullability.Equals(named, info.Symbol))
        {
            return info;
        }

        if (_compositesAsUsed.TryGetValue(named, out var cached))
        {
            return cached;
        }

        var fields = ExtractStoredFields(named, info.SortName);
        var asUsed = info;
        if (fields.Count == info.Fields.Count && fields.Select(f => f.AccessorName).SequenceEqual(info.Fields.Select(f => f.AccessorName), StringComparer.Ordinal))
        {
            asUsed = info with { Fields = info.Fields.Select((f, i) => f with { Type = fields[i].Type }).ToList() };
        }

        _compositesAsUsed[named] = asUsed;
        return asUsed;
    }

    /// <summary>
    /// The type argument <paramref name="index"/> of a collection's <paramref name="type"/>, with the annotation it has
    /// there, not that of the construction the sort was first made for (<see cref="WithFieldTypesAsUsed"/>).
    /// </summary>
    private static ITypeSymbol TypeArgumentAsUsed(ITypeSymbol type, int index, ITypeSymbol registered) =>
        type is INamedTypeSymbol { TypeArguments.Length: > 0 } named && index < named.TypeArguments.Length ? named.TypeArguments[index] : registered;

    public bool TryGetCompositeBySort(string sortName, out SmtCompositeInfo? info) =>
        _compositesBySort.TryGetValue(sortName, out info);

    /// <summary>True when a value of <paramref name="type"/> holds a <c>double</c> or <c>float</c> (itself, a nullable, or a field).</summary>
    public bool ContainsFloatingPoint(ITypeSymbol type) =>
        ContainsFloatingPoint(Resolve(type), new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    private bool ContainsFloatingPoint(ITypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        if (SmtFloat.IsFloatingPointType(type)) return true;
        if (type.SpecialType != SpecialType.None || type.TypeKind == TypeKind.Enum || !seen.Add(type)) return false;
        GetSort(type);
        if (TryGetNullableInfo(type, out _, out _, out var inner)) return ContainsFloatingPoint(inner!, seen);
        return TryGetComposite(type, out var comp) && comp is not null && comp.Fields.Any(f => ContainsFloatingPoint(f.Type, seen));
    }

    /// <summary>The term for <c>null</c> of a modelled reference type (a composite): its null constructor.</summary>
    public bool TryGetNullTerm(ITypeSymbol type, out string nullTerm)
    {
        type = Resolve(type);
        if (type.IsReferenceType && TryGetComposite(type, out var info) && info!.NullConstructorName is { } name)
        {
            nullTerm = name;
            return true;
        }

        nullTerm = "";
        return false;
    }

    public bool TryGetDictionaryInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? keyType, out ITypeSymbol? valType)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (_dictTypes.TryGetValue(type, out var entry))
        {
            sortName = entry.SortName;
            id = int.Parse(sortName.Substring("Map_".Length));
            keyType = TypeArgumentAsUsed(type, 0, entry.KeyType);
            valType = TypeArgumentAsUsed(type, 1, entry.ValType);
            return true;
        }

        sortName = sort;
        id = 0;
        keyType = null;
        valType = null;
        return false;
    }

    /// <summary><c>ReadOnlySpan&lt;char&gt;</c> or <c>ReadOnlyMemory&lt;char&gt;</c>: modelled as a string that is never null.</summary>
    public static bool IsCharSpanOrMemory(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
        named.TypeArguments[0].SpecialType == SpecialType.System_Char &&
        Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition) is "System.ReadOnlySpan<T>" or "System.ReadOnlyMemory<T>";

    /// <summary>A <c>ReadOnlySpan&lt;T&gt;</c> or <c>ReadOnlyMemory&lt;T&gt;</c>, of char or not.</summary>
    public static bool IsSpanOrMemory(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
        Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition) is "System.ReadOnlySpan<T>" or "System.ReadOnlyMemory<T>";

    public static bool IsIndexType(ITypeSymbol? type) => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(type?.OriginalDefinition), "System.Index", StringComparison.Ordinal);

    public static bool IsRangeType(ITypeSymbol? type) => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(type?.OriginalDefinition), "System.Range", StringComparison.Ordinal);

    public bool TryGetSequenceInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? elemType) =>
        TryGetSequenceInfo(type, out sortName, out id, out elemType, out _);

    public bool TryGetSequenceInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? elemType, out bool isImmutableArray)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (_seqTypes.TryGetValue(type, out var entry))
        {
            sortName = entry.SortName;
            id = int.Parse(sortName.Substring("Seq_".Length));
            elemType = TypeArgumentAsUsed(type, 0, entry.ElemType);
            isImmutableArray = entry.IsImmutableArray;
            return true;
        }

        sortName = sort;
        id = 0;
        elemType = null;
        isImmutableArray = false;
        return false;
    }

    public bool TryGetSetInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? elemType)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (_setTypes.TryGetValue(type, out var entry))
        {
            sortName = entry.SortName;
            id = int.Parse(sortName.Substring("Set_".Length));
            elemType = TypeArgumentAsUsed(type, 0, entry.ElemType);
            return true;
        }

        sortName = sort;
        id = 0;
        elemType = null;
        return false;
    }

    /// <summary>An <c>ImmutableStack&lt;T&gt;</c> or <c>ImmutableQueue&lt;T&gt;</c> (#202).</summary>
    public bool TryGetStackQueueInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? elemType, out bool isQueue)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (_stackQueueTypes.TryGetValue(type, out var entry))
        {
            sortName = entry.SortName;
            id = int.Parse(sortName.Substring("Sq_".Length));
            elemType = TypeArgumentAsUsed(type, 0, entry.ElemType);
            isQueue = entry.IsQueue;
            return true;
        }

        sortName = sort;
        id = 0;
        elemType = null;
        isQueue = false;
        return false;
    }

    public bool TryGetNullableInfo(ITypeSymbol type, out string sortName, out int id, out ITypeSymbol? innerType)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        if (_optTypes.TryGetValue(type, out var entry))
        {
            sortName = entry.SortName;
            id = int.Parse(sortName.Substring("Opt_".Length));
            // The payload as this type has it, not as the construction the sort was first made for (#347): a sort is
            // shared by `S<Square>?` and `S<Square?>?`, so the first one's payload would say a part is not null that this
            // one's may hold.
            innerType = TypeArgumentAsUsed(type, 0, entry.InnerType);
            return true;
        }

        sortName = sort;
        id = 0;
        innerType = null;
        return false;
    }

    public string GetEmptySequenceTerm(ITypeSymbol type)
    {
        if (TryGetSequenceInfo(type, out var seqSort, out _, out var elemType, out var isImmArr))
        {
            var eSort = GetSort(elemType!);
            var defE = GetDefaultTerm(elemType!);
            return isImmArr
                ? $"(mk-{seqSort} ((as const (Array Int {eSort})) {defE}) 0 false)"
                : $"(mk-{seqSort} ((as const (Array Int {eSort})) {defE}) 0 {EmptyIdentity})";
        }

        return GetDefaultTerm(type);
    }

    /// <summary>
    /// The identity of the <c>Empty</c> instance of an <c>ImmutableList</c>, <c>ImmutableDictionary</c> or
    /// <c>ImmutableHashSet</c> (one object per type), and of the default value of their sorts. Every collection an
    /// operation builds gets a fresh identity instead (see <c>CfgSsaLowerer.NewCollectionIdentity</c>), which may or may
    /// not be the receiver's: .NET returns the receiver itself from some operations that change nothing.
    /// </summary>
    public const string EmptyIdentity = "0";

    /// <summary>
    /// A sequence value. An <c>ImmutableList</c> also takes its identity (<paramref name="identity"/>, required for it);
    /// an <c>ImmutableArray</c> its default flag.
    /// </summary>
    public string BuildSequenceTerm(string seqSort, string elemsArrayTerm, string countTerm, bool isImmutableArray, bool isDefault = false, string? identity = null) =>
        isImmutableArray
            ? $"(mk-{seqSort} {elemsArrayTerm} {countTerm} {(isDefault ? "true" : "false")})"
            : $"(mk-{seqSort} {elemsArrayTerm} {countTerm} {identity ?? throw new InvalidOperationException("An ImmutableList value needs its identity.")})";

    public string GetDefaultTerm(ITypeSymbol type)
    {
        type = Resolve(type);
        var sort = GetSort(type);
        // default(ReadOnlySpan<char>) is the empty span, not a null string.
        if (IsCharSpanOrMemory(type)) return "(str-val \"\")";
        switch (sort)
        {
            case "Bool": return "false";
            case "Int": return "0";
            case "Real": return "0.0";
            case SmtFloat.Double: return SmtFloat.PositiveZero(SmtFloat.Double);
            case SmtFloat.Single: return SmtFloat.PositiveZero(SmtFloat.Single);
            case SmtFloat.Half: return SmtFloat.PositiveZero(SmtFloat.Half);
            case "(_ BitVec 32)": return "(_ bv0 32)";
            case "(_ BitVec 64)": return "(_ bv0 64)";
            case "VerStr": return "str-null";
            case "VerDateTimeOffset": return "(mk-VerDateTimeOffset 0 0)";
            case "VerRange": return "(mk-VerRange 0 0)";
        }

        if (TryGetNullableInfo(type, out _, out var optId, out _))
        {
            return $"opt-none-{optId}";
        }

        if (TryGetDictionaryInfo(type, out var mapSort, out _, out var kType, out var vType))
        {
            var kSort = GetSort(kType!);
            var vSort = GetSort(vType!);
            var defV = GetDefaultTerm(vType!);
            // Empty (and Create()) uses the default comparers.
            return $"(mk-{mapSort} ((as const (Array {kSort} {vSort})) {defV}) ((as const (Array {kSort} Bool)) false) 0 {EmptyIdentity} true true)";
        }

        if (TryGetSequenceInfo(type, out var seqSort, out _, out var elemType, out var isImmArr))
        {
            var eSort = GetSort(elemType!);
            var defE = GetDefaultTerm(elemType!);
            return isImmArr
                ? $"(mk-{seqSort} ((as const (Array Int {eSort})) {defE}) 0 true)"
                : $"(mk-{seqSort} ((as const (Array Int {eSort})) {defE}) 0 {EmptyIdentity})";
        }

        if (TryGetSetInfo(type, out var setSort, out _, out var setElem))
        {
            var eSort = GetSort(setElem!);
            return $"(mk-{setSort} ((as const (Array {eSort} Bool)) false) 0 {EmptyIdentity} true)";
        }

        if (TryGetStackQueueInfo(type, out var sqSort, out _, out var sqElem, out _))
        {
            return $"(mk-{sqSort} ((as const (Array Int {GetSort(sqElem!)})) {GetDefaultTerm(sqElem!)}) 0)";
        }

        if (_compositesBySort.TryGetValue(sort, out var comp))
        {
            // The default of a reference type is null.
            if (comp.NullConstructorName is { } nullCtor)
            {
                return nullCtor;
            }

            if (comp.Fields.Count == 0)
            {
                return comp.ConstructorName;
            }

            // Cycle guard: a type that reaches itself through its fields has Int-sorted back edges (see GetSort), so those
            // take "0"; the visited set is a second line of defence against any other way of looping.
            if (!_defaultInProgress.Add(sort))
            {
                return "0";
            }

            try
            {
                var args = string.Join(" ", comp.Fields.Select((f, i) =>
                    i < comp.FieldSorts.Count && comp.FieldSorts[i] == "Int" && GetSort(f.Type) != "Int"
                        ? "0"
                        : GetDefaultTerm(f.Type)));
                return $"({comp.ConstructorName} {args})";
            }
            finally
            {
                _defaultInProgress.Remove(sort);
            }
        }

        return "0";
    }

    public static bool TryGetConstrainedUnderlying(ITypeSymbol type, out ITypeSymbol? underlying) =>
        TryGetConstrainedUnderlying(type, out underlying, out _);

    public static bool TryGetConstrainedUnderlying(ITypeSymbol type, out ITypeSymbol? underlying, out string? description)
    {
        if (type is INamedTypeSymbol named)
        {
            foreach (var attr in named.GetAttributes())
            {
                if (attr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } ac)
                {
                    var defName = Verifiable.Shared.CheckedCodeRules.ContractsName(ac.ConstructedFrom);
                    if (defName is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>")
                    {
                        underlying = ac.TypeArguments[0];
                        description = attr.ConstructorArguments.Length >= 1
                            ? attr.ConstructorArguments[0].Value as string
                            : null;
                        return true;
                    }
                }
            }
        }

        underlying = null;
        description = null;
        return false;
    }

    public static bool TryGetIsValidMethod(ITypeSymbol type, out IMethodSymbol? method)
    {
        if (TryGetConstrainedUnderlying(type, out var underlying) && type is INamedTypeSymbol named)
        {
            foreach (var m in named.GetMembers("IsValid").OfType<IMethodSymbol>())
            {
                if (m.IsStatic &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, underlying))
                {
                    method = m;
                    return true;
                }
            }
        }

        method = null;
        return false;
    }

    public static string? GetInvariantDescription(ISymbol symbol)
    {
        var attr = symbol.GetAttributes().FirstOrDefault(a =>
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), VerifiableSymbolHelpers.InvariantAttr, StringComparison.Ordinal));
        return attr is { ConstructorArguments.Length: >= 1 } ? attr.ConstructorArguments[0].Value as string : null;
    }

    public static IReadOnlyList<ISymbol> GetInvariantMembers(ITypeSymbol type)
    {
        var list = new List<ISymbol>();
        if (type is not INamedTypeSymbol named)
        {
            return list;
        }

        var stack = new Stack<INamedTypeSymbol>();
        for (var cur = named; cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType; cur = cur.BaseType)
        {
            stack.Push(cur);
        }

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            foreach (var m in cur.GetMembers().OfType<IMethodSymbol>())
            {
                if (!m.IsStatic &&
                    m.MethodKind == MethodKind.Ordinary &&
                    m.Parameters.Length == 0 &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    VerifiableSymbolHelpers.HasAttribute(m, VerifiableSymbolHelpers.InvariantAttr))
                {
                    list.Add(m);
                }
            }

            foreach (var p in cur.GetMembers().OfType<IPropertySymbol>())
            {
                if (!p.IsStatic &&
                    !p.IsIndexer &&
                    p.Type.SpecialType == SpecialType.System_Boolean &&
                    VerifiableSymbolHelpers.HasAttribute(p, VerifiableSymbolHelpers.InvariantAttr))
                {
                    list.Add(p);
                }
            }
        }

        return list;
    }

    public static bool HasAnyInvariants(ITypeSymbol type, HashSet<ITypeSymbol>? visited = null)
    {
        visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
        {
            return false;
        }

        if (TryGetConstrainedUnderlying(type, out _))
        {
            return true;
        }

        if (GetInvariantMembers(type).Count > 0)
        {
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            // Generic types (`Box<PosInt>`, tuples) and plain fields count too (#145).
            foreach (var prop in named.GetMembers().OfType<IPropertySymbol>())
            {
                if (!prop.IsStatic && !prop.IsIndexer && prop.Name != "EqualityContract" &&
                    HasAnyInvariants(prop.Type, visited))
                {
                    return true;
                }
            }

            foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
            {
                if (!field.IsStatic && field.AssociatedSymbol is null && HasAnyInvariants(field.Type, visited))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool HasAnyNonDefaultImmutableArray(ITypeSymbol type, bool globalNonDefault, HashSet<ITypeSymbol>? visited = null)
    {
        visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
        {
            return false;
        }

        if (VerifiableSymbolHelpers.IsImmutableArrayType(type))
        {
            return globalNonDefault;
        }

        if (type is INamedTypeSymbol named)
        {
            if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
                named.TypeArguments.Length == 2)
            {
                return HasAnyNonDefaultImmutableArray(named.TypeArguments[0], globalNonDefault, visited);
            }

            if (!named.IsGenericType)
            {
                foreach (var prop in named.GetMembers().OfType<IPropertySymbol>())
                {
                    if (!prop.IsStatic && !prop.IsIndexer && prop.Name != "EqualityContract" &&
                        (VerifiableSymbolHelpers.IsNonDefaultMember(prop, named, globalNonDefault) ||
                         HasAnyNonDefaultImmutableArray(prop.Type, globalNonDefault, visited)))
                    {
                        return true;
                    }
                }

                foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
                {
                    if (!field.IsStatic && !field.IsImplicitlyDeclared && field.AssociatedSymbol is null &&
                        (VerifiableSymbolHelpers.IsNonDefaultMember(field, named, globalNonDefault) ||
                         HasAnyNonDefaultImmutableArray(field.Type, globalNonDefault, visited)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static bool TryExtractSingleReturnOperation(
        Compilation compilation,
        ISymbol member,
        out IParameterSymbol? parameterSymbol,
        out IOperation? returnOp,
        bool allowLeadingContracts = false) =>
        TryExtractSingleReturnOperation(compilation, member, out parameterSymbol, out returnOp, out _, allowLeadingContracts);

    public static bool TryExtractSingleReturnOperation(
        Compilation compilation,
        ISymbol member,
        out IParameterSymbol? parameterSymbol,
        out IOperation? returnOp,
        out IMethodSymbol? stubMethod,
        bool allowLeadingContracts = false)
    {
        var syntaxMember = member is IMethodSymbol { PartialImplementationPart: { } partialImpl }
            ? (ISymbol)partialImpl
            : member;
        parameterSymbol = syntaxMember is IMethodSymbol ms && ms.Parameters.Length == 1 ? ms.Parameters[0] : null;
        stubMethod = null;

        foreach (var synRef in syntaxMember.DeclaringSyntaxReferences)
        {
            var syn = synRef.GetSyntax();
            if (!compilation.SyntaxTrees.Contains(syn.SyntaxTree))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(syn.SyntaxTree);
            if (syn is BaseMethodDeclarationSyntax md && (md is MethodDeclarationSyntax || md is OperatorDeclarationSyntax))
            {
                if (MethodReturn(md, model, allowLeadingContracts) is { } methodReturn)
                {
                    returnOp = methodReturn;
                    stubMethod = !SymbolEqualityComparer.Default.Equals(syntaxMember, member) ? syntaxMember as IMethodSymbol : null;
                    return true;
                }
            }
            else if (IndexerGetterReturn(syn, model, allowLeadingContracts) is { } indexerReturn)
            {
                returnOp = indexerReturn;
                return true;
            }
            else if (syn is PropertyDeclarationSyntax pd && PropertyGetterReturn(pd, model) is { } propertyReturn)
            {
                returnOp = propertyReturn;
                return true;
            }
        }

        if (CrossAssemblyContractCache.TryGetBodyOperation(compilation, member, out var extParam, out var extOp, out var extStub))
        {
            parameterSymbol = extParam ?? parameterSymbol;
            returnOp = extOp;
            stubMethod = extStub;
            return returnOp is not null;
        }

        returnOp = null;
        return false;
    }

    /// <summary>
    /// What a method or operator returns: its expression body, or a block of one <see langword="return"/> (after leading
    /// contracts, when <paramref name="allowLeadingContracts"/>). Null when the body is anything else.
    /// </summary>
    private static IOperation? MethodReturn(BaseMethodDeclarationSyntax md, SemanticModel model, bool allowLeadingContracts)
    {
        if (md.ExpressionBody is { } arrow && ArrowReturn(arrow, model) is { } arrowReturn)
        {
            return arrowReturn;
        }

        var statements = md.Body is { } body ? Statements(body) : [];
        return statements.Count > 0 &&
               statements[statements.Count - 1] is ReturnStatementSyntax ret &&
               (statements.Count == 1 || (allowLeadingContracts && statements.Take(statements.Count - 1).All(s => IsLeadingContract(s, model)))) &&
               model.GetOperation(ret) is IReturnOperation returnOperation
            ? returnOperation.ReturnedValue
            : null;
    }

    /// <summary>
    /// What the getter of an indexer returns (#271), from the getter method's own declaration: <c>this[int i] =&gt; e</c>,
    /// <c>get =&gt; e</c>, or a <c>get</c> block of one <see langword="return"/> (after leading contracts, when
    /// <paramref name="allowLeadingContracts"/>). Its parameter references are the getter's, which a call binds to the
    /// arguments. Null for any other declaration. The value is the returned one, with C#'s conversion to the indexer's type
    /// (<see cref="ArrowReturn"/>).
    /// </summary>
    private static IOperation? IndexerGetterReturn(SyntaxNode syn, SemanticModel model, bool allowLeadingContracts) => syn switch
    {
        ArrowExpressionClauseSyntax { Parent: IndexerDeclarationSyntax } arrow => ArrowReturn(arrow, model),
        AccessorDeclarationSyntax { Parent.Parent: IndexerDeclarationSyntax, ExpressionBody: { } getArrow } getter
            when getter.IsKind(SyntaxKind.GetAccessorDeclaration) => ArrowReturn(getArrow, model),
        AccessorDeclarationSyntax { Parent.Parent: IndexerDeclarationSyntax, Body: { } body } getter
            when getter.IsKind(SyntaxKind.GetAccessorDeclaration) && Statements(body) is { Count: > 0 } statements &&
                 statements[statements.Count - 1] is ReturnStatementSyntax returned &&
                 statements.Take(statements.Count - 1).All(statement => allowLeadingContracts && IsLeadingContract(statement, model)) =>
            StatementReturn(returned, model),
        _ => null,
    };

    /// <summary>
    /// What a property's getter returns: its expression body, <c>get =&gt; e</c>, or a <c>get</c> block of one
    /// <see langword="return"/>, with C#'s conversion to the property's type (#304, <see cref="ArrowReturn"/>).
    /// </summary>
    private static IOperation? PropertyGetterReturn(PropertyDeclarationSyntax pd, SemanticModel model)
    {
        if (pd.ExpressionBody is { } arrow)
        {
            return ArrowReturn(arrow, model);
        }

        var getter = pd.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        if (getter?.ExpressionBody is { } getArrow)
        {
            return ArrowReturn(getArrow, model);
        }

        return getter?.Body is { } getBody && Statements(getBody) is { Count: 1 } statements && statements[0] is ReturnStatementSyntax returned
            ? StatementReturn(returned, model)
            : null;
    }

    /// <summary>
    /// The statements of <paramref name="body"/> after its entry guard call (#323), which checks at run time what the proof
    /// assumes and changes nothing the body computes.
    /// </summary>
    private static List<StatementSyntax> Statements(BlockSyntax body) =>
        Verifiable.Shared.LeadingContractBlock.StatementsAfterEntryGuard(body).ToList();

    /// <summary>
    /// The value an expression body returns, as the member returns it: <see cref="IReturnOperation.ReturnedValue"/>, which
    /// holds C#'s implicit conversion to the member's type (a widening, a nullable wrapping, a user-defined operator). The bare
    /// expression does not (#304: <c>long L =&gt; N</c> was read as the <see langword="int"/> N, and a hand-written
    /// <c>implicit operator long</c> was skipped). Null when the body is not one returned value.
    /// </summary>
    private static IOperation? ArrowReturn(ArrowExpressionClauseSyntax arrow, SemanticModel model) =>
        model.GetOperation(arrow) is IBlockOperation block ? block.Operations.OfType<IReturnOperation>().SingleOrDefault()?.ReturnedValue : null;

    /// <summary>The value a <see langword="return"/> statement returns, with C#'s conversion to the member's type (<see cref="ArrowReturn"/>).</summary>
    private static IOperation? StatementReturn(ReturnStatementSyntax ret, SemanticModel model) =>
        (model.GetOperation(ret) as IReturnOperation)?.ReturnedValue;

    /// <summary>A statement that is a <c>Spec.Requires</c>, <c>RequiresWhen</c>, <c>Ensures</c> or <c>EnsuresWhen</c> call.</summary>
    private static bool IsLeadingContract(StatementSyntax statement, SemanticModel model) =>
        statement is ExpressionStatementSyntax stmt &&
        model.GetOperation(stmt.Expression) is IInvocationOperation inv &&
        (VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "Requires") ||
         VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "RequiresWhen") ||
         VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "Ensures") ||
         VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "EnsuresWhen"));

    private List<SmtFieldInfo> ExtractStoredFields(INamedTypeSymbol symbol, string dtSort)
    {
        var fields = new List<SmtFieldInfo>();

        if (symbol.IsTupleType)
        {
            foreach (var elem in symbol.TupleElements)
            {
                var name = elem.Name;
                fields.Add(new SmtFieldInfo(name, elem.Type, $"f_{dtSort}_{SymbolPart(name)}"));
            }
            return fields;
        }

        if (TryGetConstrainedUnderlying(symbol, out var underlying))
        {
            fields.Add(new SmtFieldInfo("Value", underlying!, $"f_{dtSort}_Value"));
            return fields;
        }

        var fullOrig = Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(symbol);
        if (fullOrig == "Verifiable.Contracts.Result<T, TError>")
        {
            var tArg = symbol.TypeArguments[0];
            var eArg = symbol.TypeArguments[1];
            fields.Add(new SmtFieldInfo("IsSuccess", symbol.GetMembers("IsSuccess").OfType<IPropertySymbol>().First().Type, $"f_{dtSort}_IsSuccess"));
            fields.Add(new SmtFieldInfo("Value", tArg, $"f_{dtSort}_Value"));
            fields.Add(new SmtFieldInfo("Error", eArg, $"f_{dtSort}_Error"));
            return fields;
        }

        var hierarchy = new Stack<INamedTypeSymbol>();
        for (var cur = symbol;
             cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType;
             cur = cur.BaseType)
        {
            hierarchy.Push(cur);
        }

        // Every stored member has a slot of its own, also when a member of a base type has its name (#249): a member hidden
        // with `new`, an overridden auto-property and a private field of the same name each have their own storage, and
        // C# reads the one the compiler bound. Before #249 the first member of each name took the slot of all of them.
        var accessors = new HashSet<string>(StringComparer.Ordinal);
        string Accessor(INamedTypeSymbol owner, string name)
        {
            var accessor = $"f_{dtSort}_{SymbolPart(name)}";
            if (accessors.Add(accessor)) return accessor;
            // A member declared again: the accessor names its declaring type too ('$' is in no C# identifier, so this is no
            // other member's accessor).
            for (var i = 1; ; i++)
            {
                accessor = $"f_{dtSort}_{SymbolPart(owner.Name)}${i}_{SymbolPart(name)}";
                if (accessors.Add(accessor)) return accessor;
            }
        }

        while (hierarchy.Count > 0)
        {
            var cur = hierarchy.Pop();
            var (capturedParams, primaryMutated) = InitializerProjection.AnalyzePrimaryConstructor(cur);
            var hasPrimary = InitializerProjection.PrimaryConstructorDeclaration(cur) is not null;
            var ctorParamNames = new HashSet<string>(
                cur.InstanceConstructors
                    .Where(c => !IsCopyConstructor(cur, c) && !(hasPrimary && InitializerProjection.IsPrimaryNonRecordConstructor(c)))
                    .SelectMany(c => c.Parameters)
                    .Select(p => p.Name),
                StringComparer.OrdinalIgnoreCase);

            var props = cur.GetMembers()
                .OfType<IPropertySymbol>()
                .Where(p => !p.IsStatic &&
                            !p.IsIndexer &&
                            p.Name != "EqualityContract" &&
                            !VerifiableSymbolHelpers.HasAttribute(p, VerifiableSymbolHelpers.GhostAttr) &&
                            !VerifiableSymbolHelpers.HasAttribute(p, VerifiableSymbolHelpers.InvariantAttr))
                .ToList();

            foreach (var p in props)
            {
                // An abstract property has no storage: what is read is its override's.
                if (!p.IsAbstract && IsStoredProperty(p, ctorParamNames))
                {
                    var isNonDefault = VerifiableSymbolHelpers.IsNonDefaultMember(p, cur, globalNonDefault: false);
                    fields.Add(new SmtFieldInfo(p.Name, p.Type, Accessor(cur, p.Name), isNonDefault) { Member = p });
                }
            }

            if (!primaryMutated)
            {
                // A parameter of a class's or struct's primary constructor that members read is stored state: a field.
                foreach (var cp in capturedParams)
                {
                    var fname = InitializerProjection.CapturedFieldPrefix + cp.Name;
                    fields.Add(new SmtFieldInfo(fname, cp.Type, Accessor(cur, fname)) { Member = cp });
                }
            }

            foreach (var f in cur.GetMembers().OfType<IFieldSymbol>())
            {
                // A field of a struct read from metadata with a compiler-written name (`<X>k__BackingField`) is the
                // storage of a property that is already a field here, not a second field.
                if (!f.IsStatic && !f.IsImplicitlyDeclared && f.AssociatedSymbol is null &&
                    (f.CanBeReferencedByName || f.DeclaringSyntaxReferences.Length > 0) &&
                    !VerifiableSymbolHelpers.HasAttribute(f, VerifiableSymbolHelpers.GhostAttr))
                {
                    var isNonDefault = VerifiableSymbolHelpers.IsNonDefaultMember(f, cur, globalNonDefault: false);
                    fields.Add(new SmtFieldInfo(f.Name, f.Type, Accessor(cur, f.Name), isNonDefault) { Member = f });
                }
            }
        }

        return fields;
    }

    private static bool IsCopyConstructor(INamedTypeSymbol type, IMethodSymbol ctor) =>
        ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type);

    private static bool IsStoredProperty(IPropertySymbol prop, ISet<string> ctorParamNames)
    {
        // A partial property's defining part (`int X { get; init; }`) looks like an auto-property, but the accessors that
        // run are its implementing part's (`get => 7; init { }`), which this cannot tell from a store (#252). It is
        // computed: a read runs its getter, an assignment is refused, and the storage its implementation may have (the
        // `field` keyword) is not held by the model, so equality on the type is refused (StructuralModel).
        if (VerifiableSymbolHelpers.IsPartialMember(prop))
        {
            return false;
        }

        if (prop.DeclaringSyntaxReferences.Length == 0)
        {
            return IsCompilerStoredMetadataProperty(prop);
        }

        foreach (var synRef in prop.DeclaringSyntaxReferences)
        {
            var syn = synRef.GetSyntax();
            if (syn is ParameterSyntax)
            {
                return true;
            }

            if (syn is PropertyDeclarationSyntax pd)
            {
                if (pd.ExpressionBody is not null)
                {
                    return false;
                }

                if (pd.AccessorList is not null)
                {
                    var getter = pd.AccessorList.Accessors.FirstOrDefault(a => a.Keyword.Text == "get");
                    if (getter is not null && getter.Body is null && getter.ExpressionBody is null)
                    {
                        return true;
                    }
                    return false;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A property read from metadata is a stored field only when the compiler wrote its accessors: an auto-property or
    /// a positional record property, which its assembly records as written by the compiler (#107, #250; not
    /// <c>[CompilerGenerated]</c>, which anyone can write). A
    /// hand-written getter (an expression body, a block, a field-backed or <c>field</c>-keyword property) is computed
    /// code the model cannot see, unless its assembly exported the body. A virtual or abstract one may be overridden by
    /// a computed property in a type derived elsewhere, so it is not a field either.
    /// </summary>
    private static bool IsCompilerStoredMetadataProperty(IPropertySymbol prop)
    {
        if (prop.GetMethod is not { } getter ||
            prop.IsAbstract ||
            ((prop.IsVirtual || prop.IsOverride) && !prop.IsSealed && !prop.ContainingType.IsSealed && !prop.ContainingType.IsValueType) ||
            CrossAssemblyContractCache.HasExportedBodyMetadata(prop))
        {
            return false;
        }

        return Verifiable.Shared.CheckedCodeRules.IsRecordedCompilerWritten(getter) &&
            (prop.SetMethod is null || Verifiable.Shared.CheckedCodeRules.IsRecordedCompilerWritten(prop.SetMethod));
    }

    private string Cache(ITypeSymbol type, string sort)
    {
        _sortCache[type] = sort;
        return sort;
    }

    /// <summary>
    /// Writes a C# name as part of an SMT-LIB symbol. ASCII letters, digits and <c>_</c> are kept; every other
    /// UTF-16 code unit becomes <c>$</c> and four hex digits. Z3 rejects non-ASCII symbol characters, and the
    /// mapping is one-to-one (no C# identifier contains <c>$</c>), so two different names can never share a
    /// symbol, as <c>a_b</c> and <c>a‿b</c> did when every other character became <c>_</c>.
    /// </summary>
    public static string SymbolPart(string raw)
    {
        if (raw.Length == 0)
        {
            return "$";
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('$').Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Writes a name as part of a C# identifier (for generated source), replacing anything else with <c>_</c>.
    /// Not one-to-one; use <see cref="SymbolPart"/> for SMT symbols.
    /// </summary>
    public static string SanitizeName(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        }
        return sb.Length == 0 ? "T" : sb.ToString();
    }
}
