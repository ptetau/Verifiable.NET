// #249: the positional parameter Size sets the property Size only. The field `size` is another member that differs only
// in case; the constructor's arguments were matched to the fields by name ignoring case, so it got 5 too.
// @expect: rejected
// @witness: Corpus.Types.HiddenParameterCase.Case()
using Verifiable.Contracts;

namespace Corpus.Types;

#pragma warning disable CS0649
[Verifiable]
public sealed record HcR(int Size)
{
    private readonly int size;
    public int Lower() => size;
}
#pragma warning restore CS0649

[Verifiable]
public static class HiddenParameterCase
{
    public static bool Case()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the field 'size' is never set.");
        return new HcR(5).Lower() == 5;
    }
}
