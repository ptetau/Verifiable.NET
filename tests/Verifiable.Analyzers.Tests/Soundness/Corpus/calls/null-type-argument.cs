// #268: generic code is proved as if the values of a type parameter whose constraint is not nullable (`T : NtaShape`)
// are not null, so a nullable type argument for it must be refused where it is given: C# only warns (CS8631). A type
// parameter whose constraint allows null (`T : NtaShape?`) gives no such premise, so `x!` there must be proved, as an
// argument and as a receiver. Each call
// below throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Calls.NtaApp.Method()
// @witness: Corpus.Calls.NtaApp.Constructed()
// @witness: Corpus.Calls.NtaApp.Inferred()
// @witness: Corpus.Calls.NtaApp.Silenced()
// @witness: Corpus.Calls.NtaApp.Received()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record NtaShape(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NtaHeld<T>(T Value) where T : NtaShape
{
    public int Seven()
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return Value.Seven();
    }
}

[Verifiable]
public static class NtaApp
{
    public static int Seven(NtaShape s)
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return s.Seven();
    }

    public static int Of<T>(T x) where T : NtaShape
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return x.Seven();
    }

    public static int First<T>(ImmutableList<T> xs) where T : NtaShape
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return xs.Count > 0 ? xs[0].Seven() : 7;
    }

    public static int Forgiven<T>(T x) where T : NtaShape?
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: T may be nullable.");
        return Seven(x!);
    }

    public static int Called<T>(T x) where T : NtaShape?
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: T may be nullable.");
        return x!.Seven();
    }

    public static int Received()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the receiver is null.");
        return Called<NtaShape?>(null);
    }

    public static int Method()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the shape is null.");
        return Of<NtaShape?>(null);
    }

    public static int Constructed()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the held shape is null.");
        return new NtaHeld<NtaShape?>(null).Seven();
    }

    public static int Inferred()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the first shape is null.");
        ImmutableList<NtaShape?> xs = [null];
        return First(xs);
    }

    public static int Silenced()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the shape is null.");
        return Forgiven<NtaShape?>(null);
    }
}
