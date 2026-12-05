// Pop, Peek and Dequeue of an empty stack or queue throw InvalidOperationException.
// @expect: rejected
// @witness: Corpus.Collections.StackPopEmpty.TwoPops(1)
// @witness: Corpus.Collections.StackPopEmpty.PeekEmpty(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class StackPopEmpty
{
    public static bool TwoPops(int a)
    {
        Spec.Ensures<bool>(r => r, "Wrong: popping twice is fine.");
        return ImmutableStack<int>.Empty.Push(a).Pop().Pop().IsEmpty;
    }

    public static int PeekEmpty(int a)
    {
        Spec.Ensures<int>(r => r == a, "Wrong: the queue still holds a.");
        return ImmutableQueue<int>.Empty.Enqueue(a).Dequeue().Peek();
    }
}
