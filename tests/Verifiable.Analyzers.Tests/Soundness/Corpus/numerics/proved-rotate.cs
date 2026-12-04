// A correct program: a rotation by a constant is the two shifts ORed, rotating 0 gives 0, and rotating by the width is the identity.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RotateFacts
{
    public static uint ByEight(uint x)
    {
        Spec.Ensures<uint>(r => r == (x << 8 | x >> 24), "A rotation is the two shifts, ORed.");
        return BitOperations.RotateLeft(x, 8);
    }

    public static ulong OfZero(int k)
    {
        Spec.Ensures<ulong>(r => r == 0UL, "No bit to move.");
        return ulong.RotateRight(0UL, k);
    }

    public static int ByWidth(int x)
    {
        Spec.Ensures<int>(r => r == x, "A full turn.");
        return int.RotateLeft(x, 32);
    }
}
