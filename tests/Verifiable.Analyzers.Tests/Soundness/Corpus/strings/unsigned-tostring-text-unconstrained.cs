// #356, wrong: the text of an unsigned integer's ToString() is not constrained by the prover, so a claim about it is not proved.
// This one is false anyway: 10.ToString() is "10", which is two characters long.
// @expect: rejected
// @witness: Corpus.Strings.UnsignedToStringText.OneCharacter(10)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class UnsignedToStringText
{
    public static string OneCharacter(uint x)
    {
        Spec.Ensures<string>(r => r.Length == 1, "One character.");
        return x.ToString();
    }
}
