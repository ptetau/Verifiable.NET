// Any class can implement an interface, also one nobody proved, so a value may not have an interface as its type.
// @expect: rejected
// @no-witness: nothing here breaks a contract. The program is refused because an interface does not say what it holds.
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public interface IOtiShape;

[Verifiable]
public static class OtiApp
{
    public static int Count(ImmutableList<IOtiShape> shapes)
    {
        Spec.Ensures<int>(r => r == shapes.Count, "How many there are.");
        return shapes.Count;
    }
}
