// An iterator promises a postcondition that is false, and the analyzer must not accept it: a yield break ends the
// enumeration with the promise broken.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Control.IteratorDrain.Drain(0)
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class IteratorEnsures
{
    public static IEnumerable<int> Seq(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "Small inputs.");
        Spec.Ensures<IEnumerable<int>>(r => false, "Never finishes.");
        yield break;
    }
}

public static class IteratorDrain
{
    public static IEnumerable<int> Drain(int n) => new List<int>(IteratorEnsures.Seq(n));
}
