// #343: a [PureAxiom] IsValid counted as proved, so the template's TryFrom, which runs it, was trusted. The gatekeeper
// and the prover skip a [PureAxiom] body, and this one divides by zero.
// @expect: rejected
// @witness: Corpus.Generated.AxiomValidUse.Try(0)
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("Any number.")]
public readonly partial record struct AxiomValid
{
    [PureAxiom]
    public static bool IsValid(int value) => 100 / value > 0;
}

[Verifiable]
public static class AxiomValidUse
{
    public static bool Try(int v) => AxiomValid.TryFrom(v, out _);
}
