// The primary constructor of BcRecOk passes 1 to its base record, which meets the base constructor's precondition.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcRecOkBase
{
    public int X { get; }

    public BcRecOkBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcRecOk() : BcRecOkBase(1);
