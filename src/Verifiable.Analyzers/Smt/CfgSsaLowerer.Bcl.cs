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
// math, numeric and decimal groups, and (step A2b) the string, regex and calendar groups, and (step A2c) the immutable collections and LINQ (the models in BclRegistry.Models);
// the other models keep their old paths until later steps. A member with no manifest entry is not served here and goes down the path it always did.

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
    internal string Syntax { get; init; } = string.Empty;
}

/// <summary>A handler lowers a site of the model it is registered for, or returns false when the call is not of the shape the model covers.</summary>
internal delegate bool BclHandler(CfgSsaLowerer lowerer, BclSite site, out SmtTypedTerm result);

/// <summary>The registry: <see cref="BclModel"/> to handler, and the lookups that find a member's entry.</summary>
internal static class BclRegistry
{
    private static readonly Dictionary<BclModel, BclHandler> Handlers = new()
    {
        [BclModel.NumericAbs] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericAbs(s, out r),
        [BclModel.NumericMinMax] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericMinMax(s, out r),
        [BclModel.NumericClampSign] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerNumericClampSign(s, out r),
        [BclModel.IntegerDivRem] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerIntegerDivRem(s, out r),
        [BclModel.CheckedConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerBclConversion(s, BclModel.CheckedConversion, out r),
        [BclModel.FloatIntrinsic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFloatIntrinsicMember(s, out r),
        [BclModel.FloatOperator] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerFloatOperatorMember(s, out r),
        [BclModel.DecimalArithmetic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalArithmetic(s, out r),
        [BclModel.DecimalOperator] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalOperator(s, out r),
        [BclModel.DecimalRounding] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerDecimalRoundingMember(s, out r),
        [BclModel.DecimalConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerBclConversion(s, BclModel.DecimalConversion, out r),
        [BclModel.StringIntrinsic] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringIntrinsicMember(s, out r),
        [BclModel.StringLength] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerModelledMemberRead(s, BclModel.StringLength, out r),
        [BclModel.StringEquality] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringEqualityMember(s, out r),
        [BclModel.StringConversion] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerStringConversionMember(s, out r),
        [BclModel.RegexIsMatch] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerRegexIsMatchMember(s, out r),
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
        [BclModel.LinqQuery] = (CfgSsaLowerer l, BclSite s, out SmtTypedTerm r) => l.LowerLinqQueryMember(s, out r),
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
            _ => isDouble ? "System.Double" : null,
        };
        var l = Operand(left, leftIsDouble);
        var r = Operand(right, rightIsDouble);
        var owner = left != CalendarTypeKind.None ? l : r;
        return name is null || l is null || r is null || owner is null ? null : $"M:{owner}.{name}({l},{r})";
    }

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
        return RunBclHandler(handler, site, out result);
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
    /// gatekeeper and modelled by the lowerer: <c>nint</c> <c>Abs</c>, <c>Max</c>, <c>Min</c>, <c>Clamp</c>, <c>Sign</c>, and the tuple
    /// <c>int.DivRem</c>, <c>long.DivRem</c>). They keep their old path, with no handler and no entry, until the manifest lists them or the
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
        if (method.IsStatic && method.Name == "DivRem" &&
            (containing?.ToDisplayString() == "System.Math" || containing?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64) &&
            TryLowerDivRem(method, argValues, gamma, loc, emitObligations, out result))
        {
            return true;
        }

        if (containing?.SpecialType is SpecialType.System_Decimal && LowerDecimalMethodCore(site, out result))
        {
            return true;
        }

        if (containing?.SpecialType is SpecialType.System_Decimal or SpecialType.System_Int32 or SpecialType.System_Int64 or
                SpecialType.System_UInt32 or SpecialType.System_UInt64 ||
            containing?.ToDisplayString() == "System.Math")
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

    private bool LowerNumericAbsCore(BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        var method = site.Invocation!.TargetMethod;
        var argValues = site.Arguments;
        var gamma = site.Gamma;
        var loc = site.Location;
        if (method.Name != "Abs" || argValues.Count != 1)
        {
            return false;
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
        else if (checkAbs && sort == "Int" && a.Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 && TryGetIntegralRange(a.Type, out var absRange))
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
        return TryLowerDivRem(site.Invocation!.TargetMethod, site.Arguments, site.Gamma, site.Location, site.EmitObligations, out result);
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
                "Add" => BinaryOperatorKind.Add, "Subtract" => BinaryOperatorKind.Subtract, "Multiply" => BinaryOperatorKind.Multiply,
                "Divide" => BinaryOperatorKind.Divide, "Remainder" => BinaryOperatorKind.Remainder, _ => BinaryOperatorKind.None,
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
        if (ChecksThrowingOperations(site.EmitObligations) && kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide)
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
            PropagateDecimalShape(u.Term, $"(- {u.Term})");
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
        result = new SmtTypedTerm($"({op} {lTerm} {rTerm})", boolType);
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

        if (entry.Model is not (BclModel.DecimalConversion or BclModel.CheckedConversion or BclModel.CalendarConversion or BclModel.StringConversion))
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, Operand = inner, Target = target, IsChecked = isChecked, ImplicitInCoalesce = implicitInCoalesce, Gamma = gamma, Location = conv.Syntax.GetLocation(),
            EmitObligations = emitObligations, Syntax = conv.Syntax.ToString(),
        };
        return handler(this, site, out result);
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
        return TryReadModelledMember(site.Receiver!, site.Member!.Name, site.Gamma, out result);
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

    // ---- dispatch of the calendar and string sites that are not calls

    /// <summary>A constructor of a calendar type. A constructor the manifest does not list keeps the old path (which refuses it, VER101).</summary>
    private bool TryLowerBclObjectCreation(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        if (objCreate.Constructor is { } ctor && BclRegistry.TryResolve(ctor, out var entry, out var handler))
        {
            if (entry.Model != BclModel.CalendarConstruction)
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

    /// <summary>A static property or field of a calendar type (<c>DateTime.MaxValue</c>, <c>TimeSpan.Zero</c>). One the manifest does not list (the <c>TicksPer*</c> constants) keeps the old path.</summary>
    private bool TryLowerBclStaticMember(ISymbol member, ITypeSymbol memberType, out SmtTypedTerm result)
    {
        result = default!;
        if (member.ContainingType is null)
        {
            return false;
        }

        if (BclRegistry.TryResolve(member, out var entry, out var handler))
        {
            if (entry.Model == BclModel.ImmutableEmpty)
            {
                return handler(this, new BclSite { Entry = entry, Member = member, ResultType = memberType, Syntax = member.Name }, out result);
            }

            if (entry.Model != BclModel.CalendarStaticMember)
            {
                return false;
            }

            return RunBclHandler(handler, new BclSite { Entry = entry, Member = member, ResultType = memberType, Syntax = member.Name }, out result);
        }

        return TryLowerCalendarStaticMember(member.ContainingType, member.Name, memberType, out result);
    }

    /// <summary>The read of <c>string.Length</c>, of an instance property of a calendar type, or of the length, count or emptiness of an immutable collection. False for any other property, and where the translator states no value.</summary>
    private bool TryLowerBclPropertyRead(IPropertySymbol prop, SmtTypedTerm receiver, string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (!BclRegistry.TryResolve(prop, out var entry, out var handler) ||
            entry.Model is not (BclModel.StringLength or BclModel.CalendarProperty or BclModel.ImmutableSequenceProperty or BclModel.ImmutableDictionaryOperation or BclModel.ImmutableSetOperation))
        {
            return false;
        }

        return handler(this, new BclSite { Entry = entry, Member = prop, Receiver = receiver, Gamma = gamma, Location = loc, EmitObligations = emitObligations }, out result);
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
    private bool TryReadModelledMember(SmtTypedTerm receiver, string memberName, string gamma, out SmtTypedTerm result)
    {
        result = default!;
        if (_translator.TryTranslateCollectionSize(receiver, memberName) is { } size)
        {
            result = SizeAsInt(size);
            return true;
        }

        if (_translator.TryTranslateMemberOnReceiver(receiver, memberName) is not { } direct)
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
            AddAssertion(gamma == "true" ? bound : $"(=> {gamma} {bound})", "StringAxiom", "string length bound", Location.None);
        }

        result = direct;
        return true;
    }
}
