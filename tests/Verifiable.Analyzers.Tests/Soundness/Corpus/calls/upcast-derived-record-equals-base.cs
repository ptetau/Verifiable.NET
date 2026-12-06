// A record's == compares EqualityContract, the runtime type: an UpEqSquare seen as an UpEqShape never equals an
// UpEqShape with the same Size. The upcast keeps only the base fields, so it must not make this provable (#243).
// @expect: rejected
// @witness: Corpus.Calls.UpcastEquality.SameAsPlainShape(1)
using Verifiable.Contracts;

namespace Corpus.Calls;

public record UpEqShape(int Size);

public sealed record UpEqSquare(int Size) : UpEqShape(Size);

[Verifiable]
public static class UpcastEquality
{
    public static bool SameAsPlainShape(int n)
    {
        Spec.Ensures<bool>(r => r, "Wrong: the runtime types differ.");
        UpEqShape s = new UpEqSquare(n);
        return s == new UpEqShape(n);
    }
}
