// A collection expression for an ImmutableHashSet was lowered to the type's default value (an empty set), so `[x]` had Count == 0
// and the false claim below was proved. Found by the collection translation validation (#131). The set has one item.
// @expect: rejected
// @witness: Corpus.Types.R3SetLiteral.IsEmpty(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3SetLiteral
{
    public static bool IsEmpty(int x)
    {
        Spec.Ensures<bool>(r => r, "A set built from one item is empty.");
        ImmutableHashSet<int> s = [x];
        return s.Count == 0;
    }
}
