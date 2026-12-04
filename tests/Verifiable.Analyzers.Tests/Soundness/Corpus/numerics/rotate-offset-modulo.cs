// The offset of a rotation is taken modulo the width: rotating a 32-bit value by 33 is rotating by 1, not the identity.
// @expect: rejected
// @witness: Corpus.Numerics.RotateModulo.Run(1u)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RotateModulo
{
    public static uint Run(uint x)
    {
        Spec.Ensures<uint>(r => r == x, "Wrong: 33 is 1 modulo 32.");
        return BitOperations.RotateLeft(x, 33);
    }
}
