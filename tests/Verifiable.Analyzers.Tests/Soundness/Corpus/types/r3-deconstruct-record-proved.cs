// A correct program: a positional record, a derived one and a tuple deconstruct into their parts in order.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record Base6(int A, int B);

[Verifiable]
public sealed record Derived6(int X, int A, int B) : Base6(A, B);

[Verifiable]
public readonly record struct Pair6(int A, int B);

[Verifiable]
public static class DeconstructProved
{
    public static int Parts(Derived6 d, Pair6 p, int k)
    {
        Spec.Requires(d != null, "A record.");
        Spec.Requires(d.X >= -1000 && d.X <= 1000 && d.A >= -1000 && d.A <= 1000 && d.B >= -1000 && d.B <= 1000, "Small parts.");
        Spec.Requires(p.A >= -1000 && p.A <= 1000 && p.B >= -1000 && p.B <= 1000 && k >= -1000 && k <= 1000, "Small parts.");
        Spec.Ensures<int>(r => r == d.X * 100 + d.A * 10 + d.B + p.A - p.B + k, "Each part in order.");
        var (x, a, b) = d;
        var (pa, pb) = p;
        var (t1, t2) = (k, 0);
        return x * 100 + a * 10 + b + pa - pb + t1 + t2;
    }
}
