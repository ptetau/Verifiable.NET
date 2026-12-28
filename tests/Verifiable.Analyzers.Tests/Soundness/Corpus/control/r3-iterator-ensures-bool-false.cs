// An iterator with the bool form Spec.Ensures(false) and a yield break: the promise is broken when the enumeration
// ends, so the analyzer must not accept it.
// @expect: rejected
// @open-types: set aside
// @no-witness: the bool form of Spec.Ensures is not checked at run time; r3-iterator-ensures-false.cs has a witness.
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class IteratorEnsuresBool
{
    public static IEnumerable<int> Seq(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "Small inputs.");
        Spec.Ensures(false, "Never finishes.");
        yield break;
    }
}
