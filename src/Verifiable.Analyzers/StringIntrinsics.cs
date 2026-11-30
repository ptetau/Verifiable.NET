using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

internal enum StringIntrinsicKind
{
    None = 0,
    IsNullOrEmpty,
    IsNullOrWhiteSpace,
    Trim,
    ContainsString,
    ContainsChar,
    StartsWithString,
    StartsWithChar,
    EndsWithString,
    EndsWithChar,
    JoinStringParams,
    JoinCharParams,
    CharToString
}

internal static class StringIntrinsics
{
    public const int MaxBoundedJoinElements = 32;

    // System.StringComparison.Ordinal == 4
    private const int StringComparisonOrdinal = 4;

    /// <summary>
    /// Whether the manifest lists <paramref name="method"/>, a member of <c>string</c> or <c>char.ToString()</c>, for verified
    /// code (#131). Its argument gate (a constant <c>StringComparison.Ordinal</c>) is not checked here: see
    /// <see cref="IsTrustedStringInvocation"/>.
    /// </summary>
    public static bool IsTrustedStringMethod(IMethodSymbol method) =>
        (IsCharToString(method) || method.ContainingType?.SpecialType == SpecialType.System_String) &&
        Bcl.BclTrust.IsFrameworkMember(method) && Bcl.BclTrust.IsListed(method, Bcl.BclUse.Code);

    /// <summary>A call of a <see cref="IsTrustedStringMethod"/> whose argument gate holds (a <c>StringComparison</c> argument is the constant <c>Ordinal</c>).</summary>
    public static bool IsTrustedStringInvocation(IInvocationOperation inv, bool inSpecification = false) =>
        (IsCharToString(inv.TargetMethod) || inv.TargetMethod.ContainingType?.SpecialType == SpecialType.System_String) &&
        Bcl.BclTrust.IsFrameworkMember(inv.TargetMethod) &&
        Bcl.BclTrust.IsTrusted(inv.TargetMethod, inSpecification ? Bcl.BclUse.Spec : Bcl.BclUse.Code, inv);

    public static StringIntrinsicKind Classify(IInvocationOperation inv, out string? error)
    {
        error = null;
        var method = inv.TargetMethod;
        if (IsCharToString(method))
        {
            return StringIntrinsicKind.CharToString;
        }

        if (method.ContainingType?.SpecialType != SpecialType.System_String)
        {
            return StringIntrinsicKind.None;
        }

        if (method.IsStatic)
        {
            if (method.Name == "IsNullOrEmpty" && method.Parameters.Length == 1 &&
                method.Parameters[0].Type.SpecialType == SpecialType.System_String)
            {
                return StringIntrinsicKind.IsNullOrEmpty;
            }

            if (method.Name == "IsNullOrWhiteSpace" && method.Parameters.Length == 1 &&
                method.Parameters[0].Type.SpecialType == SpecialType.System_String)
            {
                return StringIntrinsicKind.IsNullOrWhiteSpace;
            }

            if (method.Name == "Join" && IsSupportedJoinOverload(method))
            {
                return method.Parameters[0].Type.SpecialType == SpecialType.System_Char
                    ? StringIntrinsicKind.JoinCharParams
                    : StringIntrinsicKind.JoinStringParams;
            }

            return StringIntrinsicKind.None;
        }

        if (method.Name == "Trim" && method.Parameters.Length == 0)
        {
            return StringIntrinsicKind.Trim;
        }

        if (method.Name is "Contains" or "StartsWith" or "EndsWith")
        {
            var allowCharWithComp = method.Name == "Contains";
            if (!IsSupportedSearchOverload(method, allowCharWithComp))
            {
                return StringIntrinsicKind.None;
            }

            // StartsWith(string) / EndsWith(string) use the current culture: ICU ignores zero-width and NUL
            // characters and treats canonically equivalent text as equal, so ordinal prefix/suffix is not a model.
            if (method.Parameters.Length == 1 &&
                method.Name is "StartsWith" or "EndsWith" &&
                method.Parameters[0].Type.SpecialType == SpecialType.System_String)
            {
                error = $"'string.{method.Name}(string)' without a StringComparison is culture-sensitive and cannot be proved; pass 'StringComparison.Ordinal'.";
                return StringIntrinsicKind.None;
            }

            if (method.Parameters.Length == 2)
            {
                var compArg = FindArgumentForParameter(inv, 1);
                if (compArg is null || !IsOrdinalComparison(compArg.Value))
                {
                    error = $"Only StringComparison.Ordinal is supported for 'string.{method.Name}'.";
                    return StringIntrinsicKind.None;
                }
            }

            var isChar = method.Parameters[0].Type.SpecialType == SpecialType.System_Char;
            return method.Name switch
            {
                "Contains" => isChar ? StringIntrinsicKind.ContainsChar : StringIntrinsicKind.ContainsString,
                "StartsWith" => isChar ? StringIntrinsicKind.StartsWithChar : StringIntrinsicKind.StartsWithString,
                "EndsWith" => isChar ? StringIntrinsicKind.EndsWithChar : StringIntrinsicKind.EndsWithString,
                _ => StringIntrinsicKind.None
            };
        }

        return StringIntrinsicKind.None;
    }

    /// <summary>
    /// <c>c.ToString()</c> on a <c>char</c>: the one-character string holding that UTF-16 code unit. It does not
    /// depend on culture.
    /// </summary>
    public static bool IsCharToString(IMethodSymbol method) =>
        method.ContainingType?.SpecialType == SpecialType.System_Char &&
        !method.IsStatic &&
        method.Name == "ToString" &&
        method.Parameters.Length == 0;

    public static bool IsSupportedJoinOverload(IMethodSymbol method)
    {
        if (method.Parameters.Length != 2)
        {
            return false;
        }

        var sepType = method.Parameters[0].Type;
        if (sepType.SpecialType is not (SpecialType.System_String or SpecialType.System_Char))
        {
            return false;
        }

        var valuesType = method.Parameters[1].Type;
        if (valuesType is IArrayTypeSymbol arr && arr.ElementType.SpecialType == SpecialType.System_String)
        {
            return true;
        }

        if (valuesType is INamedTypeSymbol named && named.IsGenericType && named.TypeArguments.Length == 1 &&
            named.TypeArguments[0].SpecialType == SpecialType.System_String)
        {
            var orig = named.OriginalDefinition.ToDisplayString();
            return orig is
                "System.ReadOnlySpan<T>" or
                "System.Collections.Generic.IEnumerable<T>";
        }

        return false;
    }

    private static bool IsSupportedSearchOverload(IMethodSymbol method, bool allowCharWithComparison)
    {
        if (method.Parameters.Length == 1)
        {
            return method.Parameters[0].Type.SpecialType is SpecialType.System_String or SpecialType.System_Char;
        }

        if (method.Parameters.Length == 2 &&
            method.Parameters[1].Type.ToDisplayString() == "System.StringComparison")
        {
            if (method.Parameters[0].Type.SpecialType == SpecialType.System_String)
            {
                return true;
            }

            if (allowCharWithComparison && method.Parameters[0].Type.SpecialType == SpecialType.System_Char)
            {
                return true;
            }
        }

        return false;
    }

    private static IArgumentOperation? FindArgumentForParameter(IInvocationOperation inv, int ordinal)
    {
        foreach (var arg in inv.Arguments)
        {
            if (arg.Parameter?.Ordinal == ordinal)
            {
                return arg;
            }
        }

        return ordinal < inv.Arguments.Length ? inv.Arguments[ordinal] : null;
    }

    private static bool IsOrdinalComparison(IOperation op)
    {
        var cur = op;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
        }

        if (cur.ConstantValue.HasValue && cur.ConstantValue.Value is not null)
        {
            return Convert.ToInt32(cur.ConstantValue.Value) == StringComparisonOrdinal;
        }

        return false;
    }
}
