using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The lowerer's handling of .NET framework (BCL) members, routed through the manifest (#131, step A2a).
//
// A call, operator or conversion of a framework member is looked up in the manifest (Bcl/BclManifest.cs) by the
// documentation ID of the member; the entry's BclModel names the handler in the registry below. This step moves the
// math, numeric and decimal groups, and (step A2b) the string, regex and calendar groups, and (step A2c) the immutable collections and LINQ, and
// (step A2d) the rest: construction, tuple items, Guid.Empty, Nullable<T>, struct equality and ordering, and the opaque members. Every BclModel has a handler. A member with no manifest entry is not served here and goes down the path it always did.

/// <summary>Where a framework member is used, and what the handler needs to lower it.</summary>
internal sealed class BclSite
{
    /// <summary>The manifest entry of the member: the dispatcher sets it; a handler refuses a site without one.</summary>
    internal BclEntry? Entry { get; init; }

    internal string Gamma { get; init; } = "true";
    internal Location Location { get; init; } = Location.None;
    internal bool EmitObligations { get; init; }
    internal CfgSsaLowerer.BlockEnv? Env { get; init; }
    internal int InlineDepth { get; init; }

    // A construction, or a static member or property read
    internal IObjectCreationOperation? Creation { get; init; }
    internal ISymbol? Member { get; init; }

    // A call
    internal IInvocationOperation? Invocation { get; init; }
    internal SmtTypedTerm? Receiver { get; init; }
    internal IReadOnlyList<SmtTypedTerm> Arguments { get; init; } = Array.Empty<SmtTypedTerm>();

    // An operator (binary, or unary with Right null)
    internal BinaryOperatorKind OperatorKind { get; init; }
    internal UnaryOperatorKind UnaryKind { get; init; }
    internal bool IsOperator { get; init; }
    internal SmtTypedTerm? Left { get; init; }
    internal SmtTypedTerm? Right { get; init; }
    internal ITypeSymbol? ResultType { get; init; }

    // A conversion
    internal SmtTypedTerm? Operand { get; init; }
    internal ITypeSymbol? Target { get; init; }
    internal bool IsChecked { get; init; }
    internal bool ImplicitInCoalesce { get; init; }
    internal bool UserDefinedConversion { get; init; }
    internal string Syntax { get; init; } = string.Empty;
}

/// <summary>A handler lowers a site of the model it is registered for, or returns false when the call is not of the shape the model covers.</summary>
internal delegate bool BclHandler(CfgSsaLowerer lowerer, BclSite site, out SmtTypedTerm result);

/// <summary>The registry: <see cref="BclModel"/> to handler, and the lookups that find a member's entry.</summary>
internal static class BclRegistry
{
    private static readonly Dictionary<BclModel, BclHandler> Handlers = new()
    {
        [BclModel.Opaque] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerOpaqueMember(s, out r),
        [BclModel.DefaultConstruction] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFrameworkConstructionMember(s, BclModel.DefaultConstruction, out r),
        [BclModel.CompositeConstruction] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFrameworkConstructionMember(s, BclModel.CompositeConstruction, out r),
        [BclModel.TupleItem] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerTupleItemMember(s, out r),
        [BclModel.GuidEmpty] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerGuidEmptyMember(s, out r),
        [BclModel.NullableOperation] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNullableMember(s, out r),
        [BclModel.StructEquality] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStructEqualityMember(s, out r),
        [BclModel.StructOrdering] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStructOrderingMember(s, out r),
        [BclModel.DefaultEquality] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDefaultEqualityMember(s, out r),
        [BclModel.NumericAbs] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericAbs(s, out r),
        [BclModel.NumericMinMax] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericMinMax(s, out r),
        [BclModel.NumericClampSign] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericClampSign(s, out r),
        [BclModel.IntegerDivRem] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerIntegerDivRem(s, out r),
        [BclModel.IntegerBitOperation] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerIntegerBitOperation(s, out r),
        [BclModel.IntegerBigMul] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerIntegerBigMul(s, out r),
        [BclModel.NativeIntegerLimit] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNativeIntegerLimit(s, out r),
        [BclModel.CheckedConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerBclConversion(s, BclModel.CheckedConversion, out r),
        [BclModel.WideInteger] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerWideIntegerMember(s, out r),
        [BclModel.FloatIntrinsic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFloatIntrinsicMember(s, out r),
        [BclModel.FloatOperator] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFloatOperatorMember(s, out r),
        [BclModel.HalfArithmetic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerHalfArithmetic(s, out r),
        [BclModel.HalfConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerHalfConversion(s, out r),
        [BclModel.DecimalArithmetic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalArithmetic(s, out r),
        [BclModel.DecimalOperator] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalOperator(s, out r),
        [BclModel.DecimalRounding] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalRoundingMember(s, out r),
        [BclModel.DecimalConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerBclConversion(s, BclModel.DecimalConversion, out r),
        [BclModel.StringIntrinsic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringIntrinsicMember(s, out r),
        [BclModel.StringLength] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerModelledMemberRead(s, BclModel.StringLength, out r),
        [BclModel.StringEquality] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringEqualityMember(s, out r),
        [BclModel.StringConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringConversionMember(s, out r),
        [BclModel.RegexIsMatch] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerRegexIsMatchMember(s, out r),
        [BclModel.StringIndexer] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringIndexerMember(s, out r),
        [BclModel.StringEmpty] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringEmptyMember(s, out r),
        [BclModel.CharIntrinsic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCharIntrinsicMember(s, out r),
        [BclModel.InvariantParse] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerInvariantParseMember(s, out r),
        [BclModel.InvariantFormat] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerInvariantFormatMember(s, out r),
        [BclModel.CalendarConstruction] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCalendarConstructionMember(s, out r),
        [BclModel.CalendarStaticMember] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCalendarStaticMemberRead(s, out r),
        [BclModel.CalendarProperty] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerModelledMemberRead(s, BclModel.CalendarProperty, out r),
        [BclModel.CalendarComparison] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCalendarMember(s, BclModel.CalendarComparison, out r),
        [BclModel.CalendarArithmetic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCalendarMember(s, BclModel.CalendarArithmetic, out r),
        [BclModel.CalendarConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerCalendarConversionMember(s, out r),
        [BclModel.ImmutableEmpty] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableEmptyMember(s, out r),
        [BclModel.ImmutableCreate] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableCreateMember(s, out r),
        [BclModel.ImmutableSequenceUpdate] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableSequenceUpdateMember(s, out r),
        [BclModel.ImmutableSequenceProperty] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableSequencePropertyMember(s, out r),
        [BclModel.ImmutableIndexer] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableIndexerMember(s, out r),
        [BclModel.ImmutableDictionaryOperation] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableDictionaryMember(s, out r),
        [BclModel.ImmutableSetOperation] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableSetMember(s, out r),
        [BclModel.ImmutableSequenceOperation] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableSequenceOperationMember(s, out r),
        [BclModel.ImmutableSetAlgebra] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableSetAlgebraMember(s, out r),
        [BclModel.ImmutableStackQueue] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerImmutableStackQueueMember(s, out r),
        [BclModel.LinqQuery] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerLinqQueryMember(s, out r),
        [BclModel.SpanMember] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerSpanMember(s, out r),
        [BclModel.IndexRangeMember] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerIndexRangeMember(s, out r),
    };

    /// <summary>The models this registry serves.</summary>
    internal static IReadOnlyCollection<BclModel> Models => Handlers.Keys;

    /// <summary>The handler of a model, or null if the registry does not serve it (yet).</summary>
    internal static BclHandler? HandlerFor(BclModel model) => Handlers.TryGetValue(model, out var handler) ? handler : null;

    /// <summary>The entry and handler of a framework member, or false if the manifest has no entry for it or its model is not served here.</summary>
    internal static bool TryResolve(ISymbol? member, out BclEntry entry, out BclHandler handler)
    {
        entry = null!;
        handler = null!;
        if (member is null || BclManifest.Find(member) is not { } found || !Handlers.TryGetValue(found.Model, out var h))
        {
            return false;
        }

        entry = found;
        handler = h;
        return true;
    }

    /// <summary>
    /// Guards a handler: it must be reached only through its model's entry. A site with no entry, or an entry of another model,
    /// is a bug in the dispatch, and fails closed (the lowerer reports it as VER101).
    /// </summary>
    internal static BclEntry Require(BclSite site, params BclModel[] models)
    {
        if (site.Entry is not { } entry)
        {
            throw new ContractLoweringException("Internal error: a framework member reached its handler without a manifest entry; refusing it.");
        }

        if (Array.IndexOf(models, entry.Model) < 0)
        {
            throw new ContractLoweringException($"Internal error: '{entry.DocId}' is modelled as {entry.Model}, but reached the handler of {string.Join("/", models)}; refusing it.");
        }

        return entry;
    }

    private static string? TypeName(SpecialType type) => type switch
    {
        SpecialType.System_Decimal => "System.Decimal",
        SpecialType.System_Double => "System.Double",
        SpecialType.System_Single => "System.Single",
        SpecialType.System_String => "System.String",
        _ => null,
    };

    /// <summary>The documentation ID of the operator method <c>left op right</c> of decimal, double or float has (the language operator a built-in <c>a + b</c> stands for).</summary>
    internal static string? BinaryOperatorDocId(SpecialType type, BinaryOperatorKind kind)
    {
        var name = kind switch
        {
            BinaryOperatorKind.Add => "op_Addition",
            BinaryOperatorKind.Subtract => "op_Subtraction",
            BinaryOperatorKind.Multiply => "op_Multiply",
            BinaryOperatorKind.Divide => "op_Division",
            BinaryOperatorKind.Remainder => "op_Modulus",
            BinaryOperatorKind.Equals => "op_Equality",
            BinaryOperatorKind.NotEquals => "op_Inequality",
            BinaryOperatorKind.LessThan => "op_LessThan",
            BinaryOperatorKind.LessThanOrEqual => "op_LessThanOrEqual",
            BinaryOperatorKind.GreaterThan => "op_GreaterThan",
            BinaryOperatorKind.GreaterThanOrEqual => "op_GreaterThanOrEqual",
            _ => null,
        };
        return name is null || TypeName(type) is not { } t ? null : $"M:{t}.{name}({t},{t})";
    }

    /// <summary>The documentation ID of the operator method of a calendar type (<c>DateTime - TimeSpan</c>, <c>TimeSpan * double</c>), from the two operand types.</summary>
    internal static string? CalendarBinaryOperatorDocId(BinaryOperatorKind kind, CalendarTypeKind left, CalendarTypeKind right, bool leftIsDouble, bool rightIsDouble)
    {
        var name = kind switch
        {
            BinaryOperatorKind.Add => "op_Addition",
            BinaryOperatorKind.Subtract => "op_Subtraction",
            BinaryOperatorKind.Multiply => "op_Multiply",
            BinaryOperatorKind.Divide => "op_Division",
            BinaryOperatorKind.Equals => "op_Equality",
            BinaryOperatorKind.NotEquals => "op_Inequality",
            BinaryOperatorKind.LessThan => "op_LessThan",
            BinaryOperatorKind.LessThanOrEqual => "op_LessThanOrEqual",
            BinaryOperatorKind.GreaterThan => "op_GreaterThan",
            BinaryOperatorKind.GreaterThanOrEqual => "op_GreaterThanOrEqual",
            _ => null,
        };
        string? Operand(CalendarTypeKind k, bool isDouble) => k switch
        {
            CalendarTypeKind.DateOnly => "System.DateOnly",
            CalendarTypeKind.DateTime => "System.DateTime",
            CalendarTypeKind.DateTimeOffset => "System.DateTimeOffset",
            CalendarTypeKind.TimeSpan => "System.TimeSpan",
            CalendarTypeKind.TimeOnly => "System.TimeOnly",
            _ => isDouble ? "System.Double" : null,
        };
        var l = Operand(left, leftIsDouble);
        var r = Operand(right, rightIsDouble);
        var owner = left != CalendarTypeKind.None ? l : r;
        return name is null || l is null || r is null || owner is null ? null : $"M:{owner}.{name}({l},{r})";
    }

    /// <summary>The documentation ID of the <c>==</c>, <c>!=</c>, <c>&lt;</c>... operator method of <c>Guid</c> or <c>TimeOnly</c> (the structs the model compares as values), or null.</summary>
    internal static string? StructOperatorDocId(ITypeSymbol? type, BinaryOperatorKind kind)
    {
        var t = Verifiable.Shared.CheckedCodeRules.FrameworkName(type) is ("System.Guid" or "System.TimeOnly") and var name0 ? name0 : null;
        var name = kind switch
        {
            BinaryOperatorKind.Equals => "op_Equality",
            BinaryOperatorKind.NotEquals => "op_Inequality",
            BinaryOperatorKind.LessThan => "op_LessThan",
            BinaryOperatorKind.LessThanOrEqual => "op_LessThanOrEqual",
            BinaryOperatorKind.GreaterThan => "op_GreaterThan",
            BinaryOperatorKind.GreaterThanOrEqual => "op_GreaterThanOrEqual",
            _ => null,
        };
        return t is null || name is null ? null : $"M:{t}.{name}({t},{t})";
    }

    /// <summary>The documentation ID of the <c>Nullable&lt;T&gt;</c> conversion a lifted conversion stands for: unwrapping (<c>(int)n</c>) or wrapping (<c>int?</c> from <c>int</c>, or from another nullable).</summary>
    internal static string NullableConversionDocId(bool unwrapping) =>
        unwrapping ? "M:System.Nullable`1.op_Explicit(System.Nullable{`0})~`0" : "M:System.Nullable`1.op_Implicit(`0)~System.Nullable{`0}";

    /// <summary>The documentation ID of the <c>Nullable&lt;T&gt;</c> constructor of <paramref name="parameters"/> parameters (0 or 1).</summary>
    internal static string NullableConstructorDocId(int parameters) =>
        parameters == 1 ? "M:System.Nullable`1.#ctor(`0)" : "M:System.Nullable`1.#ctor";

    /// <summary>The documentation ID of the <c>Nullable&lt;T&gt;.HasValue</c> property.</summary>
    internal const string NullableHasValueDocId = "P:System.Nullable`1.HasValue";

    /// <summary>The documentation ID of the parameterless <c>Nullable&lt;T&gt;.GetValueOrDefault()</c>.</summary>
    internal const string NullableGetValueOrDefaultDocId = "M:System.Nullable`1.GetValueOrDefault";

    /// <summary>The documentation ID of the unary operator of decimal (<c>-x</c>, <c>+x</c>).</summary>
    internal static string? UnaryOperatorDocId(SpecialType type, UnaryOperatorKind kind)
    {
        var name = kind switch { UnaryOperatorKind.Minus => "op_UnaryNegation", UnaryOperatorKind.Plus => "op_UnaryPlus", _ => null };
        return name is null || TypeName(type) is not { } t ? null : $"M:{t}.{name}({t})";
    }
}

internal sealed partial class CfgSsaLowerer
{
    private static bool ServedByDecimalOrFloat(SpecialType t) => t is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;

    /// <summary>
    /// A call of a framework member the registry serves: <c>false</c> when the member has no manifest entry (or its model is served
    /// elsewhere), so the call goes down the path it always did. A member that has an entry and a handler is lowered by the handler,
    /// and refused (VER101) if the handler cannot lower this call.
    /// </summary>
    private bool TryLowerBclInvocation(IInvocationOperation inv, SmtTypedTerm? recv, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc,
        BlockEnv env, int inlineDepth, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        ThrowIfUnlistedWideIntegerMember(inv.TargetMethod, inv.Syntax);
        if (!BclRegistry.TryResolve(inv.TargetMethod, out var entry, out var handler))
        {
            // A member with no manifest entry keeps its old path. Two of these are modelled today although the manifest does not list
            // them (it lists what the A0 snapshot accepts): Math.Round(double, MidpointRounding) and the refusal of Equals/CompareTo(object)
            // on double and float (the message names the comparison). They go when the manifest lists them (a later A2 step).
            // The calendar members the manifest does not list (Equals/CompareTo(object), the overloads it leaves out) are the same.
            return (BclManifest.Find(inv.TargetMethod) is null &&
                    (TryLowerFloatIntrinsic(inv, recv, args, gamma, loc, emitObligations, out result) ||
                     TryLowerDecimalRounding(inv, args, loc, out result))) ||
                   TryLowerCalendarInvocation(inv, recv, args, gamma, env, emitObligations, inlineDepth, out result);
        }

        var site = new BclSite
        {
            Entry = entry, Invocation = inv, Receiver = recv, Arguments = args, Gamma = gamma, Location = loc, EmitObligations = emitObligations,
            Env = env, InlineDepth = inlineDepth,
        };
        // A Nullable<T> call that is not the HasValue getter of a modelled nullable, and an Equals the handler does not take, go on as they always did.
        return entry.Model is BclModel.NullableOperation or BclModel.StructEquality ? handler(this, site, out result) : RunBclHandler(handler, site, out result);
    }

    /// <summary>
    /// A call of a string or regex member, found before the arguments are lowered (the handlers lower them themselves). Returns
    /// false when the member is not of <paramref name="model"/>. A member with no served entry (<c>string.Join</c>,
    /// <c>string.StartsWith(string)</c>, the other <c>Regex.IsMatch</c> overloads) goes down the path it always did.
    /// </summary>
    private bool TryLowerBclEarlyInvocation(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, BclModel model, out SmtTypedTerm result)
    {
        result = default!;
        if (BclRegistry.TryResolve(inv.TargetMethod, out var entry, out var handler))
        {
            if (entry.Model != model)
            {
                return false;
            }

            var site = new BclSite
            {
                Entry = entry, Invocation = inv, Gamma = gamma, Location = inv.Syntax.GetLocation(), EmitObligations = emitObligations,
                Env = env, InlineDepth = inlineDepth,
            };
            // A Create the handler does not cover (its return type is no sequence) and a query it does not lower go on as they always did.
            return model is BclModel.ImmutableCreate or BclModel.LinqQuery ? handler(this, site, out result) : RunBclHandler(handler, site, out result);
        }

        switch (model)
        {
            case BclModel.RegexIsMatch:
                return TryLowerRegexIsMatch(inv, gamma, env, emitObligations, inlineDepth, out result);
            case BclModel.LinqQuery:
                return TryLowerUnlistedLinqOperator(inv);
            case BclModel.ImmutableCreate:
                return TryLowerUnlistedImmutableCreate(inv, gamma, env, emitObligations, inlineDepth, out result);
        }

        if (inv.TargetMethod.ContainingType?.SpecialType == SpecialType.System_String || StringIntrinsics.IsCharToString(inv.TargetMethod))
        {
            var strRecv = inv.Instance is not null ? LowerExpression(inv.Instance, gamma, env, emitObligations, inlineDepth) : null;
            return TryLowerStringIntrinsic(inv, strRecv, gamma, env, emitObligations, inlineDepth, out result);
        }

        return false;
    }

    private bool RunBclHandler(BclHandler handler, BclSite site, out SmtTypedTerm result)
    {
        if (!handler(this, site, out result))
        {
            throw new ContractLoweringException(
                $"'{(site.Syntax.Length > 0 ? site.Syntax : site.Invocation?.Syntax.ToString() ?? site.Entry!.DocId)}' is a framework member the analyzer models only for certain arguments ({site.Entry!.ArgumentGate ?? "see the manual"}); these arguments are not covered.");
        }

        return true;
    }

    /// <summary>
    /// A built-in or framework operator on double, float or decimal operands, found by the operator's documentation ID. Returns false
    /// when the manifest lists no such member (the arithmetic of double and float is the language's, not a library member).
    /// </summary>
    private bool TryLowerBclBinaryOperator(BinaryOperatorKind kind, SpecialType operandType, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType,
        string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (BclRegistry.BinaryOperatorDocId(operandType, kind) is not { } docId || !BclManifest.TryGet(docId, out var entry) ||
            BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, OperatorKind = kind, Left = left, Right = right, ResultType = resultType,
            Gamma = gamma, Location = loc, EmitObligations = emitObligations, Syntax = docId,
        };
        return RunBclHandler(handler, site, out result);
    }

    /// <summary>
    /// The numeric members the manifest does not list but the lowerer has always modelled (the A0 snapshot shows them as refused by the
    /// gatekeeper and modelled by the lowerer: the tuple <c>int.DivRem</c> and <c>long.DivRem</c>;
    /// the <c>nint</c> <c>Math</c> members, <c>DivRem</c> and <c>Equals</c> of <c>nint</c> and <c>nuint</c> are listed since #194). They keep their old path, with no handler and no entry, until the manifest lists them or the
    /// lowerer stops modelling them. A member the manifest lists never comes here.
    /// </summary>
    private bool TryLowerUnlistedNumericInvocation(IInvocationOperation inv, IReadOnlyList<SmtTypedTerm> argValues, string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (BclManifest.Find(method) is not null)
        {
            return false;
        }

        var containing = method.ContainingType;
        var site = new BclSite { Invocation = inv, Arguments = argValues, Gamma = gamma, Location = loc, EmitObligations = emitObligations };
        if (method.IsStatic && string.Equals(method.Name, "DivRem", StringComparison.Ordinal) &&
            (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(containing), "System.Math", StringComparison.Ordinal) || containing?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64) &&
            TryLowerDivRem(inv, argValues, gamma, loc, emitObligations, env: null, out result))
        {
            return true;
        }

        if (containing?.SpecialType is SpecialType.System_Decimal && LowerDecimalMethodCore(site, out result))
        {
            return true;
        }

        if (containing?.SpecialType is SpecialType.System_Decimal or SpecialType.System_Int32 or SpecialType.System_Int64 or
                SpecialType.System_UInt32 or SpecialType.System_UInt64 ||
            string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(containing), "System.Math", StringComparison.Ordinal))
        {
            return TryLowerMathWidthIntrinsic(method, argValues, gamma, loc, emitObligations, out result) ||
                   LowerNumericAbsCore(site, out result) || LowerNumericMinMaxCore(site, out result);
        }

        return false;
    }

    // ---- invocation handlers ----

    internal bool LowerNumericAbs(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.NumericAbs);
        return LowerNumericAbsCore(site, out result);
    }

    private bool LowerNumericAbsCore(BclSite site, out SmtTypedTerm result) => LowerNumericAbsAt(site, site.Gamma, out result);

    private bool LowerNumericAbsAt(BclSite site, string gamma, out SmtTypedTerm result)
    {
        result = default!;
        var method = site.Invocation!.TargetMethod;
        var argValues = site.Arguments;
        var loc = site.Location;
        if (method.Name != "Abs" || argValues.Count != 1)
        {
            return false;
        }

        if (_nativeBits is null && IsNativeInteger(method.ReturnType))
        {
            // Math.Abs(nint.MinValue) throws, and nint.MinValue is the process's (#194).
            return TryAtEachNativeWidth(gamma, (string g, out SmtTypedTerm r) => LowerNumericAbsAt(site, g, out r), out result);
        }

        var a = _translator.UnwrapRefinedIfApplicable(argValues[0]);
        var sort = _types.GetSort(a.Type);
        var zero = sort == "Real" ? "0.0" : sort == "Int" ? "0" : _translator.FormatIntLiteral(0, sort == "(_ BitVec 64)" ? 64 : 32);
        var lt = ContractExpressionTranslator.IsBitVecSort(sort) ? "bvslt" : "<";
        var neg = ContractExpressionTranslator.IsBitVecSort(sort) ? "bvneg" : "-";
        var checkAbs = ChecksThrowingOperations(site.EmitObligations);
        if (checkAbs && sort is "(_ BitVec 32)" or "(_ BitVec 64)")
        {
            // Math.Abs(MinValue) has no positive counterpart and throws OverflowException.
            var minVal = sort == "(_ BitVec 32)" ? "(_ bv2147483648 32)" : "(_ bv9223372036854775808 64)";
            EmitSafetyObligation("Overflow", "Math.Abs(MinValue) throws OverflowException", loc, gamma, $"(not (= {a.Term} {minVal}))");
        }
        else if (checkAbs && sort == "Int" && a.Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_IntPtr && TryGetIntegralRange(a.Type, out var absRange))
        {
            // Math.Abs(MinValue) has no positive counterpart and throws OverflowException.
            EmitSafetyObligation("Overflow", "Math.Abs(MinValue) throws OverflowException", loc, gamma,
                $"(=> {InRange(a.Term, absRange)} (not (= {a.Term} {absRange.Min})))");
        }
        else if (checkAbs && sort == "Int" && a.Type.SpecialType is SpecialType.System_Int16 or SpecialType.System_SByte &&
                 TryGetIntegralBounds(a.Type, out var smallMin, out _, out _, out _))
        {
            EmitSafetyObligation("Overflow", "Math.Abs(MinValue) throws OverflowException", loc, gamma,
                $"(not (= {a.Term} {CalendarArithmetic.FormatBigInt(smallMin)}))");
        }

        result = new SmtTypedTerm($"(ite ({lt} {a.Term} {zero}) ({neg} {a.Term}) {a.Term})", method.ReturnType);
        return true;
    }

    internal bool LowerNumericMinMax(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.NumericMinMax);
        return LowerNumericMinMaxCore(site, out result);
    }

    private bool LowerNumericMinMaxCore(BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        var method = site.Invocation!.TargetMethod;
        var argValues = site.Arguments;
        if (method.Name is not ("Max" or "Min") || argValues.Count != 2)
        {
            return false;
        }

        var (a, b, u) = _translator.UnifyNumericPair(argValues[0], argValues[1]);
        var isBv = ContractExpressionTranslator.IsBitVecSort(_types.GetSort(u));
        var cmp = method.Name == "Max" ? (isBv ? "bvsge" : ">=") : (isBv ? "bvsle" : "<=");
        result = new SmtTypedTerm($"(ite ({cmp} {a} {b}) {a} {b})", method.ReturnType);
        return true;
    }

    internal bool LowerNumericClampSign(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.NumericClampSign);
        return TryLowerMathWidthIntrinsic(site.Invocation!.TargetMethod, site.Arguments, site.Gamma, site.Location, site.EmitObligations, out result);
    }

    internal bool LowerIntegerDivRem(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.IntegerDivRem);
        return TryLowerDivRem(site.Invocation!, site.Arguments, site.Gamma, site.Location, site.EmitObligations, site.Env, out result);
    }

    internal bool LowerFloatIntrinsicMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.FloatIntrinsic);
        return TryLowerFloatIntrinsic(site.Invocation!, site.Receiver, site.Arguments, site.Gamma, site.Location, site.EmitObligations, out result);
    }

    internal bool LowerDecimalRoundingMember(BclSite site, out SmtTypedTerm result)
    {
        // The argument gate (the digits argument a constant in 0..28, a constant MidpointRounding) is enforced inside: it refuses (VER101).
        BclRegistry.Require(site, BclModel.DecimalRounding);
        return TryLowerDecimalRounding(site.Invocation!, site.Arguments, site.Location, out result);
    }

    // ---- operators ----

    internal bool LowerFloatOperatorMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.FloatOperator);
        var (l, r, u) = _translator.UnifyNumericPair(site.Left!, site.Right!);
        result = LowerFloatOperator(site.OperatorKind, l, r, _types.GetSort(u), site.ResultType!, site.EmitObligations);
        return true;
    }

    /// <summary>decimal <c>+ - * / %</c> (the operators, and the <c>Add</c>, <c>Subtract</c>, ... methods).</summary>
    internal bool LowerDecimalArithmetic(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.DecimalArithmetic);
        result = default!;
        if (!site.IsOperator)
        {
            return LowerDecimalMethodCore(site, out result);
        }

        return LowerDecimalOperatorArithmetic(site, out result);
    }

    private bool LowerDecimalMethodCore(BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        {
            var method = site.Invocation!.TargetMethod;
            if (!method.IsStatic || site.Arguments.Count != 2 || method.Parameters.Any(pm => pm.Type.SpecialType != SpecialType.System_Decimal))
            {
                return false;
            }

            var decKind = method.Name switch
            {
                "Add" => BinaryOperatorKind.Add,
                "Subtract" => BinaryOperatorKind.Subtract,
                "Multiply" => BinaryOperatorKind.Multiply,
                "Divide" => BinaryOperatorKind.Divide,
                "Remainder" => BinaryOperatorKind.Remainder,
                _ => BinaryOperatorKind.None,
            };
            if (decKind == BinaryOperatorKind.None)
            {
                return false;
            }

            result = LowerBinaryOperator(decKind, site.Arguments[0], site.Arguments[1], method.ReturnType, site.Gamma, site.Location, site.EmitObligations);
            return true;
        }
    }

    private bool LowerDecimalOperatorArithmetic(BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        var kind = site.OperatorKind;
        var (lTerm, rTerm, _) = _translator.UnifyNumericPair(site.Left!, site.Right!);
        var loc = site.Location;
        if (ChecksThrowingOperations(site.EmitObligations) && kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide &&
            !DecimalResultCertainlyFits(kind, lTerm, rTerm))
        {
            // decimal arithmetic throws OverflowException when the result does not fit, in every arithmetic mode
            // (`unchecked` does not apply to it). The analyzer's decimal is an exact real, and C# rounds an exact result
            // to 28-29 significant digits, which never moves a value that is within +-MaxValue outside it. So requiring the
            // exact result to be within +-MaxValue is sound; it may reject a result just past MaxValue that would round back.
            var dop = kind switch { BinaryOperatorKind.Add => "+", BinaryOperatorKind.Subtract => "-", BinaryOperatorKind.Multiply => "*", _ => "/" };
            var exactDec = kind == BinaryOperatorKind.Divide ? $"(/ {lTerm} (ite (= {rTerm} 0.0) 1.0 {rTerm}))" : $"({dop} {lTerm} {rTerm})";
            var inDec = $"(and (<= {DecimalMinTerm} {exactDec}) (<= {exactDec} {DecimalMaxTerm}))";
            var operandsDec = $"(and (<= {DecimalMinTerm} {lTerm}) (<= {lTerm} {DecimalMaxTerm}) (<= {DecimalMinTerm} {rTerm}) (<= {rTerm} {DecimalMaxTerm}))";
            EmitSafetyObligation("Overflow", $"decimal {kind} must stay within decimal.MinValue..MaxValue (OverflowException)", loc, site.Gamma, $"(=> {operandsDec} {inDec})");
        }

        if (kind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder && ChecksThrowingOperations(site.EmitObligations))
        {
            EmitSafetyObligation("DivisionByZero", "Divisor must be non-zero", loc, site.Gamma, $"(not (= {rTerm} 0.0))");
        }

        // decimal + - * / round (#143, #163) unless the exact result certainly fits (see DecimalResult and docs/trusted-core.md).
        if (kind is BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide or BinaryOperatorKind.Add or BinaryOperatorKind.Subtract)
        {
            result = new SmtTypedTerm(DecimalResult(kind, lTerm, rTerm, loc), site.ResultType!);
            return true;
        }

        if (kind == BinaryOperatorKind.Remainder)
        {
            result = new SmtTypedTerm(RealRemainder(lTerm, rTerm), site.ResultType!);
            return true;
        }

        return false;
    }

    /// <summary>decimal comparisons, <c>==</c> and <c>!=</c>, and unary <c>-</c> and <c>+</c>.</summary>
    internal bool LowerDecimalOperator(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.DecimalOperator);
        result = default!;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        if (site.Left is null)
        {
            // Unary: the operand is in site.Operand.
            var operand = site.Operand!;
            if (site.UnaryKind == UnaryOperatorKind.Plus)
            {
                result = operand;
                return true;
            }

            var u = _translator.UnwrapRefinedIfApplicable(operand);
            PropagateDecimalNegation(u.Term, $"(- {u.Term})");
            result = new SmtTypedTerm($"(- {u.Term})", u.Type);
            return true;
        }

        if (site.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
        {
            result = LowerStructuralEquality(site.OperatorKind, site.Left, site.Right!);
            return true;
        }

        var (lTerm, rTerm, _) = _translator.UnifyNumericPair(site.Left, site.Right!);
        string op;
        switch (site.OperatorKind)
        {
            case BinaryOperatorKind.LessThan: op = "<"; break;
            case BinaryOperatorKind.LessThanOrEqual: op = "<="; break;
            case BinaryOperatorKind.GreaterThan: op = ">"; break;
            case BinaryOperatorKind.GreaterThanOrEqual: op = ">="; break;
            default: return false;
        }

        RecordDecimalPoint(lTerm, site.Location);
        RecordDecimalPoint(rTerm, site.Location);
        result = new SmtTypedTerm(DecimalComparison(op, lTerm, rTerm), boolType);
        return true;
    }

    /// <summary>The structural <c>==</c> / <c>!=</c> of two values whose type the model can compare.</summary>
    private SmtTypedTerm LowerStructuralEquality(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right)
    {
        ThrowIfEqualityUnmodeled(left.Type, viaOperator: false);
        ThrowIfEqualityUnmodeled(right.Type, viaOperator: false);
        var (lEq, rEq, _) = _translator.UnifyForComparison(left, right);
        var eq = SymbolEqualityComparer.Default.Equals(left.Type, right.Type) ? EqualityTerm(lEq, rEq, left.Type) : $"(= {lEq} {rEq})";
        return new SmtTypedTerm(kind == BinaryOperatorKind.Equals ? eq : $"(not {eq})", _compilation.GetSpecialType(SpecialType.System_Boolean));
    }

    /// <summary>
    /// A unary <c>-</c> or <c>+</c> on a decimal, through the manifest. False when the operand is not a decimal.
    /// </summary>
    private bool TryLowerBclUnaryOperator(UnaryOperatorKind kind, SmtTypedTerm operand, IUnaryOperation un, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        var unwrapped = _translator.UnwrapRefinedIfApplicable(operand);
        if (unwrapped.Type.SpecialType != SpecialType.System_Decimal ||
            BclRegistry.UnaryOperatorDocId(SpecialType.System_Decimal, kind) is not { } docId || !BclManifest.TryGet(docId, out var entry) ||
            BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, UnaryKind = kind, Operand = operand, Gamma = gamma, Location = un.Syntax.GetLocation(),
            EmitObligations = emitObligations, Syntax = docId,
        };
        return RunBclHandler(handler, site, out result);
    }

    // ---- conversions ----

    /// <summary>
    /// A conversion through a framework operator method (decimal to and from the integers, double and float; the checked
    /// conversions of <c>Int128</c>, <c>UInt128</c> and <c>Half</c>), found by the operator's documentation ID. False when the
    /// operator is not a manifest member of these models, or when the conversion is only a value-preserving one the caller finishes.
    /// </summary>
    private bool TryLowerBclConversion(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target, bool isChecked, bool implicitInCoalesce, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (conv.OperatorMethod is not { } op)
        {
            return false;
        }

        if (!BclRegistry.TryResolve(op, out var entry, out var handler))
        {
            // The manifest does not list DateTime to DateTimeOffset (it lists what the A0 snapshot accepts, and this is refused), but its
            // model is CalendarConversion: the conversion is refused by that handler, with an entry-less site, until the manifest lists it.
            if (conv.Conversion.IsUserDefined &&
                op.OriginalDefinition.GetDocumentationCommentId() == "M:System.DateTimeOffset.op_Implicit(System.DateTime)~System.DateTimeOffset" &&
                BclRegistry.HandlerFor(BclModel.CalendarConversion) is not null)
            {
                RefuseDateTimeToOffsetConversion(conv.Syntax.ToString());
            }

            return false;
        }

        if (entry.Model is not (BclModel.DecimalConversion or BclModel.CheckedConversion or BclModel.CalendarConversion or BclModel.StringConversion or
            BclModel.HalfConversion or BclModel.IndexRangeMember))
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, Operand = inner, Target = target, IsChecked = isChecked, ImplicitInCoalesce = implicitInCoalesce, Gamma = gamma, Location = conv.Syntax.GetLocation(),
            EmitObligations = emitObligations, Syntax = conv.Syntax.ToString(),
        };
        // A Half conversion the handler cannot lower (a lifted one, say) is refused, not left to the generic tail.
        return entry.Model is BclModel.HalfConversion or BclModel.IndexRangeMember ? RunBclHandler(handler, site, out result) : handler(this, site, out result);
    }

    /// <summary>
    /// The conversions of the decimal and checked-conversion models. Returns false for a conversion that is only a change of
    /// representation (an integer to decimal), which the caller's generic tail does.
    /// </summary>
    internal bool LowerBclConversion(BclSite site, BclModel model, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, model);
        var inner = site.Operand!;
        var target = site.Target!;
        if (!SymbolEqualityComparer.Default.Equals(inner.Type, target) &&
            !_types.TryGetNullableInfo(inner.Type, out _, out _, out _) && !_types.TryGetNullableInfo(target, out _, out _, out _) &&
            TryLowerIntegralOrEnumConversion(inner, target, site.IsChecked, site.Gamma, site.Location, out result))
        {
            return true;
        }

        if (TryLowerIntegralToFloat(inner, target, out result))
        {
            return true;
        }

        return TryLowerFloatDecimalConversion(inner, target, site.Syntax, site.Gamma, site.Location, site.EmitObligations, out result);
    }

    // ---- string, regex and calendar handlers (step A2b) ----

    internal bool LowerStringIntrinsicMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.StringIntrinsic);
        var inv = site.Invocation!;
        var recv = inv.Instance is not null ? LowerExpression(inv.Instance, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth) : null;
        return TryLowerStringIntrinsic(inv, recv, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
    }

    internal bool LowerRegexIsMatchMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.RegexIsMatch);
        return TryLowerRegexIsMatch(site.Invocation!, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
    }

    internal bool LowerStringEqualityMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.StringEquality);
        result = LowerStructuralEquality(site.OperatorKind, site.Left!, site.Right!);
        return true;
    }

    /// <summary>The implicit conversion of a string to <c>ReadOnlySpan&lt;char&gt;</c>: the span is the string, as the generic tail of a conversion makes it.</summary>
    internal bool LowerStringConversionMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.StringConversion);
        result = site.ImplicitInCoalesce ? ConvertNullableValue(site.Operand!, site.Target!) : _translator.ConvertTo(site.Operand!, site.Target!);
        return true;
    }

    internal bool LowerCalendarConstructionMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.CalendarConstruction);
        return TryLowerCalendarObjectCreation(site.Creation!, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
    }

    internal bool LowerCalendarStaticMemberRead(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.CalendarStaticMember);
        var member = site.Member!;
        return TryLowerCalendarStaticMember(member.ContainingType, member.Name, site.ResultType!, out result);
    }

    /// <summary>The read of an instance property whose value the translator states: <c>string.Length</c> and the properties of the calendar types.</summary>
    internal bool LowerModelledMemberRead(BclSite site, BclModel model, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, model);
        return TryReadModelledMember(site.Receiver!, site.Member!.Name, site.Gamma, out result, site.Member);
    }

    /// <summary>The calendar handler of the comparison and arithmetic models: a call, a unary minus or a binary operator.</summary>
    internal bool LowerCalendarMember(BclSite site, BclModel model, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, model);
        if (site.Invocation is { } inv)
        {
            return TryLowerCalendarInvocation(inv, site.Receiver, site.Arguments, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
        }

        if (site.Right is null)
        {
            result = default!;
            if (site.UnaryKind != UnaryOperatorKind.Minus || site.Operand is not { } operand)
            {
                return false;
            }

            EmitSafetyObligation("Overflow", $"TimeSpan unary negation overflow on TimeSpan.MinValue in '{site.Syntax}'", site.Location, site.Gamma,
                $"(not (= {operand.Term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}))");
            result = new SmtTypedTerm($"(- {operand.Term})", operand.Type);
            return true;
        }

        return TryLowerCalendarBinaryOperator(site.OperatorKind, site.Left!, site.Right, site.ResultType!, site.Gamma, site.Location, out result);
    }

    /// <summary>The implicit conversion of <c>DateTime</c> to <c>DateTimeOffset</c> is refused: its offset is the local time zone's.</summary>
    internal bool LowerCalendarConversionMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.CalendarConversion);
        RefuseDateTimeToOffsetConversion(site.Syntax);
        result = default!;
        return false;
    }

    private static void RefuseDateTimeToOffsetConversion(string syntax) =>
        // The offset of a DateTime of kind Local or Unspecified is the local time zone's, and the conversion throws
        // ArgumentOutOfRangeException near the ends of the range, in a zone that has an offset. The model of DateTime has
        // no kind and no zone, so neither the offset nor the throw can be stated (#131).
        throw new ContractLoweringException(
            $"'{syntax}' converts a DateTime to a DateTimeOffset: its offset is the local time zone's and it throws near the ends of the range in some zones, which the prover does not model. Build the value with 'new DateTimeOffset(...)' or 'DateTimeOffset.UnixEpoch.Add(...)'.");

    // ---- construction, tuple items, Guid.Empty, Nullable<T>, structural equality and ordering, opaque members (step A2d) ----

    /// <summary>
    /// A member that is total and has no model of its own, kept as a fresh value on purpose: a call (<c>char.IsDigit(c)</c>), a static
    /// field (<c>string.Empty</c>) or an instance property (<c>IReadOnlyCollection&lt;T&gt;.Count</c>). Each is lowered exactly as an
    /// unlisted member of that shape always was.
    /// </summary>
    internal bool LowerOpaqueMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.Opaque);
        result = default!;
        if (site.Invocation is { } inv)
        {
            result = LowerHelperCallOnce(inv.TargetMethod, site.Receiver, site.Arguments, site.Gamma, site.Location, site.EmitObligations, site.InlineDepth);
            if (result.Type.SpecialType == SpecialType.System_String)
            {
                // A total member's `string` is not null (the ToString() of an unsigned integer, #356): the result is a fresh symbol,
                // so stating it is not null constrains nothing else. A string's annotation is not trusted elsewhere, so it is stated here.
                var strSort = SmtSort.Datatype("VerStr");
                var notNull = SmtTerm.Terms.Not(SmtTerm.Terms.Eq(SmtTerm.Terms.Var(result.Term, strSort), SmtTerm.Terms.Var("str-null", strSort)));
                AssumeModelled(SmtPrinter.Print(notNull), PremiseKind.NonNullReference, "total member's string is not null", site.Location);
                _knownNonNullTerms.Add(result.Term);
            }
            return true;
        }

        switch (site.Member)
        {
            case IFieldSymbol { IsStatic: true } field:
                result = field.HasConstantValue
                    ? FormatConstantScalarValue(field.ConstantValue, field.Type)
                    : LowerOpaqueStaticField(field, site.Location, site.EmitObligations);
                return true;
            case IPropertySymbol { IsStatic: false } prop when site.Receiver is { } receiver:
                result = ResolveMemberAccess(receiver, prop, site.Location, site.EmitObligations, site.InlineDepth, site.Gamma);
                return true;
        }

        return false;
    }

    /// <summary>A call whose body or contract is lowered at the call, guarded against recursion (the end of <c>LowerInvocation</c>).</summary>
    private SmtTypedTerm LowerHelperCallOnce(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc, bool emitObligations, int inlineDepth)
    {
        if (!_expandingCalls.Add(method.OriginalDefinition))
        {
            throw new ContractLoweringException($"Recursive specification expansion of '{method.Name}' is not supported.");
        }

        try
        {
            return LowerHelperCall(method, receiver, args, gamma, loc, emitObligations, inlineDepth);
        }
        finally
        {
            _expandingCalls.Remove(method.OriginalDefinition);
        }
    }

    /// <summary>
    /// A static field with no constant value is a value the model knows nothing about: the same on every read of a <c>static readonly</c> one
    /// (it never changes after its initializer), a fresh one for another. Not available in a specification. Reading it
    /// runs the static initialization of its type first, so that must be checked (#250, #350); every read of a static
    /// field that is not a constant comes here.
    /// </summary>
    private SmtTypedTerm LowerOpaqueStaticField(IFieldSymbol field, Location loc, bool emitObligations)
    {
        RequireCheckedStaticInitialization(field.ContainingType);
        if (!emitObligations)
            throw new ContractLoweringException($"Unsupported static field '{field.Name}' in specification.");
        if (field.IsReadOnly && _inQuantifierDepth == 0)
        {
            // A static readonly field never changes after its initializer, so every read sees the same unknown value.
            if (!_staticReadonlyFields.TryGetValue(field, out var cached))
            {
                cached = FreshValue("fld", new SmtTypedTerm(_types.GetDefaultTerm(field.Type), field.Type), Origin.CheckedCode);
                AssumeAnnotatedNotNull(cached, loc);
                _staticReadonlyFields[field] = cached;
            }
            return cached;
        }
        return FreshValue("fld", new SmtTypedTerm(_types.GetDefaultTerm(field.Type), field.Type), Origin.CheckedCode);
    }

    /// <summary>The constructors of the default-construction and composite-construction models: the construction the lowerer builds for any struct or record.</summary>
    internal bool LowerFrameworkConstructionMember(BclSite site, BclModel model, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, model);
        result = LowerStoredConstruction(site.Creation!, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth);
        return true;
    }

    /// <summary>A field of a <c>ValueTuple</c>: read from the composite, as every field of a composite is.</summary>
    internal bool LowerTupleItemMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.TupleItem);
        result = ResolveMemberAccess(site.Receiver!, site.Member!, site.Location, site.EmitObligations, site.InlineDepth, site.Gamma);
        return true;
    }

    /// <summary><c>Guid.Empty</c> is the all-zero Guid, which the model holds as 0.</summary>
    internal bool LowerGuidEmptyMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.GuidEmpty);
        result = new SmtTypedTerm("0", site.ResultType!);
        return true;
    }

    /// <summary>
    /// <c>Nullable&lt;T&gt;</c>: the constructors, the <c>HasValue</c> and <c>Value</c> properties (<c>Value</c> of an empty one throws, an obligation),
    /// the <c>get_HasValue</c> call the control-flow graph makes for <c>??=</c>, and the lifted conversions. False where the site is not one of these.
    /// </summary>
    internal bool LowerNullableMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.NullableOperation);
        result = default!;
        if (site.Creation is { } creation)
        {
            var targetType = creation.Type!;
            if (creation.Constructor is { Parameters.Length: 1 } &&
                targetType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                _types.TryGetNullableInfo(targetType, out _, out var newOptId, out var newPayload) &&
                creation.Arguments.Length == 1)
            {
                // `new T?(v)` holds v (#131): it used to be the default, null.
                var payload = _translator.ConvertTo(LowerExpression(creation.Arguments[0].Value, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth), newPayload!);
                // The payload's parts as its value has them (#347).
                result = new SmtTypedTerm($"(opt-some-{newOptId} {payload.Term})", _translator.PartsAsKnown(payload.Type, targetType));
                return true;
            }

            result = LowerStoredConstruction(creation, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth);
            return true;
        }

        if (site.Invocation is { } inv)
        {
            // The CFG for `x ??= v` on a nullable value type tests `x.HasValue` with a call of its getter (#131: it used to
            // be an unknown bool; an unmodelled framework member is refused now).
            if (site.Entry!.DocId == BclRegistry.NullableGetValueOrDefaultDocId && site.Receiver is { } defaultRecv && inv.Arguments.Length == 0 &&
                _types.TryGetNullableInfo(defaultRecv.Type, out _, out var defaultOptId, out var defaultPayload))
            {
                // `x.GetValueOrDefault()` is the payload, or the payload type's zero value for an empty nullable; it never throws. The
                // control-flow graph for `nullable ?? fallback` extracts the present payload with this call.
                result = new SmtTypedTerm($"(ite {NullTest(defaultRecv)} {ZeroValue(defaultPayload!, $"'{inv.Syntax}'").Term} (opt-val-{defaultOptId} {defaultRecv.Term}))", defaultPayload!);
                return true;
            }

            if (site.Entry!.DocId != BclRegistry.NullableHasValueDocId || site.Receiver is not { } hasValueRecv || inv.Arguments.Length != 0 ||
                !_types.TryGetNullableInfo(hasValueRecv.Type, out _, out _, out _))
            {
                return false;
            }

            result = new SmtTypedTerm($"(not {NullTest(hasValueRecv)})", _compilation.GetSpecialType(SpecialType.System_Boolean));
            return true;
        }

        if (site.Operand is not null)
        {
            return LowerNullableConversion(site, out result);
        }

        if (site.Member is IPropertySymbol prop && site.Receiver is { } recv)
        {
            if (prop.Name == "Value" && ChecksThrowingOperations(site.EmitObligations) && _types.TryGetNullableInfo(recv.Type, out _, out var valOptId, out _))
            {
                EmitSafetyObligation("Precondition", $"Nullable must have a value for '{site.Syntax}'", site.Location, site.Gamma, $"(not (= {recv.Term} opt-none-{valOptId}))");
            }

            result = ResolveMemberAccess(recv, prop, site.Location, site.EmitObligations, site.InlineDepth, site.Gamma);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A conversion that wraps into, unwraps from or lifts across <c>Nullable&lt;T&gt;</c> (found by the operator's documentation ID, as the
    /// compiler's lifted conversions have no operator method). False when neither side is nullable, or when the model has no
    /// conversion for the shape: the caller's generic tail follows.
    /// </summary>
    private bool TryLowerBclNullableConversion(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target, bool isChecked, bool implicitInCoalesce, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (SymbolEqualityComparer.Default.Equals(inner.Type, target))
        {
            return false;
        }

        var sourceNullable = _types.TryGetNullableInfo(inner.Type, out _, out _, out _);
        var targetNullable = _types.TryGetNullableInfo(target, out _, out _, out _);
        if (!sourceNullable && !targetNullable ||
            !BclManifest.TryGet(BclRegistry.NullableConversionDocId(unwrapping: sourceNullable && !targetNullable), out var entry) ||
            BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, Operand = inner, Target = target, IsChecked = isChecked, ImplicitInCoalesce = implicitInCoalesce, UserDefinedConversion = conv.Conversion.IsUserDefined,
            Gamma = gamma, Location = conv.Syntax.GetLocation(), EmitObligations = emitObligations, Syntax = conv.Syntax.ToString(),
        };
        return handler(this, site, out result);
    }

    private bool LowerNullableConversion(BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        var inner = site.Operand!;
        var target = site.Target!;
        var gamma = site.Gamma;
        var loc = site.Location;
        var convChecked = site.IsChecked;
        var inCoalesce = site.ImplicitInCoalesce;
        if (SymbolEqualityComparer.Default.Equals(inner.Type, target))
        {
            return false;
        }

        if (_types.TryGetNullableInfo(inner.Type, out _, out var srcId, out var srcType) &&
            _types.TryGetNullableInfo(target, out _, out var dstId, out var dstType))
        {
            var payload = new SmtTypedTerm($"(opt-val-{srcId} {inner.Term})", srcType!);
            var nonNullGamma = CombineAnd(gamma, $"(not (= {inner.Term} opt-none-{srcId}))");
            SmtTypedTerm converted;
            if (TryLowerIntegralOrEnumConversion(payload, dstType!, convChecked, nonNullGamma, loc, out var convPayload))
            {
                converted = convPayload;
            }
            else if (inCoalesce)
            {
                converted = ConvertNullableValue(payload, dstType!);
            }
            else
            {
                converted = _translator.ConvertTo(payload, dstType!);
            }
            result = new SmtTypedTerm($"(ite (= {inner.Term} opt-none-{srcId}) opt-none-{dstId} (opt-some-{dstId} {converted.Term}))", _translator.PartsAsKnown(converted.Type, target));
            return true;
        }

        if (!_types.TryGetNullableInfo(inner.Type, out _, out _, out _) &&
            _types.TryGetNullableInfo(target, out _, out var targetOptId, out var targetInner) &&
            TryLowerIntegralOrEnumConversion(inner, targetInner!, convChecked, gamma, loc, out var innerConverted))
        {
            result = new SmtTypedTerm($"(opt-some-{targetOptId} {innerConverted.Term})", target);
            return true;
        }

        if (_types.TryGetNullableInfo(inner.Type, out _, out var unwrapSrcId, out var unwrapSrcType) &&
            !_types.TryGetNullableInfo(target, out _, out _, out _) &&
            !site.UserDefinedConversion)
        {
            // `(int)x` on an int?: throws InvalidOperationException when x is empty, else the payload converted.
            // An explicit cast inside `??` (e.g. `b ?? (int)a`) still throws on null and must be checked.
            if (!inCoalesce && ChecksThrowingOperations(site.EmitObligations))
            {
                EmitSafetyObligation("Precondition", $"Nullable must have a value for the cast in '{site.Syntax}'", loc, gamma, $"(not (= {inner.Term} opt-none-{unwrapSrcId}))");
            }
            var unwrapped = new SmtTypedTerm($"(opt-val-{unwrapSrcId} {inner.Term})", unwrapSrcType!);
            if (SymbolEqualityComparer.Default.Equals(unwrapSrcType, target))
            {
                result = unwrapped;
                return true;
            }
            var unwrapNonNullGamma = CombineAnd(gamma, $"(not (= {inner.Term} opt-none-{unwrapSrcId}))");
            if (TryLowerIntegralOrEnumConversion(unwrapped, target, convChecked, unwrapNonNullGamma, loc, out var unwrapConverted))
            {
                result = unwrapConverted;
                return true;
            }
            result = inCoalesce ? ConvertNullableValue(unwrapped, target) : _translator.ConvertTo(unwrapped, target);
            return true;
        }

        return false;
    }

    /// <summary><c>==</c> and <c>!=</c> of a struct the model compares as a value (<c>Guid</c>, <c>TimeOnly</c>), and the <c>Equals</c> of those and of <c>ValueTuple</c>: the structural rule (<c>StructuralModel.Classify</c>).</summary>
    internal bool LowerStructEqualityMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.StructEquality);
        result = default!;
        if (site.IsOperator)
        {
            result = LowerStructuralEquality(site.OperatorKind, site.Left!, site.Right!);
            return true;
        }

        if (site.Invocation is { } inv && !inv.TargetMethod.IsStatic && site.Receiver is { } receiver && site.Arguments.Count == 1)
        {
            result = LowerStructuralEquals(inv, inv.TargetMethod, receiver, site.Arguments[0], site.Gamma, site.Location, site.EmitObligations);
            return true;
        }

        return false;
    }

    /// <summary><c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c> of <c>Guid</c> and <c>TimeOnly</c>, which the model holds as integers.</summary>
    internal bool LowerStructOrderingMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.StructOrdering);
        var (lTerm, rTerm, unified) = _translator.UnifyNumericPair(site.Left!, site.Right!);
        result = LowerOrdering(site.OperatorKind, lTerm, rTerm, ContractExpressionTranslator.IsBitVecSort(_types.GetSort(unified)));
        return true;
    }

    private SmtTypedTerm LowerOrdering(BinaryOperatorKind kind, string lTerm, string rTerm, bool isBv)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        return kind switch
        {
            BinaryOperatorKind.LessThan => new SmtTypedTerm($"({(isBv ? "bvslt" : "<")} {lTerm} {rTerm})", boolType),
            BinaryOperatorKind.LessThanOrEqual => new SmtTypedTerm($"({(isBv ? "bvsle" : "<=")} {lTerm} {rTerm})", boolType),
            BinaryOperatorKind.GreaterThan => new SmtTypedTerm($"({(isBv ? "bvsgt" : ">")} {lTerm} {rTerm})", boolType),
            _ => new SmtTypedTerm($"({(isBv ? "bvsge" : ">=")} {lTerm} {rTerm})", boolType),
        };
    }

    /// <summary>A <c>==</c>, <c>!=</c>, <c>&lt;</c>... on <c>Guid</c> or <c>TimeOnly</c>, found by the operator's documentation ID. False for any other operand type.</summary>
    private bool TryLowerBclStructOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if ((BclRegistry.StructOperatorDocId(left.Type, kind) ?? BclRegistry.StructOperatorDocId(right.Type, kind)) is not { } docId ||
            !BclManifest.TryGet(docId, out var entry) || BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, OperatorKind = kind, Left = left, Right = right, ResultType = resultType,
            Gamma = gamma, Location = loc, EmitObligations = emitObligations, Syntax = docId,
        };
        return RunBclHandler(handler, site, out result);
    }

    // ---- dispatch of the calendar and string sites that are not calls

    /// <summary>
    /// A constructor of a framework type the manifest lists: a calendar type, a struct's <c>new S()</c> (all zero), a tuple or
    /// <c>KeyValuePair</c>, or <c>Nullable&lt;T&gt;</c>. The entry is the constructor's, or, for a struct with no constructor symbol of its
    /// own, the type's <c>#ctor</c> (<see cref="BclManifest.KeyOfDefaultConstruction"/>). A constructor the manifest does not list keeps the
    /// old path (a calendar one the model refuses, VER101; any other is refused by the gate in <c>LowerObjectCreation</c>).
    /// </summary>
    private bool TryLowerBclObjectCreation(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        var ctor = objCreate.Constructor;
        BclEntry? entry = null;
        if (ctor is not null && BclManifest.Find(ctor) is { } byCtor)
        {
            entry = byCtor;
        }
        else if ((ctor is null || (ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 0)) &&
                 objCreate.Type is INamedTypeSymbol { IsValueType: true } valueType && VerifiableSymbolHelpers.IsFrameworkType(valueType) &&
                 BclManifest.KeyOfDefaultConstruction(valueType) is { } defaultKey && BclManifest.TryGet(defaultKey, out var byType))
        {
            entry = byType;
        }

        if (entry is not null && BclRegistry.HandlerFor(entry.Model) is { } handler)
        {
            // A framework constructor the prover does not model is refused by the gate in LowerObjectCreation, whatever the manifest says.
            if (entry.Model is not BclModel.CalendarConstruction && !VerifiableSymbolHelpers.IsModelledFrameworkConstruction(objCreate.Type!, ctor))
            {
                return false;
            }

            if (entry.Model is not (BclModel.CalendarConstruction or BclModel.DefaultConstruction or BclModel.CompositeConstruction or BclModel.NullableOperation))
            {
                return false;
            }

            var site = new BclSite
            {
                Entry = entry, Creation = objCreate, Gamma = gamma, Location = objCreate.Syntax.GetLocation(), EmitObligations = emitObligations,
                Env = env, InlineDepth = inlineDepth,
            };
            return RunBclHandler(handler, site, out result);
        }

        return TryLowerCalendarObjectCreation(objCreate, gamma, env, emitObligations, inlineDepth, out result);
    }

    /// <summary>
    /// A static property or field the manifest lists: of a calendar type (<c>DateTime.MaxValue</c>, <c>TimeSpan.Zero</c>), an immutable collection's
    /// <c>Empty</c>, <c>Guid.Empty</c>, or an opaque one (<c>string.Empty</c>). One the manifest does not list (the <c>TicksPer*</c> constants) keeps the old path.
    /// </summary>
    private bool TryLowerBclStaticMember(ISymbol member, ITypeSymbol memberType, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (member.ContainingType is null)
        {
            return false;
        }

        if (BclRegistry.TryResolve(member, out var entry, out var handler))
        {
            var site = new BclSite { Entry = entry, Member = member, ResultType = memberType, Syntax = member.Name, Location = loc, EmitObligations = emitObligations };
            if (entry.Model is BclModel.ImmutableEmpty or BclModel.GuidEmpty or BclModel.StringEmpty)
            {
                return handler(this, site, out result);
            }

            if (entry.Model is not (BclModel.CalendarStaticMember or BclModel.Opaque or BclModel.NativeIntegerLimit or BclModel.WideInteger or BclModel.IndexRangeMember))
            {
                return false;
            }

            return RunBclHandler(handler, site, out result);
        }

        return TryLowerCalendarStaticMember(member.ContainingType, member.Name, memberType, out result);
    }

    /// <summary>The read of an instance field the manifest lists (<c>ValueTuple.Item1</c>); false for any other field.</summary>
    private bool TryLowerBclFieldRead(IFieldSymbol field, SmtTypedTerm receiver, string gamma, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        return BclRegistry.TryResolve(field, out var entry, out var handler) && entry.Model is BclModel.TupleItem &&
               handler(this, new BclSite { Entry = entry, Member = field, Receiver = receiver, Gamma = gamma, EmitObligations = emitObligations, InlineDepth = inlineDepth }, out result);
    }

    /// <summary>The read of <c>string.Length</c>, of an instance property of a calendar type, of the length, count or emptiness of an immutable collection, of <c>Nullable&lt;T&gt;</c> or of an opaque property. False for any other property, and where the translator states no value.</summary>
    private bool TryLowerBclPropertyRead(IPropertySymbol prop, SmtTypedTerm receiver, string gamma, SyntaxNode at, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        if (!BclRegistry.TryResolve(prop, out var entry, out var handler) ||
            entry.Model is not (BclModel.StringLength or BclModel.CalendarProperty or BclModel.ImmutableSequenceProperty or BclModel.ImmutableDictionaryOperation or
                BclModel.ImmutableSetOperation or BclModel.ImmutableStackQueue or BclModel.NullableOperation or BclModel.Opaque or BclModel.SpanMember or
                BclModel.IndexRangeMember))
        {
            return false;
        }

        return handler(this, new BclSite
        {
            Entry = entry, Member = prop, Receiver = receiver, Gamma = gamma, Location = at.GetLocation(), EmitObligations = emitObligations, InlineDepth = inlineDepth,
            Syntax = entry.Model == BclModel.NullableOperation ? at.ToString() : string.Empty,
        }, out result);
    }

    /// <summary>The operators of the calendar types, found by the operator's documentation ID. False when it is not a manifest member, or when the shape is not one the calendar model covers (the caller's generic path follows).</summary>
    private bool TryLowerBclCalendarBinaryOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc, out SmtTypedTerm result)
    {
        result = default!;
        var lk = CalendarArithmetic.Classify(left.Type);
        var rk = CalendarArithmetic.Classify(right.Type);
        if (lk == CalendarTypeKind.None && rk == CalendarTypeKind.None)
        {
            return false;
        }

        if (BclRegistry.CalendarBinaryOperatorDocId(kind, lk, rk, IsDoubleTerm(left), IsDoubleTerm(right)) is not { } docId ||
            !BclManifest.TryGet(docId, out var entry) || entry.Model is not (BclModel.CalendarComparison or BclModel.CalendarArithmetic) ||
            BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, OperatorKind = kind, Left = left, Right = right, ResultType = resultType, Gamma = gamma, Location = loc, Syntax = docId,
        };
        return handler(this, site, out result);
    }

    /// <summary><c>-x</c> on a <c>TimeSpan</c> (<c>TimeSpan.op_UnaryNegation</c>): the result, with the obligation that <c>x</c> is not <c>TimeSpan.MinValue</c>. False for any other operand.</summary>
    private bool TryLowerBclCalendarUnaryMinus(SmtTypedTerm operand, IUnaryOperation un, string gamma, out SmtTypedTerm result)
    {
        result = default!;
        if (CalendarArithmetic.Classify(operand.Type) != CalendarTypeKind.TimeSpan ||
            !BclManifest.TryGet("M:System.TimeSpan.op_UnaryNegation(System.TimeSpan)", out var entry) || BclRegistry.HandlerFor(entry.Model) is not { } handler)
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, UnaryKind = UnaryOperatorKind.Minus, Operand = operand, Gamma = gamma, Location = un.Syntax.GetLocation(), Syntax = un.Syntax.ToString(),
        };
        return RunBclHandler(handler, site, out result);
    }

    /// <summary>A string <c>==</c> or <c>!=</c> (<c>string.op_Equality</c>, <c>op_Inequality</c>): the structural equality of the two strings.</summary>
    private bool TryLowerBclStringEquality(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        return (_translator.UnwrapRefinedIfApplicable(left).Type.SpecialType == SpecialType.System_String ||
                _translator.UnwrapRefinedIfApplicable(right).Type.SpecialType == SpecialType.System_String) &&
               TryLowerBclBinaryOperator(kind, SpecialType.System_String, left, right, resultType, gamma, loc, emitObligations, out result);
    }

    /// <summary>The value a framework property reads as when the translator states it (a string's length, a calendar value's ticks); false when it states none.</summary>
    private bool TryReadModelledMember(SmtTypedTerm receiver, string memberName, string gamma, out SmtTypedTerm result, ISymbol? member = null)
    {
        result = default!;
        if (_translator.TryTranslateCollectionSize(receiver, memberName) is { } size)
        {
            result = SizeAsInt(size);
            return true;
        }

        if (_translator.TryTranslateMemberOnReceiver(receiver, memberName, member) is not { } direct)
        {
            return false;
        }

        if (memberName == "Length" && receiver.Type.SpecialType == SpecialType.System_String &&
            _types.GetSort(direct.Type) == "(_ BitVec 32)")
        {
            // Under [CheckedArithmetic] the length is a 32-bit vector; a .NET string holds at most 0x3FFFFFDF code
            // units, so the conversion from Z3's unbounded length never wraps for a real string.
            // The receiver is a real string only where it is read (a concatenation built on another path can be
            // longer than any string), so the bound holds under the path condition (#149).
            var bound = $"(or (= {receiver.Term} str-null) (<= (str.len (str-text {receiver.Term})) 1073741791))";
            AssumeDomain(gamma == "true" ? bound : $"(=> {gamma} {bound})", PremiseKind.StringAxiom, "string length bound", Location.None);
        }

        result = direct;
        return true;
    }
}
