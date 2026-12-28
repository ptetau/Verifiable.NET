using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Bcl;

// The one trust decision for framework (BCL) members (#131, step A3). The gatekeeper (VerifiableSymbolHelpers.IsTrustedPureMethod,
// IsTrustedPropertyGetter, IsModelledFrameworkConstruction), StringIntrinsics, CalendarArithmetic, StaticInitialization, the
// severity hint of VerifiableSmtAnalyzer and the generator's IsPureCallee all ask here, so they cannot disagree. A framework
// member is trusted exactly when the manifest (BclManifest.Data.cs) lists it, its Use allows the context, and its argument gate
// holds at the call. There is no trust by namespace, type or name any more: a member the manifest does not list is refused.
//
// Like BclManifest.cs, this file is linked into Verifiable.Generators: it uses only Roslyn symbol and operation APIs.

/// <summary>The trust decision for framework members, made from <see cref="BclManifest"/>.</summary>
internal static class BclTrust
{
    // The argument gates of the manifest, word for word. GateHolds checks each at the call; a gate it does not know fails.
    internal const string OrdinalGate = "the StringComparison argument must be the constant StringComparison.Ordinal";
    internal const string RegexConstantsGate = "the pattern (and options) must be constants the regex model supports";
    internal const string RegexReceiverGate = "the receiver must be a [GeneratedRegex] method or property, or a static readonly field, with a pattern the regex model supports";
    internal const string WrittenOutGate = "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))";
    internal const string DigitsGate = "the digits argument must be a constant in 0..28";
    internal const string DateConstantsGate = "the year, month and day must be constants that form a valid date";
    internal const string DateTimeConstantsGate = "all six arguments must be constants that form a valid date and time";
    internal const string OffsetGate = "the offset must be an integral value or an exact finite constant";
    internal const string CountGate = "the count must be an integral value or an exact finite constant";
    internal const string DigitsAndModeGate = "the digits (0..28) and the MidpointRounding mode must be constants";
    internal const string ModeGate = "the MidpointRounding mode must be a constant";
    internal const string DoubleDigitsGate = "the digits argument must be a constant in 0..15";
    internal const string SingleDigitsGate = "the digits argument must be a constant in 0..6";
    internal const string DoubleDigitsAndModeGate = "the digits (0..15) and the MidpointRounding mode must be constants";
    internal const string SingleDigitsAndModeGate = "the digits (0..6) and the MidpointRounding mode must be constants";
    internal const string OutLocalGate = "the out argument must be a local variable or discard";
    internal const string DefaultOperandGate = "one operand must be default (the default check)";
    internal const string BoxedArgumentGate = "the argument must be a value of the same type or of another known type, or null, not one typed object";
    internal const string StructReceiverGate = "the receiver must be a value of a struct type (the lowerer follows its structural equality, or refuses it)";
    internal const string TypeParameterReceiverGate = "the receiver must be a value of a type parameter (through an interface it runs the Equals of any type that implements it, which is not known to be checked)";
    internal const string GroupsConsumedGate = "the groups must be consumed at once by Any or All";
    internal const string DefaultComparerGate = "the receiver must be EqualityComparer<T>.Default itself";
    internal const string CollectionArgumentGate = "a collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one";
    internal const string OrdinalComparerGate = "the comparer must be StringComparer.Ordinal";
    internal const string ThenByGate = "it must be called on the OrderBy itself";
    internal const string ThenByOrdinalGate = "it must be called on the OrderBy itself, and the comparer must be StringComparer.Ordinal";
    internal const string InvariantParseGate = "the provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard";
    internal const string InvariantUniversalDateTimeParseGate = "the provider must be CultureInfo.InvariantCulture, the style DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, and the out argument a local variable or discard";
    internal const string InvariantTryParseExactGate = "the format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard";
    internal const string GuidExactGate = "the format must be a constant \"D\", \"N\", \"B\", \"P\" or \"X\", and the out argument a local variable or discard";
    internal const string InvariantFormatGate = "the provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model";
    internal const string ConstantFormatGate = "the format specifier must be a constant \"D\", \"N\", \"B\" or \"P\"";
    internal const string InvariantCultureDocId = "P:System.Globalization.CultureInfo.InvariantCulture";

    /// <summary>Every gate <see cref="GateHolds"/> checks (the tests check that the manifest uses no other).</summary>
    internal static readonly string[] KnownGates =
    [
        OrdinalGate, RegexConstantsGate, RegexReceiverGate, WrittenOutGate, DigitsGate, DateConstantsGate, DateTimeConstantsGate,
        OffsetGate, CountGate, GroupsConsumedGate, DigitsAndModeGate, ModeGate,
        DoubleDigitsGate, SingleDigitsGate, DoubleDigitsAndModeGate, SingleDigitsAndModeGate, OutLocalGate, DefaultOperandGate, BoxedArgumentGate, StructReceiverGate,
        TypeParameterReceiverGate, CollectionArgumentGate, DefaultComparerGate, OrdinalComparerGate, ThenByGate, ThenByOrdinalGate,
        InvariantParseGate, InvariantUniversalDateTimeParseGate, InvariantTryParseExactGate, GuidExactGate, InvariantFormatGate, ConstantFormatGate,
    ];


    /// <summary>
    /// Whether <paramref name="type"/> is declared in .NET: decided by the identity of its assembly (its name and the key
    /// it is signed with, <see cref="Verifiable.Shared.CheckedCodeRules.IsFrameworkAssembly"/>). A type in a <c>System</c>
    /// namespace of any other assembly is user code (#250): anyone may declare one.
    /// </summary>
    internal static bool IsFrameworkType(ITypeSymbol type) => Verifiable.Shared.DotNetIdentity.Declares(type);

    /// <summary>
    /// Whether <paramref name="member"/> belongs to the framework: declared by an assembly of .NET (see
    /// <see cref="IsFrameworkType"/>). Only such members are decided by the manifest; a member of a type of that name
    /// written in source, or in an assembly that is not .NET's, is user code.
    /// </summary>
    internal static bool IsFrameworkMember(ISymbol member) => Verifiable.Shared.DotNetIdentity.DeclaresMember(member);

    /// <summary>
    /// Whether an entry used as <paramref name="context"/> is allowed: <see cref="BclUse.Code"/> or <see cref="BclUse.Spec"/>
    /// for one context, <see cref="BclUse.Both"/> for a use that must be valid in both (the generator's projections).
    /// </summary>
    internal static bool UseAllows(BclUse use, BclUse context) => use == BclUse.Both || use == context;

    /// <summary>
    /// Whether the manifest lists <paramref name="member"/> for <paramref name="context"/>, without looking at the arguments.
    /// For callers that check the argument gate themselves (the lowerer checks the constant arguments it needs).
    /// </summary>
    internal static bool IsListed(ISymbol member, BclUse context) =>
        BclManifest.Find(member) is { } entry && UseAllows(entry.Use, context);

    /// <summary>
    /// The trust decision: the manifest lists <paramref name="member"/>, its <see cref="BclEntry.Use"/> allows
    /// <paramref name="context"/>, and its argument gate holds at <paramref name="site"/> (the invocation or object creation).
    /// A gated member with no site to check is not trusted.
    /// </summary>
    internal static bool IsTrusted(ISymbol member, BclUse context, IOperation? site) =>
        BclManifest.Find(member) is { } entry && UseAllows(entry.Use, context) && GateHolds(entry, site);

    /// <summary>
    /// <see cref="TypeParameterReceiverGate"/>: IEquatable&lt;T&gt;.Equals(T) on a receiver typed IEquatable&lt;T&gt; runs the Equals of
    /// the value's runtime type, any type of any assembly (#250). On a type parameter the lowerer leaves it open, or follows
    /// the type argument.
    /// </summary>
    private static bool IsTypeParameterReceiver(IOperation? site) =>
        site is IInvocationOperation { Instance: { } typeParameterInstance } && SkipConversions(typeParameterInstance).Type is ITypeParameterSymbol;

    /// <summary>
    /// Whether the argument gate of <paramref name="entry"/> holds at <paramref name="site"/>. The gatekeeper checks the shape
    /// of the arguments (a constant, a written-out list, a known receiver); the lowerer checks the values it then needs
    /// (that the regex model supports the pattern, that a constant offset is in range) and refuses the rest (VER101).
    /// </summary>
    internal static bool GateHolds(BclEntry entry, IOperation? site)
    {
        if (entry.ArgumentGate is null)
        {
            return true;
        }

        switch (entry.ArgumentGate)
        {
            case OrdinalGate:
                return site is IInvocationOperation ordinal &&
                       ordinal.Arguments.All(a => !string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(a.Parameter?.Type), "System.StringComparison", StringComparison.Ordinal) || IsConstantInt(a.Value, 4));

            case RegexConstantsGate:
                // IsMatch(input, pattern[, options]): the pattern and the options are constants.
                return site is IInvocationOperation regex &&
                       regex.Arguments.All(a => a.Parameter is null || a.Parameter.Ordinal == 0 || IsConstant(a.Value));

            case RegexReceiverGate:
                return site is IInvocationOperation { Instance: { } receiver } && IsModelledRegexReceiver(receiver);

            case WrittenOutGate:
                return site is IInvocationOperation written &&
                       written.Arguments.Any(a => a.Parameter?.Ordinal == written.TargetMethod.Parameters.Length - 1) &&
                       written.Arguments.Where(a => a.Parameter?.Ordinal == written.TargetMethod.Parameters.Length - 1)
                           .All(a => IsWrittenOut(a.Value));

            case DigitsGate:
                return site is IInvocationOperation digits &&
                       digits.Arguments.Where(a => a.Parameter?.Type.SpecialType == SpecialType.System_Int32)
                           .All(a => TryGetConstantInt(a.Value, out var d) && d is >= 0 and <= 28);

            case DigitsAndModeGate:
            case ModeGate:
                return site is IInvocationOperation rounding &&
                       rounding.Arguments.Where(a => a.Parameter is { Ordinal: > 0 }).All(a =>
                           TryGetConstantInt(a.Value, out var v) &&
                           (a.Parameter!.Type.SpecialType == SpecialType.System_Int32 ? v is >= 0 and <= 28 : v is >= 0 and <= 4));

            case DoubleDigitsGate:
            case SingleDigitsGate:
            case DoubleDigitsAndModeGate:
            case SingleDigitsAndModeGate:
            {
                // Math.Round(double, digits[, mode]): .NET 8 to 10 throw for digits above 15 (6 for float), every runtime below 0.
                var maxDigits = entry.ArgumentGate is DoubleDigitsGate or DoubleDigitsAndModeGate ? 15 : 6;
                return site is IInvocationOperation floatRounding &&
                       floatRounding.Arguments.Where(a => a.Parameter is { Ordinal: > 0 }).All(a =>
                           TryGetConstantInt(a.Value, out var v) &&
                           (a.Parameter!.Type.SpecialType == SpecialType.System_Int32 ? v >= 0 && v <= maxDigits : v is >= 0 and <= 4));
            }

            case DateConstantsGate:
            case DateTimeConstantsGate:
                return site is IObjectCreationOperation date && IsConstantDate(date);

            case OffsetGate:
            case CountGate:
                return site is IInvocationOperation offset &&
                       offset.Arguments.Where(a => a.Parameter?.Type.SpecialType == SpecialType.System_Double).All(a => IsIntegralOrFiniteConstant(a.Value));

            case OutLocalGate:
                return site is IInvocationOperation withOut &&
                       withOut.Arguments.Where(a => a.Parameter?.RefKind == RefKind.Out)
                           .All(a => IsLocalOrDiscardOutTarget(a.Value));

            case DefaultOperandGate:
                return site is IBinaryOperation comparison &&
                       IsDefaultValue(comparison.LeftOperand) != IsDefaultValue(comparison.RightOperand);

            case BoxedArgumentGate:
                // Equals(object) / CompareTo(object): the model reads the static type the value had before it was boxed
                // (the lowerer refuses CompareTo of another type, which throws).
                return site is IInvocationOperation boxed &&
                       boxed.Arguments.All(a => SkipConversions(a.Value) is var inner &&
                           (inner.Type?.SpecialType != SpecialType.System_Object || inner.ConstantValue is { HasValue: true, Value: null }));

            case StructReceiverGate:
                // A struct's default Equals (ValueType.Equals(object)) compares the fields; the lowerer models it where the
                // struct's structural verdict allows and refuses it (VER101) where it does not (#131, B3).
                return site is IInvocationOperation { Instance: { } instance } && SkipConversions(instance).Type is { TypeKind: TypeKind.Struct };

            case TypeParameterReceiverGate:
                return IsTypeParameterReceiver(site);

            case GroupsConsumedGate:
                return site is IInvocationOperation groupBy && IsSourceOfAnyOrAll(groupBy);

            case DefaultComparerGate:
                return site is IInvocationOperation { Instance: IPropertyReferenceOperation { Property: { IsStatic: true, Name: "Default" } comparer } } &&
                       string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(comparer.ContainingType?.OriginalDefinition), "System.Collections.Generic.EqualityComparer<T>", StringComparison.Ordinal);

            case OrdinalComparerGate:
            case ThenByGate:
            case ThenByOrdinalGate:
                return SortGateHolds(entry.ArgumentGate, site);

            case CollectionArgumentGate:
                // Every argument taken as an IEnumerable<T>, IImmutableList<T> or IImmutableDictionary<K, V> is one of the immutable
                // collections the model holds (#202); the lowerer refuses (VER101) a kind the member does not take.
                return site is IInvocationOperation withCollection &&
                       withCollection.Arguments.Where(a => a.Parameter is { } p && IsCollectionInterface(p.Type)).All(a => IsModelledCollectionArgument(SkipConversions(a.Value)));
            case InvariantParseGate:
            {
                // TryParse(s, [NumberStyles|DateTimeStyles|TimeSpanStyles,] CultureInfo.InvariantCulture, out x) (#201, #227).
                if (site is not IInvocationOperation parse) return false;
                var allowDecimalNumberStyle = parse.TargetMethod.Parameters.LastOrDefault()?.Type.SpecialType == SpecialType.System_Decimal;
                return parse.Arguments.All(a => a.Parameter is null || a.Parameter.Ordinal == 0 ||
                    (a.Parameter.RefKind == RefKind.Out ? IsLocalOrDiscardOutTarget(a.Value)
                        : FullName(a.Parameter.Type) == "System.Globalization.NumberStyles" ? TryGetConstantInt(a.Value, out var ns) && (ns == 7 || (allowDecimalNumberStyle && ns == 111))
                        : FullName(a.Parameter.Type) is "System.Globalization.DateTimeStyles" or "System.Globalization.TimeSpanStyles" ? IsConstantInt(a.Value, 0)
                        : FullName(a.Parameter.Type) == "System.IFormatProvider" && IsInvariantCulture(a.Value)));
            }

            case InvariantUniversalDateTimeParseGate:
                // DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | AdjustToUniversal | AssumeUniversal, out x) (#227):
                // no text is read in the local time zone, and a text that reads the clock (a date without a year) is not folded,
                // so the model states only the range. DateTimeOffset.TryParse is not listed: it throws ArgumentException for
                // NoCurrentDateDefault, and under any other style a text without a date or an offset reads the clock or the zone.
                return site is IInvocationOperation univParse && univParse.Arguments.All(a => a.Parameter is null || a.Parameter.Ordinal == 0 ||
                    (a.Parameter.RefKind == RefKind.Out ? IsLocalOrDiscardOutTarget(a.Value)
                        : FullName(a.Parameter.Type) == "System.Globalization.DateTimeStyles" ? IsConstantInt(a.Value, 88)
                        : FullName(a.Parameter.Type) == "System.IFormatProvider" && IsInvariantCulture(a.Value)));

            case InvariantTryParseExactGate:
            {
                if (site is not IInvocationOperation exactParse) return false;
                var targetType = exactParse.TargetMethod.Parameters.LastOrDefault()?.Type;
                return targetType is not null && exactParse.Arguments.All(a => a.Parameter is null || a.Parameter.Ordinal == 0 ||
                    (a.Parameter.RefKind == RefKind.Out ? IsLocalOrDiscardOutTarget(a.Value)
                        : a.Parameter.Type.SpecialType == SpecialType.System_String ? TryGetConstantString(a.Value, out var fmt) && IsSupportedParseExactFormat(targetType, fmt)
                        : FullName(a.Parameter.Type) is "System.Globalization.DateTimeStyles" or "System.Globalization.TimeSpanStyles" ? IsConstantInt(a.Value, 0)
                        : FullName(a.Parameter.Type) == "System.IFormatProvider" && IsInvariantCulture(a.Value)));
            }

            case GuidExactGate:
                return site is IInvocationOperation guidExact && guidExact.Arguments.All(a => a.Parameter is null || a.Parameter.Ordinal == 0 ||
                    (a.Parameter.RefKind == RefKind.Out ? IsLocalOrDiscardOutTarget(a.Value)
                        : a.Parameter.Type.SpecialType == SpecialType.System_String && TryGetConstantString(a.Value, out var fmt) && fmt is "D" or "N" or "B" or "P" or "X"));

            case InvariantFormatGate:
            {
                if (site is not IInvocationOperation fmtCall) return false;
                var receiverType = fmtCall.TargetMethod.ContainingType;
                return receiverType is not null && fmtCall.Arguments.All(a => a.Parameter is not null &&
                    (a.Parameter.Type.SpecialType == SpecialType.System_String
                        ? TryGetConstantString(a.Value, out var fmt) && IsSupportedFormatSpecifier(receiverType, fmt)
                        : FullName(a.Parameter.Type) == "System.IFormatProvider" && IsInvariantCulture(a.Value)));
            }

            case ConstantFormatGate:
                return site is IInvocationOperation constFmt && constFmt.Arguments.All(a => a.Parameter is not null &&
                    a.Parameter.Type.SpecialType == SpecialType.System_String &&
                    TryGetConstantString(a.Value, out var fmt) && fmt is "D" or "N" or "B" or "P");

            default:
                return false;
        }
    }

    internal static bool IsSupportedParseExactFormat(ITypeSymbol targetType, string fmt) => FullName(targetType) switch
    {
        "System.DateOnly" => fmt is "O" or "o" or "yyyy-MM-dd" or "MM/dd/yyyy" or "d",
        "System.TimeOnly" => fmt is "O" or "o" or "HH:mm:ss" or "HH:mm" or "HH:mm:ss.fffffff" or "T" or "t",
        "System.DateTime" => fmt is "yyyy-MM-dd" or "s" or "yyyy-MM-ddTHH:mm:ss" or "yyyy-MM-dd HH:mm:ss" or "yyyy-MM-ddTHH:mm:ss.fffffff",
        "System.DateTimeOffset" => fmt is "O" or "o" or "yyyy-MM-ddTHH:mm:sszzz" or "yyyy-MM-ddTHH:mm:ss.fffffffzzz" or "yyyy-MM-ddTHH:mm:ssK",
        "System.TimeSpan" => fmt is "c" or "g" or "G",
        _ => false,
    };

    internal static bool IsSupportedFormatSpecifier(ITypeSymbol receiverType, string fmt)
    {
        if (receiverType.SpecialType == SpecialType.System_Decimal)
        {
            return fmt is "F0" or "F1" or "F2" or "F3" or "F4" or "F5" or "F6" or "F7" or "F8";
        }

        return FullName(receiverType) switch
        {
            "System.DateOnly" => fmt is "O" or "yyyy-MM-dd",
            "System.TimeOnly" => fmt is "HH:mm:ss" or "HH:mm" or "O",
            "System.DateTime" => fmt is "s" or "yyyy-MM-dd" or "HH:mm:ss" or "yyyy-MM-ddTHH:mm:ss" or "yyyy-MM-dd HH:mm:ss",
            "System.DateTimeOffset" => fmt is "O" or "s" or "yyyy-MM-dd" or "HH:mm:ss" or "yyyy-MM-ddTHH:mm:ss",
            "System.TimeSpan" => fmt is "c" or "g",
            _ => false,
        };
    }

    private static bool TryGetConstantString(IOperation op, out string value)
    {
        value = string.Empty;
        var constant = op.ConstantValue.HasValue ? op.ConstantValue : SkipConversions(op).ConstantValue;
        if (constant is { HasValue: true, Value: string s })
        {
            value = s;
            return true;
        }

        return false;
    }

    private static bool IsCollectionInterface(ITypeSymbol type) =>
        Verifiable.Shared.CheckedCodeRules.FrameworkName(type.OriginalDefinition) is "System.Collections.Generic.IEnumerable<T>" or "System.Collections.Immutable.IImmutableList<T>" or
            "System.Collections.Immutable.IImmutableDictionary<TKey, TValue>";

    /// <summary>An immutable collection the model holds, or a LINQ query the manifest lists (made into a sequence, #202).</summary>
    private static bool IsModelledCollectionArgument(IOperation value) =>
        IsModelledCollection(value.Type) ||
        value is IInvocationOperation query &&
        Verifiable.Shared.CheckedCodeRules.FrameworkName(query.TargetMethod.ContainingType?.OriginalDefinition) is "System.Linq.Enumerable" or "System.Linq.ImmutableArrayExtensions" &&
        BclManifest.Find(query.TargetMethod) is not null;

    private static bool IsModelledCollection(ITypeSymbol? type) =>
        Verifiable.Shared.CheckedCodeRules.FrameworkName(type?.OriginalDefinition) is "System.Collections.Immutable.ImmutableArray<T>" or "System.Collections.Immutable.ImmutableList<T>" or
            "System.Collections.Immutable.ImmutableHashSet<T>" or "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>";
    /// <summary>
    /// <c>CultureInfo.InvariantCulture</c> read as the provider of a <c>TryParse</c>, <c>TryParseExact</c>, or <c>ToString</c>
    /// whose gate holds (#201, #227). It is not a member the model reads: the parse/format model checks it is this property
    /// and does not lower it, so it is part of the call's gate, and the manifest does not list it. Read anywhere else it is
    /// refused, as every member the manifest does not list.
    /// </summary>
    internal static bool IsParseProviderArgument(IOperation site) =>
        site is IPropertyReferenceOperation provider && IsInvariantCulture(provider) &&
        SkipConversionParents(provider) is IArgumentOperation { Parent: IInvocationOperation parseCall } &&
        BclManifest.Find(parseCall.TargetMethod) is { ArgumentGate: InvariantParseGate or InvariantUniversalDateTimeParseGate or InvariantTryParseExactGate or InvariantFormatGate } parseEntry &&
        GateHolds(parseEntry, parseCall);

    /// <summary><c>StringComparer.Ordinal</c> as the comparer of a sort: like the parse provider, part of that call's gate and not a value the model reads.</summary>
    internal static bool IsSortComparerArgument(IOperation site) =>
        site is IPropertyReferenceOperation && IsOrdinalComparer(site) &&
        SkipConversionParents(site) is IArgumentOperation { Parent: IInvocationOperation sort } &&
        BclManifest.Find(sort.TargetMethod) is { ArgumentGate: OrdinalComparerGate or ThenByOrdinalGate };

    private static bool SortGateHolds(string gate, IOperation? site)
    {
        if (site is not IInvocationOperation sort) return false;

        IOperation Argument(int ordinal) => sort.Arguments.First(a => a.Parameter?.Ordinal == ordinal).Value;
        var afterASort = string.Equals(gate, OrdinalComparerGate, StringComparison.Ordinal) || IsASort(Argument(0));
        return afterASort && (string.Equals(gate, ThenByGate, StringComparison.Ordinal) || IsOrdinalComparer(Argument(sort.TargetMethod.Parameters.Length - 1)));
    }

    /// <summary>The LINQ methods that sort.</summary>
    internal static readonly string[] Sorts = ["OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Order", "OrderDescending"];

    /// <summary>Whether <paramref name="value"/> is a sort written in place, so that a <c>ThenBy</c> on it adds to keys that are all known.</summary>
    private static bool IsASort(IOperation value) =>
        SkipConversions(value) is IInvocationOperation sort && Sorts.Contains(sort.TargetMethod.Name, StringComparer.Ordinal) && BclManifest.Find(sort.TargetMethod) is not null;

    internal static bool IsOrdinalComparer(IOperation value) =>
        SkipConversions(value) is IPropertyReferenceOperation { Instance: null } p && string.Equals(BclManifest.KeyOf(p.Property), "P:System.StringComparer.Ordinal", StringComparison.Ordinal);

    /// <summary>
    /// <c>EqualityComparer&lt;T&gt;.Default</c> read as the receiver of its <c>Equals(a, b)</c> (#228). Like the parse provider,
    /// it is part of that call's gate, not a value the model reads, and the manifest does not list it. It also covers the two reads
    /// of a default-comparer check (#267, see <see cref="TryMatchComparerDefaultCheck(IBinaryOperation, out IPropertyReferenceOperation)"/>),
    /// which the lowerer models as one fact about the collection.
    /// </summary>
    internal static bool IsDefaultComparerReceiver(IOperation site) =>
        IsDefaultComparerEqualsReceiver(site) || IsDefaultComparerCheckRead(site);

    /// <summary><c>EqualityComparer&lt;T&gt;.Default</c> read as the receiver of its gated <c>Equals(a, b)</c> (#228).</summary>
    private static bool IsDefaultComparerEqualsReceiver(IOperation site) =>
        site is IPropertyReferenceOperation { Parent: IInvocationOperation equalsCall } comparer &&
        ReferenceEquals(equalsCall.Instance, comparer) &&
        BclManifest.Find(equalsCall.TargetMethod) is { ArgumentGate: DefaultComparerGate } entry &&
        GateHolds(entry, equalsCall);

    /// <summary>One of the two reads of a default-comparer check (#267).</summary>
    private static bool IsDefaultComparerCheckRead(IOperation site) =>
        site is IPropertyReferenceOperation read && SkipReferenceConversionParents(read) is IBinaryOperation check &&
        TryMatchComparerDefaultCheck(check, out var comparerRead, out var defaultRead) &&
        IsEither(read, comparerRead, defaultRead);

    private static bool IsEither(IOperation op, IOperation first, IOperation second) =>
        ReferenceEquals(op, first) || ReferenceEquals(op, second);

    /// <summary>
    /// A default-comparer check (#267): <c>c.KeyComparer == EqualityComparer&lt;K&gt;.Default</c> for an <c>ImmutableHashSet&lt;K&gt;</c> or
    /// <c>ImmutableDictionary&lt;K, V&gt;</c>, <c>c.KeyComparer == Comparer&lt;K&gt;.Default</c> for an <c>ImmutableSortedSet&lt;K&gt;</c> or
    /// <c>ImmutableSortedDictionary&lt;K, V&gt;</c>, or <c>d.ValueComparer == EqualityComparer&lt;V&gt;.Default</c> for either dictionary; either
    /// operand order, <c>==</c> or <c>!=</c>, compared as references. <paramref name="comparerRead"/> is the <c>KeyComparer</c> or
    /// <c>ValueComparer</c> read.
    /// </summary>
    internal static bool TryMatchComparerDefaultCheck(IBinaryOperation check, out IPropertyReferenceOperation comparerRead) =>
        TryMatchComparerDefaultCheck(check, out comparerRead, out _);

    private static bool TryMatchComparerDefaultCheck(IBinaryOperation check, out IPropertyReferenceOperation comparerRead, out IPropertyReferenceOperation defaultRead)
    {
        comparerRead = null!;
        defaultRead = null!;
        if (check.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals) || check.OperatorMethod is not null || check.IsLifted)
        {
            return false;
        }

        if (SkipReferenceConversions(check.LeftOperand) is not IPropertyReferenceOperation left ||
            SkipReferenceConversions(check.RightOperand) is not IPropertyReferenceOperation right)
        {
            return false;
        }

        if (left.Instance is null && right.Instance is not null)
        {
            (left, right) = (right, left);
        }

        if (left.Instance is null || right.Instance is not null)
        {
            return false;
        }

        if (left.Property.ContainingType is not { TypeArguments.Length: > 0 } collection ||
            right.Property is not { IsStatic: true, Name: "Default" } || right.Property.ContainingType is not { TypeArguments.Length: 1 } comparerClass)
        {
            return false;
        }

        if (!TryExpectedComparer(collection, left.Property.Name, out var compared, out var expectedComparer))
        {
            return false;
        }

        if (!string.Equals(comparerClass.OriginalDefinition.ToDisplayString(), expectedComparer, StringComparison.Ordinal) ||
            !SymbolEqualityComparer.Default.Equals(comparerClass.TypeArguments[0], compared))
        {
            return false;
        }

        comparerRead = left;
        defaultRead = right;
        return true;
    }

    /// <summary>
    /// The type a <c>KeyComparer</c> or <c>ValueComparer</c> of <paramref name="collection"/> compares, and the comparer class
    /// whose <c>Default</c> it must be (#267); false for any other collection or property.
    /// </summary>
    private static bool TryExpectedComparer(INamedTypeSymbol collection, string propertyName, out ITypeSymbol compared, out string expectedComparer)
    {
        compared = null!;
        expectedComparer = null!;
        var collectionKind = Verifiable.Shared.CheckedCodeRules.FrameworkName(collection);
        var sorted = collectionKind is "System.Collections.Immutable.ImmutableSortedSet<T>" or "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>";
        var dictionary = collectionKind is "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>";
        if (!sorted && !dictionary && !string.Equals(collectionKind, "System.Collections.Immutable.ImmutableHashSet<T>", StringComparison.Ordinal))
        {
            return false;
        }

        switch (propertyName)
        {
            case "KeyComparer":
                compared = collection.TypeArguments[0];
                expectedComparer = sorted ? "System.Collections.Generic.Comparer<T>" : "System.Collections.Generic.EqualityComparer<T>";
                return true;
            case "ValueComparer" when dictionary:
                compared = collection.TypeArguments[1];
                expectedComparer = "System.Collections.Generic.EqualityComparer<T>";
                return true;
            default:
                return false;
        }
    }

    /// <summary>Steps over the reference conversions (to <see langword="object"/>, to an interface) of an operand compared by reference.</summary>
    private static IOperation SkipReferenceConversions(IOperation op)
    {
        while (op is IConversionOperation { Conversion.IsUserDefined: false } conv && (conv.Conversion.IsReference || conv.Conversion.IsIdentity))
        {
            op = conv.Operand;
        }

        return op;
    }

    private static IOperation? SkipReferenceConversionParents(IOperation op)
    {
        var cur = op.Parent;
        while (cur is IConversionOperation { Conversion.IsUserDefined: false } conv && (conv.Conversion.IsReference || conv.Conversion.IsIdentity))
        {
            cur = cur.Parent;
        }

        return cur;
    }

    // Empty for a type not declared by .NET (#250): a type of another assembly is never taken for one of these.
    private static string FullName(ITypeSymbol type) =>
        Verifiable.Shared.DotNetIdentity.Declares(type) ? $"{type.ContainingNamespace?.ToDisplayString()}.{type.Name}" : string.Empty;

    private static bool IsInvariantCulture(IOperation value) =>
        SkipConversions(value) is IPropertyReferenceOperation { Instance: null } p && BclManifest.KeyOf(p.Property) == InvariantCultureDocId;

    private static IOperation? SkipConversionParents(IOperation op)
    {
        var cur = op.Parent;
        while (cur is IConversionOperation)
        {
            cur = cur.Parent;
        }

        return cur;
    }

    private static bool IsDefaultValue(IOperation operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conv)
        {
            operand = conv.Operand;
        }

        return operand is IDefaultValueOperation;
    }

    /// <summary><c>xs.GroupBy(k).Any(...)</c> or <c>.All(...)</c>: the groups are the source of an <c>Enumerable.Any</c> or <c>All</c> call.</summary>
    private static bool IsSourceOfAnyOrAll(IOperation op)
    {
        var cur = op.Parent;
        while (cur is IConversionOperation)
        {
            cur = cur.Parent;
        }

        return cur is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation consumer } &&
               string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(consumer.TargetMethod.ContainingType?.OriginalDefinition), "System.Linq.Enumerable", StringComparison.Ordinal) &&
               consumer.TargetMethod.Name is "Any" or "All";
    }

    private static IOperation SkipConversions(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static bool IsLocalOrDiscardOutTarget(IOperation value)
    {
        var cur = SkipConversions(value);
        while (cur is IDeclarationExpressionOperation decl)
        {
            cur = SkipConversions(decl.Expression);
        }

        return cur is ILocalReferenceOperation or IDiscardOperation;
    }

    private static bool IsConstant(IOperation op) =>
        op.ConstantValue.HasValue || SkipConversions(op).ConstantValue.HasValue;

    private static bool TryGetConstantInt(IOperation op, out int value)
    {
        value = 0;
        var constant = op.ConstantValue.HasValue ? op.ConstantValue : SkipConversions(op).ConstantValue;
        if (!constant.HasValue || constant.Value is null)
        {
            return false;
        }

        switch (constant.Value)
        {
            case int i: value = i; return true;
            case short s: value = s; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case ushort us: value = us; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case uint u when u <= int.MaxValue: value = (int)u; return true;
            default: return false;
        }
    }

    private static bool IsConstantInt(IOperation op, int expected) => TryGetConstantInt(op, out var v) && v == expected;

    /// <summary>The receiver of <c>r.IsMatch(s)</c> whose pattern the regex model can read.</summary>
    private static bool IsModelledRegexReceiver(IOperation receiver) => receiver switch
    {
        IInvocationOperation factory => HasGeneratedRegex(factory.TargetMethod),
        IPropertyReferenceOperation property => HasGeneratedRegex(property.Property),
        IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true } } => true,
        _ => false,
    };

    private static bool HasGeneratedRegex(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => Verifiable.Shared.CheckedCodeRules.IsGeneratedRegexAttribute(a.AttributeClass)) &&
        Verifiable.Shared.CheckedCodeRules.HasRegexGeneratorBody(symbol);

    /// <summary>
    /// A sequence written out at the call, the shapes the lowerer reads item by item: an array with an initializer (also the
    /// one the compiler makes for <c>params</c>) or of constant length 0, a collection expression without spreads,
    /// <c>Array.Empty&lt;T&gt;()</c>, an immutable <c>Empty</c>, or <c>ImmutableList/ImmutableArray.Create</c> of such items.
    /// </summary>
    private static bool IsWrittenOut(IOperation value)
    {
        var cur = SkipConversions(value);
        switch (cur)
        {
            case IArrayCreationOperation array:
                return array.Initializer is not null ||
                       (array.DimensionSizes.Length == 1 && array.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 });

            case ICollectionExpressionOperation collection:
                return !collection.Elements.Any(e => e is ISpreadOperation);

            case IInvocationOperation inv:
            {
                var type = Verifiable.Shared.CheckedCodeRules.FrameworkName(inv.TargetMethod.ContainingType);
                if (type == "System.Array" && inv.TargetMethod.Name == "Empty" && inv.Arguments.Length == 0)
                {
                    return true;
                }

                if (type is "System.Collections.Immutable.ImmutableList" or "System.Collections.Immutable.ImmutableArray" &&
                    inv.TargetMethod.Name == "Create" && BclManifest.Find(inv.TargetMethod) is { } create)
                {
                    return GateHolds(create, inv);
                }

                return false;
            }

            case IMemberReferenceOperation { Instance: null } member when member.Member.Name == "Empty":
                return Verifiable.Shared.CheckedCodeRules.FrameworkName(member.Member.ContainingType)
                    .StartsWith("System.Collections.Immutable.", StringComparison.Ordinal);

            default:
                return false;
        }
    }

    /// <summary><c>new DateOnly(y, m, d)</c>, <c>new DateTime(y, m, d[, h, min, s])</c> with constant arguments that form a valid date and time.</summary>
    private static bool IsConstantDate(IObjectCreationOperation creation)
    {
        var values = new int[creation.Arguments.Length];
        foreach (var arg in creation.Arguments)
        {
            if (arg.Parameter is null || !TryGetConstantInt(arg.Value, out values[arg.Parameter.Ordinal]))
            {
                return false;
            }
        }

        if (values.Length is not (3 or 6))
        {
            return false;
        }

        var (year, month, day) = (values[0], values[1], values[2]);
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1)
        {
            return false;
        }

        var leap = (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;
        int[] lengths = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
        if (day > lengths[month - 1])
        {
            return false;
        }

        return values.Length == 3 || (values[3] is >= 0 and <= 23 && values[4] is >= 0 and <= 59 && values[5] is >= 0 and <= 59);
    }

    /// <summary>A <c>double</c> argument that is an integral value converted to <c>double</c>, or a finite constant.</summary>
    private static bool IsIntegralOrFiniteConstant(IOperation value)
    {
        var inner = value;
        while (inner is IConversionOperation conv && conv.Type?.SpecialType == SpecialType.System_Double && IsIntegral(conv.Operand.Type))
        {
            inner = conv.Operand;
        }

        if (IsIntegral(inner.Type))
        {
            return true;
        }

        return value.ConstantValue is { HasValue: true, Value: double d } && !double.IsNaN(d) && !double.IsInfinity(d);
    }

    private static bool IsIntegral(ITypeSymbol? type) => type?.SpecialType is
        SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
        SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64;
}
