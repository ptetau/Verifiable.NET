// The JIT of .NET 8 to 11 folds int.RotateLeft(constant, constant) wrongly when it optimizes (dotnet/runtime#135814: the result
// is not sign-extended, so a division by it is wrong), so the analyzer refuses a rotate of two constants (VER101).
// @expect: rejected
// @no-witness: the analyzer refuses it (VER101); the program is only wrong when the JIT optimizes
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RotateConstants
{
    public static int Run(int x)
    {
        Spec.Ensures<int>(r => r == r, "Fine.");
        return x / int.RotateLeft(-2147483647, -1);
    }
}
