// A byte is never negative, so the B + 1 that BcByte's primary constructor passes to its base is always positive.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcByteBase
{
    public int X { get; }

    public BcByteBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcByte(byte B) : BcByteBase(B + 1);
