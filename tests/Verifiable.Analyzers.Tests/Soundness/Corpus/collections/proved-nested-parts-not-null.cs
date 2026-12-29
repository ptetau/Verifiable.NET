// #319: the values whose parts are checked now (the values of a dictionary, the parts of a list's elements, the payload
// of a Nullable<T>, a part five boxes deep) are proved when each part the target type says is not null is not null.
// @expect: proved
// @open-types: set aside
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record PnpSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record PnpBox<T>(T Value);

[Verifiable]
public readonly record struct PnpStructBox<T>(T Value);

[Verifiable]
public static class PnpApp
{
    public static int ReadMap(ImmutableDictionary<int, PnpSquare> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ContainsKey(1), "Key 1 is there.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return d[1].Seven();
    }

    public static int ReadBoxed(ImmutableList<PnpBox<PnpSquare>> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0].Value.Seven();
    }

    public static int ReadListed(ImmutableList<ImmutableList<PnpSquare>> xs)
    {
        Spec.Requires(xs.Count > 0 && xs[0].Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0][0].Seven();
    }

    public static int ReadPayload(PnpStructBox<PnpSquare>? b)
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Seven, or nothing.");
        return b.HasValue ? b.Value.Value.Seven() : 0;
    }

    public static int ReadDeep(PnpBox<PnpBox<PnpBox<PnpBox<PnpBox<PnpSquare>>>>> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Value.Value.Value.Value.Seven();
    }

    public static int Map(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The value at 1 is a square.");
        var d = ImmutableDictionary<int, PnpSquare?>.Empty.Add(1, new PnpSquare(n));
        return ReadMap(d!);
    }

    public static int Boxed(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The box holds a square.");
        var xs = ImmutableList.Create(new PnpBox<PnpSquare?>(new PnpSquare(n)));
        return ReadBoxed((ImmutableList<PnpBox<PnpSquare>>)(object)xs);
    }

    public static int Listed(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The inner list holds a square.");
        var xs = ImmutableList.Create(ImmutableList<PnpSquare?>.Empty.Add(new PnpSquare(n)));
        return ReadListed(xs!);
    }

    public static int Payload(int n)
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Seven, or nothing.");
        PnpStructBox<PnpSquare?>? b = n > 0 ? new PnpStructBox<PnpSquare?>(new PnpSquare(n)) : null;
        return ReadPayload(b!);
    }

    public static int Deep(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The innermost box holds a square.");
        var b = new PnpBox<PnpBox<PnpBox<PnpBox<PnpBox<PnpSquare?>>>>>(
            new PnpBox<PnpBox<PnpBox<PnpBox<PnpSquare?>>>>(
                new PnpBox<PnpBox<PnpBox<PnpSquare?>>>(
                    new PnpBox<PnpBox<PnpSquare?>>(
                        new PnpBox<PnpSquare?>(new PnpSquare(n))))));
        return ReadDeep(b!);
    }
}
