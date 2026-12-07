using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Bcl;

// The manifest of the .NET (BCL) members the analyzers model (#131, step A1). Every trust decision about a framework member
// outside the lowerer reads it through BclTrust.cs (A3): the gatekeeper, static initialization, the severity hint and the
// generator's projections. The tests (tests/Verifiable.Analyzers.Tests/Bcl/) check it against what the analyzers do.
// A2 to A4 move the decisions that are repeated today (see docs/internal/bcl-trust-inventory.md) onto it.
//
// The file is also linked into Verifiable.Generators, as GeneratorOutputMarker.cs is: it uses only Roslyn symbol APIs and
// the netstandard2.0 library, and no records (this project has no IsExternalInit there).

/// <summary>Where a manifest member may be used.</summary>
internal enum BclUse
{
    /// <summary>In verified code only: the model needs a fresh value or an obligation, which a specification cannot carry (see <see cref="BclModel.Opaque"/>).</summary>
    Code,

    /// <summary>In specifications only.</summary>
    Spec,

    /// <summary>In verified code and in specifications.</summary>
    Both,
}

/// <summary>The obligation the lowerer emits for a throw (the <c>kind</c> of its proof obligation).</summary>
internal enum BclObligationKind
{
    /// <summary>The lowerer emits nothing for this throw: the member can throw and the proof does not check it. A soundness gap, listed so it can be closed.</summary>
    None,

    /// <summary>A <c>Precondition</c> obligation: a null receiver or argument, a state the call requires, a value that must not be NaN, <c>min &lt;= max</c>.</summary>
    Precondition,

    /// <summary>An <c>Overflow</c> obligation: the result does not fit its type, or leaves the calendar range.</summary>
    Overflow,

    /// <summary>A <c>DivisionByZero</c> obligation.</summary>
    DivisionByZero,

    /// <summary>A <c>CollectionBounds</c> obligation: an index or key that must exist, a default <c>ImmutableArray</c>, a duplicate key.</summary>
    CollectionBounds,

    /// <summary>
    /// No obligation, because the model refuses (VER101) the arguments that would throw: the member is only modelled for
    /// constants that do not throw (see <see cref="BclEntry.ArgumentGate"/>).
    /// </summary>
    Gate,
}

/// <summary>
/// Which lowering models a member. Grouped by the existing <c>TryLowerX</c> method or translator case, so that each value
/// can be mapped to one handler (A2). The comment on each value names that code today.
/// </summary>
internal enum BclModel
{
    /// <summary>A member that is total (never throws) and has no model of its own: the call is a fresh value of its type, on purpose (<c>VerifiableSymbolHelpers.TotalUnmodelledFrameworkMembers</c>, and the properties and fields that fall to <c>sprop</c>, <c>prop</c> and <c>fld</c>).</summary>
    Opaque,

    // ---- construction and fields
    /// <summary><c>new S()</c> of a framework struct: its all-zero value (<c>IsModelledFrameworkConstruction</c>, <c>LowerObjectCreation</c>).</summary>
    DefaultConstruction,
    /// <summary>Tuple and <c>KeyValuePair</c> constructors (<c>IsModelledTupleConstructor</c>).</summary>
    CompositeConstruction,
    /// <summary><c>ValueTuple</c> fields <c>Item1..</c> (composite field read, <c>LowerFieldReference</c>).</summary>
    TupleItem,
    /// <summary><c>Guid.Empty</c> (<c>LowerFieldReference</c>).</summary>
    GuidEmpty,
    /// <summary><c>Nullable&lt;T&gt;</c>: <c>HasValue</c>, <c>Value</c>, the conversions and the constructors (<c>LowerPropertyReference</c>, <c>LowerInvocation</c>, <c>LowerObjectCreation</c>).</summary>
    NullableOperation,

    // ---- strings
    /// <summary>The string methods of <c>StringIntrinsics.Classify</c> (<c>TryLowerStringIntrinsic</c>, <c>Smt/CfgSsaLowerer.Strings.cs</c>), and <c>char.ToString()</c>.</summary>
    StringIntrinsic,
    /// <summary><c>string.Length</c> (<c>ContractExpressionTranslator.TryTranslateMemberOnReceiver</c>).</summary>
    StringLength,
    /// <summary><c>==</c> and <c>!=</c> on strings (<c>LowerBinaryOperator</c>).</summary>
    StringEquality,
    /// <summary>The implicit conversion of a string to <c>ReadOnlySpan&lt;char&gt;</c>.</summary>
    StringConversion,
    /// <summary><c>Regex.IsMatch</c> (<c>TryLowerRegexIsMatch</c>, <c>Smt/RegexModel.cs</c>).</summary>
    RegexIsMatch,
    /// <summary>The indexer <c>s[i]</c> of a string (<c>LowerStringIndexerMember</c>, <c>Smt/CfgSsaLowerer.Strings.cs</c>, #201).</summary>
    StringIndexer,
    /// <summary><c>string.Empty</c>: the string <c>""</c> (<c>LowerStringEmptyMember</c>, #201).</summary>
    StringEmpty,
    /// <summary>The char classification and invariant casing members (<c>LowerCharIntrinsicMember</c>, <c>Smt/CfgSsaLowerer.Chars.cs</c>, #201).</summary>
    CharIntrinsic,
    /// <summary><c>TryParse</c> with the invariant culture and an <c>out</c> local (<c>LowerInvariantParseMember</c>, <c>Smt/CfgSsaLowerer.Parsing.cs</c>, #201).</summary>
    InvariantParse,
    /// <summary>Culture-invariant <c>ToString</c> formatting (<c>LowerInvariantFormatMember</c>, <c>Smt/CfgSsaLowerer.Formatting.cs</c>, #227).</summary>
    InvariantFormat,

    // ---- integers and the numeric helpers shared with decimal
    /// <summary><c>Abs</c> on the integers and on decimal (<c>LowerInvocation</c>, step 8).</summary>
    NumericAbs,
    /// <summary><c>Min</c> and <c>Max</c> on the integers and on decimal (<c>LowerInvocation</c>, step 8).</summary>
    NumericMinMax,
    /// <summary><c>Clamp</c> and <c>Sign</c> on the integers and on decimal (<c>TryLowerMathWidthIntrinsic</c>).</summary>
    NumericClampSign,
    /// <summary><c>Math.DivRem(a, b)</c> (<c>TryLowerDivRem</c>).</summary>
    IntegerDivRem,
    /// <summary><c>BitOperations</c> (<c>PopCount</c>, <c>LeadingZeroCount</c>, <c>TrailingZeroCount</c>, <c>RotateLeft</c>, <c>RotateRight</c>, <c>Log2</c>, <c>IsPow2</c>, <c>RoundUpToPowerOf2</c>) and the same helpers on <c>int</c>, <c>uint</c>, <c>long</c>, <c>ulong</c>, <c>nint</c>, <c>nuint</c>, with <c>IsEvenInteger</c>, <c>IsOddInteger</c> and <c>CopySign</c> (<c>LowerIntegerBitOperation</c>, <c>Smt/CfgSsaLowerer.BitOperations.cs</c>, #199).</summary>
    IntegerBitOperation,
    /// <summary><c>Math.BigMul</c> and the <c>BigMul</c> of <c>int</c>, <c>uint</c>, <c>long</c>, <c>ulong</c>: the exact product, or its halves (<c>LowerIntegerBigMul</c>, #199).</summary>
    IntegerBigMul,
    /// <summary><c>nint.MaxValue</c>, <c>nint.MinValue</c>, <c>nuint.MaxValue</c>, <c>nuint.MinValue</c> and <c>Size</c>: the process's limits, 32 or 64 bits (<c>LowerNativeIntegerLimit</c>, #194).</summary>
    NativeIntegerLimit,
    /// <summary>The checked explicit conversions of <c>Int128</c>, <c>UInt128</c> and <c>Half</c> (<c>TryLowerIntegralOrEnumConversion</c>, <c>TryLowerRealToIntegral</c>).</summary>
    CheckedConversion,
    /// <summary>The constants, operators, conversions and <c>Equals</c> of <c>Int128</c> and <c>UInt128</c> (<c>LowerWideIntegerMember</c>, <c>Smt/CfgSsaLowerer.WideIntegers.cs</c>).</summary>
    WideInteger,

    // ---- double, float, Math and MathF
    /// <summary>The members of <c>double</c>, <c>float</c>, <c>Math</c> and <c>MathF</c> on floating point, and <c>Equals</c> and <c>CompareTo</c> of <c>System.Half</c> (<c>TryLowerFloatIntrinsic</c>).</summary>
    FloatIntrinsic,
    /// <summary>The comparison operators of <c>double</c>, <c>float</c> and <c>System.Half</c> (<c>LowerFloatOperator</c>).</summary>
    FloatOperator,

    // ---- System.Half (IEEE binary16, #194)
    /// <summary>Half <c>+ - * / %</c>, <c>++</c>, <c>--</c> and unary <c>-</c> and <c>+</c> (<c>LowerHalfArithmetic</c>, <c>Smt/CfgSsaLowerer.Half.cs</c>).</summary>
    HalfArithmetic,
    /// <summary>The conversions of Half to and from double, float, decimal and the integers, checked and unchecked (<c>LowerHalfConversion</c>).</summary>
    HalfConversion,

    // ---- decimal
    /// <summary><c>decimal</c> <c>+ - * / %</c>, <c>++</c>, <c>--</c> and the <c>Add</c>, <c>Subtract</c>, <c>Multiply</c>, <c>Divide</c>, <c>Remainder</c> methods (<c>LowerBinaryOperator</c>, <c>DecimalResult</c>).</summary>
    DecimalArithmetic,
    /// <summary>The comparison and unary operators of <c>decimal</c> (<c>LowerBinaryOperator</c>).</summary>
    DecimalOperator,
    /// <summary><c>decimal</c> and <c>Math</c> rounding: <c>Round</c>, <c>Truncate</c>, <c>Floor</c>, <c>Ceiling</c> (<c>TryLowerDecimalRounding</c>).</summary>
    DecimalRounding,
    /// <summary>The conversions between <c>decimal</c> and the integers, <c>double</c> and <c>float</c> (<c>TryLowerRealToIntegral</c>, <c>TryLowerFloatDecimalConversion</c>).</summary>
    DecimalConversion,

    // ---- equality and ordering of framework structs
    /// <summary><c>Equals</c>, <c>==</c> and <c>!=</c> of <c>Guid</c>, <c>ValueTuple</c> and the like (structural equality: <c>LowerBinaryOperator</c>, the framework <c>Equals</c> case of <c>LowerInvocation</c>).</summary>
    StructEquality,
    /// <summary><c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c> of <c>Guid</c> and <c>TimeOnly</c> (<c>LowerBinaryOperator</c>).</summary>
    StructOrdering,
    /// <summary><c>EqualityComparer&lt;T&gt;.Default.Equals(a, b)</c> where the <c>Equals</c> of <c>T</c> (resolved in expanded generic code) is modelled (<c>LowerDefaultEqualityMember</c>, <c>Smt/CfgSsaLowerer.GenericEquality.cs</c>, #228).</summary>
    DefaultEquality,

    // ---- calendar types
    /// <summary>The constructors of <c>DateOnly</c>, <c>DateTime</c>, <c>DateTimeOffset</c> and <c>TimeSpan</c> (<c>TryLowerCalendarObjectCreation</c>).</summary>
    CalendarConstruction,
    /// <summary>The static members <c>MinValue</c>, <c>MaxValue</c>, <c>UnixEpoch</c>, <c>Zero</c> (<c>TryLowerCalendarStaticMember</c>).</summary>
    CalendarStaticMember,
    /// <summary>The instance properties (<c>Ticks</c>, <c>DayNumber</c>, <c>TotalDays</c>, ...) (<c>ResolveMemberAccess</c>, <c>ContractExpressionTranslator</c>).</summary>
    CalendarProperty,
    /// <summary><c>Equals</c>, <c>CompareTo</c> and the comparison operators of the calendar types (<c>TryLowerCalendarInvocation</c>, <c>TryLowerCalendarBinaryOperator</c>).</summary>
    CalendarComparison,
    /// <summary>The arithmetic of the calendar types: <c>Add*</c>, <c>Subtract</c>, <c>From*</c>, <c>Negate</c>, <c>Duration</c>, <c>+</c>, <c>-</c>, <c>ToUnixTime*</c> (<c>TryLowerCalendarInvocation</c>, <c>TryLowerCalendarBinaryOperator</c>).</summary>
    CalendarArithmetic,
    /// <summary>The implicit conversion of <c>DateTime</c> to <c>DateTimeOffset</c>.</summary>
    CalendarConversion,

    // ---- System.Collections.Immutable
    /// <summary>The <c>Empty</c> static of an immutable collection (<c>LowerFieldReference</c>, <c>LowerPropertyReference</c>).</summary>
    ImmutableEmpty,
    /// <summary><c>ImmutableArray.Create</c>, <c>ImmutableList.Create</c> with the items written out (<c>LowerInvocation</c>, step 0d).</summary>
    ImmutableCreate,
    /// <summary><c>Add</c>, <c>SetItem</c>, <c>RemoveAt</c>, <c>Insert</c> of <c>ImmutableList</c> and <c>ImmutableArray</c> (<c>LowerInvocation</c>, step 4).</summary>
    ImmutableSequenceUpdate,
    /// <summary><c>Length</c>, <c>Count</c>, <c>IsEmpty</c>, <c>IsDefault</c>, <c>IsDefaultOrEmpty</c> of an immutable sequence (<c>ResolveMemberAccess</c>).</summary>
    ImmutableSequenceProperty,
    /// <summary>The indexers of <c>ImmutableArray</c>, <c>ImmutableList</c> and <c>ImmutableDictionary</c> (<c>LowerPropertyReference</c>).</summary>
    ImmutableIndexer,
    /// <summary><c>ContainsKey</c>, <c>Add</c>, <c>SetItem</c>, <c>Remove</c>, <c>Count</c> of <c>ImmutableDictionary</c> (<c>LowerInvocation</c>, step 3).</summary>
    ImmutableDictionaryOperation,
    /// <summary><c>Contains</c>, <c>Add</c>, <c>Remove</c>, <c>Count</c> of <c>ImmutableHashSet</c> (<c>LowerInvocation</c>, step 5).</summary>
    ImmutableSetOperation,
    /// <summary><c>Contains</c>, <c>IndexOf</c>, <c>LastIndexOf</c>, <c>AddRange</c>, <c>Remove</c>, <c>RemoveRange</c>, <c>Clear</c>, <c>Slice</c>, <c>GetRange</c> of <c>ImmutableList</c> and <c>ImmutableArray</c>, and <c>CreateRange</c>, <c>ToImmutableArray</c>, <c>ToImmutableList</c> of one (<c>LowerImmutableSequenceOperationMember</c>, <c>Smt/CfgSsaLowerer.SequenceOperations.cs</c>).</summary>
    ImmutableSequenceOperation,
    /// <summary><c>Union</c>, <c>Intersect</c>, <c>Except</c>, <c>SymmetricExcept</c> and the set comparisons of <c>ImmutableHashSet</c>, and <c>SetItems</c>, <c>RemoveRange</c> of <c>ImmutableDictionary</c> (<c>LowerImmutableSetAlgebraMember</c>, <c>Smt/CfgSsaLowerer.SetAlgebra.cs</c>).</summary>
    ImmutableSetAlgebra,
    /// <summary><c>Push</c>, <c>Pop</c>, <c>Peek</c>, <c>Enqueue</c>, <c>Dequeue</c>, <c>Clear</c>, <c>IsEmpty</c> of <c>ImmutableStack</c> and <c>ImmutableQueue</c> (<c>LowerImmutableStackQueueMember</c>, <c>Smt/CfgSsaLowerer.StackQueueSorted.cs</c>).</summary>
    ImmutableStackQueue,

    // ---- spans, memory, Index and Range (#203)
    /// <summary><c>Length</c>, <c>IsEmpty</c>, the indexer, <c>Slice</c>, <c>Span</c> and <c>ToString</c> of <c>ReadOnlySpan&lt;T&gt;</c> and <c>ReadOnlyMemory&lt;T&gt;</c>, <c>ImmutableArray&lt;T&gt;.AsSpan()</c> and <c>AsMemory()</c>, and <c>string.AsSpan</c> and <c>AsMemory</c> (<c>LowerSpanMember</c>, <c>Smt/CfgSsaLowerer.Spans.cs</c>).</summary>
    SpanMember,
    /// <summary>The members of <c>System.Index</c> and <c>System.Range</c>: the implicit conversion from <c>int</c>, <c>Value</c>, <c>IsFromEnd</c>, <c>GetOffset</c>, <c>FromStart</c>, <c>FromEnd</c>, <c>Start</c>, <c>End</c> and <c>Range.All</c> (<c>LowerIndexRangeMember</c>, <c>Smt/CfgSsaLowerer.Spans.cs</c>).</summary>
    IndexRangeMember,

    // ---- LINQ
    /// <summary><c>Any</c>, <c>All</c>, <c>Count</c>, <c>Select</c>, <c>Where</c> over immutable sequences (<c>TryLowerLinqInvocation</c>, <c>Smt/CfgSsaLowerer.ImmutableQueries.cs</c>).</summary>
    LinqQuery,
}

/// <summary>One way a member throws: the CLR exception, the obligation the lowerer emits for it, and a call that throws it.</summary>
internal sealed class BclThrow
{
    internal BclThrow(string clrException, BclObligationKind obligation, string witness, string? heavy = null, bool sizeLimit = false)
    {
        ClrException = clrException;
        Obligation = obligation;
        Witness = witness;
        Heavy = heavy;
        SizeLimit = sizeLimit;
    }

    /// <summary>The full name of the exception type (<c>System.OverflowException</c>), or of its base type where the runtimes differ.</summary>
    internal string ClrException { get; }

    /// <summary>The obligation the lowerer emits for this throw, <see cref="BclObligationKind.None"/> if it emits none.</summary>
    internal BclObligationKind Obligation { get; }

    /// <summary>
    /// C# statements that throw <see cref="ClrException"/> on .NET 8 to 11: the body of a method that returns nothing, with
    /// <c>System</c>, <c>System.Collections.Generic</c>, <c>System.Collections.Immutable</c>, <c>System.Linq</c> and
    /// <c>System.Text.RegularExpressions</c> in scope. Written so that the analyzer sees the throw too (no helper methods).
    /// </summary>
    internal string Witness { get; }

    /// <summary>
    /// Why the witness is too costly to check on every test run, or null. A string or array past the CLR's size limit
    /// (#272) needs an input of hundreds of megabytes at run time, and the analyzer cannot refute it quickly either: Z3 cannot
    /// build a string that long, so it reports the obligation as undecided after its whole budget. The tests check such a
    /// witness only when <c>VERIFIABLE_BCL_HEAVY_WITNESSES=1</c>; the obligation itself is still checked on the probe's call.
    /// </summary>
    internal string? Heavy { get; }

    /// <summary>
    /// Whether this is the throw of a string or array past the CLR's size limit (#272). The runtime throws
    /// <c>OutOfMemoryException</c>, or <c>OverflowException</c> on some OSes and sizes (macOS, for a string of
    /// <c>int.MaxValue</c> chars), so <see cref="ClrException"/> names their base type, <c>SystemException</c>. The obligation
    /// is the same either way: the result must not be that long.
    /// </summary>
    internal bool SizeLimit { get; }
}

/// <summary>One framework member that the analyzers model today.</summary>
internal sealed class BclEntry
{
    internal BclEntry(string docId, BclModel model, BclUse use, string? argumentGate, BclThrow[] throws)
    {
        DocId = docId;
        Model = model;
        Use = use;
        ArgumentGate = argumentGate;
        Throws = throws;
        Area = string.Empty;
    }

    /// <summary>The key: the documentation ID of the member (see <see cref="BclManifest.KeyOf"/>).</summary>
    internal string DocId { get; }

    /// <summary>The lowering that handles it.</summary>
    internal BclModel Model { get; }

    /// <summary>Where it may be used.</summary>
    internal BclUse Use { get; }

    /// <summary>
    /// An argument check that exists today, in words, or null. The member is modelled only for calls that meet it; any
    /// other call is refused (VER006 or VER101). Example: "the StringComparison argument must be the constant Ordinal".
    /// </summary>
    internal string? ArgumentGate { get; }

    /// <summary>Everything the member can throw. Empty for a member that is total.</summary>
    internal BclThrow[] Throws { get; }

    /// <summary>The group of the data table the entry is listed in.</summary>
    internal string Area { get; set; }
}

/// <summary>
/// The manifest: one <see cref="BclEntry"/> per framework member the analyzers model (or keep as a fresh value on purpose).
/// The data is in <c>BclManifest.Data.cs</c>, grouped by area.
/// </summary>
internal static partial class BclManifest
{
    private static readonly ConditionalWeakTable<ISymbol, string> KeyCache = new();

    /// <summary>All entries, in the order of the data table.</summary>
    internal static IReadOnlyList<BclEntry> Entries => Built.Entries;

    private static Dictionary<string, BclEntry> ByDocId => Built.ByDocId;

    /// <summary>
    /// The entries and the index over them, built once. Analyzers run on many threads at once: the two lazy fields this
    /// replaces could each be built twice, so a lookup could return an entry from one build while <see cref="Entries"/>
    /// held the other. The runtime runs a type's static initializer exactly once, whatever the threads.
    /// </summary>
    private static class Built
    {
        internal static readonly BclEntry[] Entries = BuildEntries();
        internal static readonly Dictionary<string, BclEntry> ByDocId = Index(Entries);

        private static Dictionary<string, BclEntry> Index(BclEntry[] entries)
        {
            var map = new Dictionary<string, BclEntry>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                map.Add(entry.DocId, entry);
            }

            return map;
        }
    }

    /// <summary>The entry with this documentation ID, if there is one.</summary>
    internal static bool TryGet(string docId, out BclEntry entry) => ByDocId.TryGetValue(docId, out entry!);

    /// <summary>The entry of a symbol (see <see cref="KeyOf"/>), or null if the manifest does not list it.</summary>
    internal static BclEntry? Find(ISymbol symbol) =>
        KeyOf(symbol) is { } key && ByDocId.TryGetValue(key, out var entry) ? entry : null;

    /// <summary>
    /// The key of a method, property or field: the documentation ID of <c>(m.ReducedFrom ?? m).OriginalDefinition</c>. An
    /// extension method called as an instance method (<c>xs.Any()</c>) has the ID of the static method; a constructed
    /// generic member has the ID of its definition. A property is keyed by the property (<c>P:</c>); its getter and a
    /// read of it have the same key. A constructor has <c>#ctor</c>, an operator <c>op_</c>, a field <c>F:</c>. Null for
    /// anything else (a setter, an event, a type, a local) or a symbol with no documentation ID. The result is cached per symbol.
    /// </summary>
    internal static string? KeyOf(ISymbol symbol)
    {
        if (symbol is null)
        {
            return null;
        }

        if (KeyCache.TryGetValue(symbol, out var cached))
        {
            return cached.Length == 0 ? null : cached;
        }

        var key = ComputeKey(symbol) ?? string.Empty;
        try
        {
            KeyCache.Add(symbol, key);
        }
        catch (ArgumentException)
        {
            // Another thread cached the same symbol first: the same value.
        }

        return key.Length == 0 ? null : key;
    }

    private static string? ComputeKey(ISymbol symbol)
    {
        // The manifest describes .NET's members: one of another assembly is never looked up in it, whatever its name (#250).
        var declared = symbol is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : symbol.OriginalDefinition;
        if (!Verifiable.Shared.CheckedCodeRules.IsFramework(declared))
        {
            return null;
        }

        switch (symbol)
        {
            case IMethodSymbol method:
            {
                var definition = (method.ReducedFrom ?? method).OriginalDefinition;
                if (definition.MethodKind == MethodKind.PropertyGet && definition.AssociatedSymbol is IPropertySymbol property)
                {
                    return property.OriginalDefinition.GetDocumentationCommentId();
                }

                if (definition.MethodKind is MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise
                    or MethodKind.AnonymousFunction or MethodKind.LocalFunction or MethodKind.DelegateInvoke)
                {
                    return null;
                }

                return definition.GetDocumentationCommentId();
            }

            case IPropertySymbol prop:
                return prop.OriginalDefinition.GetDocumentationCommentId();

            case IFieldSymbol field:
                return field.OriginalDefinition.GetDocumentationCommentId();

            default:
                return null;
        }
    }

    /// <summary>
    /// The key of <c>new S()</c> of a struct that has no parameterless constructor symbol (<c>IObjectCreationOperation.Constructor</c>
    /// is null): the same ID a declared constructor would have, <c>M:System.DateOnly.#ctor</c>.
    /// </summary>
    internal static string? KeyOfDefaultConstruction(INamedTypeSymbol type)
    {
        // Only .NET's structs are in the manifest (#250).
        if (!Verifiable.Shared.CheckedCodeRules.IsFramework(type))
        {
            return null;
        }

        return type.OriginalDefinition.GetDocumentationCommentId() is { Length: > 2 } id ? "M:" + id.Substring(2) + ".#ctor" : null;
    }

    private static BclEntry[] BuildEntries() => Areas().SelectMany(a => a).ToArray();

    // ---- helpers for the data table

    private const string Ovf = "System.OverflowException";
    private const string Dbz = "System.DivideByZeroException";
    private const string Aoore = "System.ArgumentOutOfRangeException";
    private const string Ane = "System.ArgumentNullException";
    private const string Ae = "System.ArgumentException";
    private const string Nre = "System.NullReferenceException";
    private const string Ioe = "System.InvalidOperationException";
    private const string Knf = "System.Collections.Generic.KeyNotFoundException";
    private const string Arith = "System.ArithmeticException";
    private const string Ioor = "System.IndexOutOfRangeException";
    private const string Sys = "System.SystemException";

    // #272: the witnesses of a result past the CLR's size limit. They need a long input, so they are heavy (see BclThrow.Heavy).
    private const string LongString = "needs a string of hundreds of megabytes, and Z3 cannot build one that long";
    private const string LongArray = "needs a 2 GB array";

    private const BclObligationKind NoCheck = BclObligationKind.None;
    private const BclObligationKind Pre = BclObligationKind.Precondition;
    private const BclObligationKind Over = BclObligationKind.Overflow;
    private const BclObligationKind DivZero = BclObligationKind.DivisionByZero;
    private const BclObligationKind Bounds = BclObligationKind.CollectionBounds;
    private const BclObligationKind Gated = BclObligationKind.Gate;

    private static BclEntry E(string docId, BclModel model, BclUse use = BclUse.Both, string? gate = null, BclThrow[]? throws = null) =>
        new(docId, model, use, gate, throws ?? Array.Empty<BclThrow>());

    private static BclThrow T(string exception, BclObligationKind obligation, string witness, string? heavy = null) => new(exception, obligation, witness, heavy);

    /// <summary>A result past the CLR's size limit (#272): OutOfMemoryException or OverflowException, by OS and size (see <see cref="BclThrow.SizeLimit"/>).</summary>
    private static BclThrow TooLarge(string witness, string? heavy = null) => new(Sys, Pre, witness, heavy, sizeLimit: true);

    private static BclEntry[] Area(string name, BclEntry[] entries)
    {
        foreach (var entry in entries)
        {
            entry.Area = name;
        }

        return entries;
    }
}
