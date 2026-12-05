// A correct program: a stack gives back the last item pushed, a queue the first item enqueued.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class StackQueueOrderProved
{
    public static int Top(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "After one Pop, the first pushed.");
        return ImmutableStack<int>.Empty.Push(a).Push(b).Pop().Peek();
    }

    public static int Front(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "After one Dequeue, the second enqueued.");
        return ImmutableQueue<int>.Empty.Enqueue(a).Enqueue(b).Dequeue().Peek();
    }

    public static bool EmptyAgain(int a)
    {
        Spec.Ensures<bool>(r => r, "Push then Pop, Enqueue then Dequeue, is empty again.");
        return ImmutableStack<int>.Empty.Push(a).Pop().IsEmpty && ImmutableQueue<int>.Empty.Enqueue(a).Dequeue().IsEmpty;
    }
}
