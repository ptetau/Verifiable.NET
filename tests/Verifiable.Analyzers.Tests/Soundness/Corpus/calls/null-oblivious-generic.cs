// #268: a generic member declared where nullable annotations are off (`#nullable disable`) gives what C# calls a `T`
// that is not null wherever annotated code fills its `T` in with a type that is not nullable, but nothing checked that:
// Get returns null, List holds a null. Annotated code took the value as not null as a receiver, converted to its
// constraint, and as an element, and was proved (ng40, ng46). An [AllowNull] parameter may be null whatever its type
// says, so the method that has one must not take it as not null (ng45). Each call below throws NullReferenceException
// (the generic methods through a non-generic caller that gives OgShape).
// @expect: rejected
// @witness: Corpus.Calls.OgApp.ReceivedShape()
// @witness: Corpus.Calls.OgApp.UpcastShape()
// @witness: Corpus.Calls.OgApp.ElementShape()
// @witness: Corpus.Calls.OgApp.Concrete()
// @witness: Corpus.Calls.OgApp.AllowedNull()
// @witness: Corpus.Calls.OgApp.AllowedShape(null)
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record OgShape(int Size)
{
    public int Seven() => 7;
}

#nullable disable
[Verifiable]
public static class OgOld
{
    public static T Get<T>() where T : OgShape => default;

    public static ImmutableList<T> List<T>() where T : OgShape => ImmutableList<T>.Empty.Add(default);
}
#nullable enable

[Verifiable]
public static class OgApp
{
    public static int Received<T>() where T : OgShape
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: Get gives null.");
        T t = OgOld.Get<T>();
        return t.Seven();
    }

    public static int Upcast<T>() where T : OgShape
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: Get gives null.");
        OgShape s = OgOld.Get<T>();
        return s.Seven();
    }

    public static int Element<T>() where T : OgShape
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: List holds a null.");
        var xs = OgOld.List<T>();
        return xs.Count > 0 ? xs[0].Seven() : 7;
    }

    public static T Passed<T>() where T : OgShape => OgOld.Get<T>();

    public static int Concrete()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: List holds a null.");
        var xs = OgOld.List<OgShape>();
        return xs.Count > 0 ? xs[0].Seven() : 7;
    }

    public static int Allowed<T>([AllowNull] T x) where T : OgShape
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: x may be null.");
        return x.Seven();
    }

    public static int ReceivedShape()
    {
        Spec.Ensures<int>(r => r == 7, "As Received promises.");
        return Received<OgShape>();
    }

    public static int UpcastShape()
    {
        Spec.Ensures<int>(r => r == 7, "As Upcast promises.");
        return Upcast<OgShape>();
    }

    public static int ElementShape()
    {
        Spec.Ensures<int>(r => r == 7, "As Element promises.");
        return Element<OgShape>();
    }

    public static int AllowedNull()
    {
        Spec.Ensures<int>(r => r == 7, "As Allowed promises.");
        return Allowed<OgShape>(null);
    }

    public static int AllowedShape([AllowNull] OgShape s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: s may be null.");
        return s.Seven();
    }
}
