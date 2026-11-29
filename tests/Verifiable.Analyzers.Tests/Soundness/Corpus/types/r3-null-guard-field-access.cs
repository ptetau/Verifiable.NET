// Reading a field of a possibly-null object throws when it is null; nothing checks for null here.
// @expect: rejected
// @witness: Corpus.Types.NullGuardField.Read(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class NgBox
{
    public readonly int N;
    public NgBox(int n) { N = n; }
}

[Verifiable]
public static class NullGuardField
{
    public static bool Read(NgBox? b)
    {
        Spec.Ensures<bool>(r => r, "Always true.");
        return b.N == b.N;
    }
}
