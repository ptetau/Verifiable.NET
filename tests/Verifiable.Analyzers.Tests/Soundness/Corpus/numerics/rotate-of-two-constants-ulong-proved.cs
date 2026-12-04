// A correct program: the 64-bit rotates are not affected by dotnet/runtime#135814, so a rotate of two constants is modelled.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RotateConstantsWide
{
    public static ulong Run(ulong x)
    {
        Spec.Ensures<ulong>(r => r == 3UL, "0x8000000000000001 rotated left by 1 is 3.");
        return ulong.RotateLeft(0x8000000000000001UL, 1);
    }
}
