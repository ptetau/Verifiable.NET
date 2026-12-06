using System;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The runtime side of #194, run in whatever process hosts the tests. The translation-validation oracle never executes
/// <c>nint</c>: it rewrites <c>(nint)</c> to <c>(int)</c> (x86) or <c>(long)</c> (x64) and runs that program, on the grounds that a
/// native int computes exactly as <c>int</c> in a 32-bit process and as <c>long</c> in a 64-bit one. These tests execute real
/// <c>nint</c> and compare it with the fixed-width type of the process's own width, so in the 32-bit test job of
/// <c>.github/workflows/ci.yml</c> the premise of the x86 witnesses is checked against a real 32-bit runtime (in a 64-bit
/// process they check the x64 premise).
/// </summary>
public class NativeIntegerRuntimeWitnessTests
{
    private static readonly long[] Values =
    [
        0, 1, -1, 2, -2, 5, 31, 32, 33, 63, 64, 255, -256, short.MaxValue, int.MaxValue, int.MinValue, int.MinValue + 1,
        (long)int.MaxValue + 1, (long)int.MinValue - 1, uint.MaxValue, 0x123456789ABCDEFL, long.MaxValue, long.MinValue,
    ];

    private static bool Is64 => Environment.Is64BitProcess;

    /// <summary>The value of the process-width fixed type: <c>int</c> in a 32-bit process, <c>long</c> in a 64-bit one.</summary>
    private static long Wrap(long v) => Is64 ? v : unchecked((int)v);

    /// <summary>The 32-bit CI job sets <c>VERIFIABLE_EXPECT_32BIT=1</c>, so that a test host that came up 64-bit fails here instead of passing for the wrong width.</summary>
    [Fact]
    public void TheHostHasTheWidthTheJobAsksFor()
    {
        if (Environment.GetEnvironmentVariable("VERIFIABLE_EXPECT_32BIT") == "1")
        {
            Assert.False(Environment.Is64BitProcess, "VERIFIABLE_EXPECT_32BIT is set but the test host is a 64-bit process.");
            Assert.Equal(4, nint.Size);
        }
    }

    [Fact]
    public void Size_IsTheProcessWidth()
    {
        Assert.Equal(Is64 ? 8 : 4, nint.Size);
        Assert.Equal(Is64 ? 8 : 4, nuint.Size);
        Assert.Equal(Is64 ? long.MaxValue : int.MaxValue, (long)nint.MaxValue);
        Assert.Equal(Is64 ? long.MinValue : int.MinValue, (long)nint.MinValue);
    }

    [Fact]
    public void UncheckedArithmetic_WrapsAtTheProcessWidth()
    {
        foreach (var a in Values)
        {
            nint x = unchecked((nint)a);
            Assert.Equal(Wrap(a), (long)x);
            Assert.Equal(Wrap(unchecked(-Wrap(a))), (long)unchecked(-x));
            Assert.Equal(Wrap(~Wrap(a)), (long)~x);
            foreach (var b in Values)
            {
                nint y = unchecked((nint)b);
                long xa = Wrap(a), yb = Wrap(b);
                Assert.Equal(Wrap(unchecked(xa + yb)), (long)unchecked(x + y));
                Assert.Equal(Wrap(unchecked(xa - yb)), (long)unchecked(x - y));
                Assert.Equal(Wrap(unchecked(xa * yb)), (long)unchecked(x * y));
                Assert.Equal(xa & yb, (long)(x & y));
                Assert.Equal(xa | yb, (long)(x | y));
                Assert.Equal(xa ^ yb, (long)(x ^ y));
                if (yb != 0 && !(yb == -1 && xa == (Is64 ? long.MinValue : int.MinValue)))
                {
                    Assert.Equal(xa / yb, (long)(x / y));
                    Assert.Equal(xa % yb, (long)(x % y));
                }
            }
        }
    }

    [Fact]
    public void Shifts_MaskTheCountToTheProcessWidth()
    {
        foreach (var a in Values)
        {
            nint x = unchecked((nint)a);
            foreach (var count in new[] { 0, 1, 5, 31, 32, 33, 63, 64, 65, -1 })
            {
                var mask = Is64 ? 63 : 31;
                long xa = Wrap(a);
                Assert.Equal(Wrap(xa << (count & mask)), (long)(x << count));
                Assert.Equal(xa >> (count & mask), (long)(x >> count));
            }
        }
    }

    [Fact]
    public void CheckedConversionsAndArithmetic_ThrowExactlyWhenTheValueLeavesTheProcessWidth()
    {
        foreach (var a in Values)
        {
            var fits = Is64 || (a >= int.MinValue && a <= int.MaxValue);
            if (fits)
            {
                Assert.Equal(a, (long)checked((nint)a));
            }
            else
            {
                Assert.Throws<OverflowException>(() => checked((nint)a));
            }

            var ufits = Is64 ? a >= 0 : a >= 0 && a <= uint.MaxValue;
            if (ufits)
            {
                Assert.Equal(a, (long)checked((nuint)a));
            }
            else
            {
                Assert.Throws<OverflowException>(() => checked((nuint)a));
            }
        }

        nint max = nint.MaxValue, min = nint.MinValue;
        Assert.Throws<OverflowException>(() => checked(max + 1));
        Assert.Throws<OverflowException>(() => checked(min - 1));
        Assert.Throws<OverflowException>(() => checked(-min));
        Assert.Throws<OverflowException>(() => checked(max * 2));
    }

    [Fact]
    public void WideningAndNarrowing_FollowTheProcessWidth()
    {
        foreach (var a in Values)
        {
            nint x = unchecked((nint)a);
            Assert.Equal((Int128)Wrap(a), (Int128)x);
            Assert.Equal(unchecked((int)a), unchecked((int)x));
            Assert.Equal(Wrap(a), (long)x);
            nuint u = unchecked((nuint)a);
            Assert.Equal(Is64 ? unchecked((ulong)a) : unchecked((uint)a), (ulong)u);
        }
    }
}
