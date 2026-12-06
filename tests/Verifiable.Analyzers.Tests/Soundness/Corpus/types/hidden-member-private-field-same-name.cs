// #249: a private field of a derived record named like a private field of its base is a second field (no `new` is
// needed: the base's is not visible). The constructor sets HpD._n; HpB._n stays 0. The model kept one field per name.
// @expect: rejected
// @witness: Corpus.Types.HiddenPrivateField.Base()
using Verifiable.Contracts;

namespace Corpus.Types;

#pragma warning disable CS0649
[Verifiable]
public record HpB
{
    private readonly int _n;
    public int BaseN() => _n;
}
#pragma warning restore CS0649

[Verifiable]
public sealed record HpD : HpB
{
    private readonly int _n;

    public HpD(int n)
    {
        _n = n;
    }

    public int DerivedN() => _n;
}

[Verifiable]
public static class HiddenPrivateField
{
    public static bool Base()
    {
        Spec.Ensures<bool>(r => r, "Wrong: HpB._n is never set.");
        return new HpD(5).BaseN() == 5;
    }
}
