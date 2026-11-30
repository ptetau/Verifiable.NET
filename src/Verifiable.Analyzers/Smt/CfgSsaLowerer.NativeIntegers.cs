using System;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>nint</c> and <c>nuint</c> (#194): 32 bits in a 32-bit process and 64 bits in a 64-bit one.
/// </summary>
/// <remarks>
/// An AnyCPU assembly runs in both, so a proof about <c>nint</c> must hold at both widths. A value of either type is a
/// Z3 <c>Int</c> (in every arithmetic mode, as <c>uint</c> is). One fresh Bool, <c>nint_is64</c>, says which width the
/// process has, and it is shared by the whole query: a value read from the outside is in the range of the width it says
/// (<see cref="AssumeIntegralRange"/>), and each operation whose meaning depends on the width (<c>+ - * / % &lt;&lt;
/// &gt;&gt; ~</c>, <c>-x</c>, <c>++</c>, the conversions, <c>Math.Abs</c>) is lowered twice, once at each width, on
/// the path condition extended by that width, and its value is <c>(ite nint_is64 at64 at32)</c>. An overflow or a
/// division by zero is then an obligation at each width, so a program that is right on 64-bit but overflows on 32-bit
/// is refuted, and the message names the width. The integer helpers read the width of the operation being lowered
/// (<see cref="_nativeBits"/>); outside such an operation they refuse a native integer rather than guess one.
/// When the compilation's platform pins the width (<c>x64</c>, <c>arm64</c>: 64; <c>x86</c>, <c>arm</c>: 32), the
/// assembly loads in that kind of process only, so that width alone is used.
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The name of the Bool that is true in a 64-bit process.</summary>
    internal const string NativeIs64 = "nint_is64";

    /// <summary>The width of <c>nint</c> in the operation being lowered: 32, 64, or null outside such an operation.</summary>
    private int? _nativeBits;

    private bool _nativeWidthDeclared;

    /// <summary><c>nint</c> or <c>nuint</c> (<c>System.IntPtr</c>, <c>System.UIntPtr</c>).</summary>
    internal static bool IsNativeInteger(ITypeSymbol? type) =>
        type?.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    /// <summary>
    /// The one width the compilation's platform allows, or null for AnyCPU (and <c>AnyCpu32BitPreferred</c>, which a
    /// library ignores and a .NET executable may still run as 64-bit), where both are possible.
    /// </summary>
    private int? PinnedNativeBits => _compilation.Options.Platform switch
    {
        Platform.X64 or Platform.Arm64 or Platform.Itanium => 64,
        Platform.X86 or Platform.Arm => 32,
        _ => null,
    };

    /// <summary>The name of the width Bool, declared on first use.</summary>
    private string NativeWidthFlag()
    {
        if (!_nativeWidthDeclared)
        {
            _nativeWidthDeclared = true;
            _decls.Add($"(declare-const {NativeIs64} Bool)");
        }

        return NativeIs64;
    }

    private static bool InvolvesNativeInteger(params ITypeSymbol?[] types)
    {
        foreach (var t in types)
        {
            if (IsNativeInteger(t)) return true;
            if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } n &&
                IsNativeInteger(n.TypeArguments[0]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Lowers an operation whose meaning depends on the width of <c>nint</c>: at the pinned width, or at both, each on the
    /// path condition extended by its width, combined with an <c>ite</c> on <see cref="NativeIs64"/>. Inside an operation
    /// that already has a width, that width is kept.
    /// </summary>
    private SmtTypedTerm AtEachNativeWidth(string gamma, Func<string, SmtTypedTerm> lower)
    {
        if (_nativeBits is not null)
        {
            return lower(gamma);
        }

        if (PinnedNativeBits is { } pinned)
        {
            _nativeBits = pinned;
            try
            {
                return lower(gamma);
            }
            finally
            {
                _nativeBits = null;
            }
        }

        var flag = NativeWidthFlag();
        SmtTypedTerm at64, at32;
        try
        {
            _nativeBits = 64;
            at64 = lower(gamma == "true" ? flag : $"(and {gamma} {flag})");
            _nativeBits = 32;
            at32 = lower(gamma == "true" ? $"(not {flag})" : $"(and {gamma} (not {flag}))");
        }
        finally
        {
            _nativeBits = null;
        }

        if (at64.Term == at32.Term)
        {
            return at64;
        }

        // The ite holds its operands twice, so a nested expression would double at each level: the result is named
        // (a define-fun, which Z3 expands as it reads it), and the name keeps the interval the ite has.
        var combined = new SmtTypedTerm($"(ite {flag} {at64.Term} {at32.Term})", at64.Type);
        var shared = ShareTerm("nint", combined);
        if (!ReferenceEquals(shared, combined) && shared.Term != combined.Term && combined.Term.IndexOf('"') < 0)
        {
            var pos = 0;
            if (ParseBoundNode(combined.Term, ref pos) is { } node && TryBoundNode(node, out var lo, out var hi))
            {
                _termBounds[shared.Term] = (lo, hi);
            }
        }

        return shared;
    }

    /// <summary>As <see cref="AtEachNativeWidth"/>, for a lowering that may decline (returns false), as both widths then do.</summary>
    private bool TryAtEachNativeWidth(string gamma, TryLower lower, out SmtTypedTerm result)
    {
        var declined = false;
        var handled = false;
        var term = AtEachNativeWidth(gamma, g =>
        {
            if (lower(g, out var r))
            {
                handled = true;
                return r;
            }

            declined = true;
            return new SmtTypedTerm("false", _compilation.GetSpecialType(SpecialType.System_Boolean));
        });
        if (declined && handled)
        {
            // Only a width-independent shape test decides whether a lowering applies, so the two widths always agree.
            throw new ContractLoweringException("Internal error: a native-integer operation was modelled at one width only. Please report it.");
        }

        result = term;
        return handled;
    }

    private delegate bool TryLower(string gamma, out SmtTypedTerm result);

    /// <summary>The bounds of <c>nint</c> or <c>nuint</c> at the width of the operation being lowered.</summary>
    private bool TryGetNativeBounds(ITypeSymbol type, out BigInteger min, out BigInteger max, out int bits, out bool signed)
    {
        if (_nativeBits is not { } width)
        {
            throw new ContractLoweringException(
                $"'{type.ToDisplayString()}' is used where its width (32 or 64 bits) is not modelled; convert it to 'long' or 'ulong' first.");
        }

        bits = width;
        signed = type.SpecialType == SpecialType.System_IntPtr;
        min = signed ? -(BigInteger.One << (width - 1)) : BigInteger.Zero;
        max = signed ? (BigInteger.One << (width - 1)) - 1 : (BigInteger.One << width) - 1;
        return true;
    }

    /// <summary>
    /// The range a value of a native integer type is known to have: the range of the width <see cref="NativeIs64"/>
    /// says (or of the pinned width).
    /// </summary>
    private string NativeRangeFormula(ITypeSymbol type, string term)
    {
        string At(int width)
        {
            var signed = type.SpecialType == SpecialType.System_IntPtr;
            var min = signed ? -(BigInteger.One << (width - 1)) : BigInteger.Zero;
            var max = signed ? (BigInteger.One << (width - 1)) - 1 : (BigInteger.One << width) - 1;
            return $"(and (>= {term} {CalendarArithmetic.FormatBigInt(min)}) (<= {term} {CalendarArithmetic.FormatBigInt(max)}))";
        }

        return PinnedNativeBits is { } pinned ? At(pinned) : $"(ite {NativeWidthFlag()} {At(64)} {At(32)})";
    }

    /// <summary>The bounds of a native integer type at both widths together (those of 64 bits), for the interval shortcut.</summary>
    private (BigInteger Min, BigInteger Max) NativeHullBounds(ITypeSymbol type)
    {
        var width = PinnedNativeBits ?? 64;
        return type.SpecialType == SpecialType.System_IntPtr
            ? (-(BigInteger.One << (width - 1)), (BigInteger.One << (width - 1)) - 1)
            : (BigInteger.Zero, (BigInteger.One << width) - 1);
    }

    /// <summary>
    /// <c>nint.MaxValue</c>, <c>nint.MinValue</c>, <c>nuint.MaxValue</c>, <c>nuint.MinValue</c> (properties, not constants:
    /// their value is the process's), and <c>IntPtr.Size</c>, <c>UIntPtr.Size</c> (4 or 8).
    /// </summary>
    internal bool LowerNativeIntegerLimit(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, Bcl.BclModel.NativeIntegerLimit);
        result = default!;
        var member = site.Member!;
        var containing = member.ContainingType;
        if (!IsNativeInteger(containing))
        {
            return false;
        }

        var signed = containing!.SpecialType == SpecialType.System_IntPtr;
        Func<int, BigInteger>? valueAt = member.Name switch
        {
            "MaxValue" => w => signed ? (BigInteger.One << (w - 1)) - 1 : (BigInteger.One << w) - 1,
            "MinValue" => w => signed ? -(BigInteger.One << (w - 1)) : BigInteger.Zero,
            "Size" => w => w / 8,
            _ => null,
        };
        if (valueAt is null)
        {
            return false;
        }

        var type = site.ResultType!;
        string Literal(int w) => IntegerLiteralOfType(type, valueAt(w));
        var width = _nativeBits ?? PinnedNativeBits;
        var term = width is { } w0 ? Literal(w0) : $"(ite {NativeWidthFlag()} {Literal(64)} {Literal(32)})";
        result = new SmtTypedTerm(term, type);
        return true;
    }

    /// <summary>A note for an obligation made at one width of <c>nint</c>, so a refutation says which process fails.</summary>
    private string NativeWidthNote(string description) =>
        _nativeBits is { } bits && PinnedNativeBits is null ? $"{description} (in a {bits}-bit process)" : description;
}
