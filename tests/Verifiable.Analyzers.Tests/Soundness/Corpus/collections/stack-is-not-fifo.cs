// A stack is last in, first out: Peek is the item pushed last, not the first.
// @expect: rejected
// @witness: Corpus.Collections.StackIsNotFifo.First(1, 2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class StackIsNotFifo
{
    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "Wrong: the first pushed is on top.");
        return ImmutableStack<int>.Empty.Push(a).Push(b).Peek();
    }
}
