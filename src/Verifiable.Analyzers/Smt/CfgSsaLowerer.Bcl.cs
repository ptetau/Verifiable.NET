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
// math, numeric and decimal groups (the models in BclRegistry.Models); the other models keep their old paths until
// later steps. A member with no manifest entry is not served here and goes down the path it always did.

/// <summary>Where a framework member is used, and what the handler needs to lower it.</summary>
internal sealed class BclSite
{
    /// <summary>The manifest entry of the member: the dispatcher sets it; a handler refuses a site without one.</summary>
    internal BclEntry? Entry { get; init; }

    internal string Gamma { get; init; } = "true";
    internal Location Location { get; init; } = Location.None;
    internal bool EmitObligations { get; init; }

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
        bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (!BclRegistry.TryResolve(inv.TargetMethod, out var entry, out var handler))
        {
            // A member with no manifest entry keeps its old path. Two of these are modelled today although the manifest does not list
            // them (it lists what the A0 snapshot accepts): Math.Round(double, MidpointRounding) and the refusal of Equals/CompareTo(object)
            // on double and float (the message names the comparison). They go when the manifest lists them (a later A2 step).
            return BclManifest.Find(inv.TargetMethod) is null &&
                   (TryLowerFloatIntrinsic(inv, recv, args, gamma, loc, emitObligations, out result) ||
                    TryLowerDecimalRounding(inv, args, loc, out result));
        }

        var site = new BclSite { Entry = entry, Invocation = inv, Receiver = recv, Arguments = args, Gamma = gamma, Location = loc, EmitObligations = emitObligations };
        return RunBclHandler(handler, site, out result);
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
    private bool TryLowerBclConversion(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target, bool isChecked, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (conv.OperatorMethod is not { } op || !BclRegistry.TryResolve(op, out var entry, out var handler) ||
            entry.Model is not (BclModel.DecimalConversion or BclModel.CheckedConversion))
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, Operand = inner, Target = target, IsChecked = isChecked, Gamma = gamma, Location = conv.Syntax.GetLocation(),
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
}
