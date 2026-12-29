// #347: a copy made by `with`, a member of a generic type, the payload of a Nullable<T>, a part stored by deconstruction
// and a variable a loop carries round each have the parts of the value they come from. Code whose values have the
// parts their types say still proves: copies of well-made records, members of a well-made generic box, a wrapped struct,
// a deconstruction of squares, and a best-so-far tuple or box kept round a loop (refused before, "receiver is null").
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record PpwSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record PpwBox<T>(T Value);

[Verifiable]
public readonly record struct PpwSBox<T>(T Value);

[Verifiable]
public sealed record PpwPair<T>(T A, T B);

[Verifiable]
public sealed record PpwGBox<T>(T Value)
{
    public T Get => Value;

    public T GetM() => Value;

    public T GetB
    {
        get
        {
            return Value;
        }
    }
}

[Verifiable]
public static class PpwApp
{
    public static int Read(PpwPair<PpwSquare> p)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return p.B.Seven();
    }

    public static int ReadBox(PpwBox<PpwSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int ReadStruct(PpwSBox<PpwSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int ReadTuple((PpwSquare A, int B) t)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return t.A.Seven();
    }

    public static int With(int n)
    {
        Spec.Ensures<int>(r => r == 7, "Both parts are squares.");
        var p = new PpwPair<PpwSquare>(new PpwSquare(1), new PpwSquare(2));
        var q = p with { A = new PpwSquare(n) };
        return Read(q);
    }

    public static int WithForgiven(int n)
    {
        Spec.Ensures<int>(r => r == 7, "Both parts are squares, also when stored with !.");
        PpwPair<PpwSquare> p = new PpwPair<PpwSquare?>(new PpwSquare(1), new PpwSquare(2))!;
        var q = p with { };
        return Read(q with { A = new PpwSquare(n) });
    }

    public static int Members(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The box holds a square.");
        var g = new PpwGBox<PpwBox<PpwSquare>>(new PpwBox<PpwSquare>(new PpwSquare(n)));
        return ReadBox(g.Get) + ReadBox(g.GetM()) + ReadBox(g.GetB) - 14;
    }

    public static int MembersForgiven(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The box holds a square, also when stored with !.");
        PpwGBox<PpwBox<PpwSquare>> g = new PpwGBox<PpwBox<PpwSquare?>>(new PpwBox<PpwSquare?>(new PpwSquare(n)))!;
        return ReadBox(g.GetM());
    }

    public static int Wrapped(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The box holds a square.");
        PpwSBox<PpwSquare>? w = new PpwSBox<PpwSquare>(new PpwSquare(n));
        return ReadStruct(w.Value);
    }

    public static int Deconstructed(int n)
    {
        Spec.Ensures<int>(r => r == 7, "A is a square.");
        (PpwSquare A, int B) t = (new PpwSquare(1), 0);
        (t.A, t.B) = (new PpwSquare(n), n);
        return ReadTuple(t);
    }

    public static int BestSoFar(ImmutableList<PpwSquare> xs)
    {
        Spec.Requires(xs.Count > 0 && xs.Count < 1000, "A short list that is not empty.");
        Spec.Ensures<int>(r => r == 7, "The best is a square.");
        (PpwSquare A, int B) best = (xs[0], 0);
        var i = 1;
        while (i < xs.Count)
        {
            Spec.LoopInvariant(i >= 1 && i <= xs.Count, "i stays in range.");
            Spec.Decreases(xs.Count - i, "i counts up.");
            if (xs[i].Side > best.A.Side)
            {
                best = (xs[i], i);
            }

            i++;
        }

        return best.A.Seven();
    }

    public static int BoxRound(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "A small count.");
        Spec.Ensures<int>(r => r == 7, "Every pass keeps a square in the box.");
        var b = new PpwBox<PpwSquare>(new PpwSquare(1));
        var k = n;
        while (k > 0)
        {
            Spec.Decreases(k, "k counts down.");
            if (k % 2 == 0)
            {
                b = new PpwBox<PpwSquare>(new PpwSquare(k));
            }

            k--;
        }

        return b.Value.Seven();
    }
}
