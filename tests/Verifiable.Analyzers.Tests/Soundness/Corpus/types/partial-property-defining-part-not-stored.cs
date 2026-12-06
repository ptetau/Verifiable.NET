// #252: a partial property's defining part `{ get; init; }` looks like an auto-property, but the implementing part's
// accessors run: X always reads 7. The model stored the value assigned, so both claims were proved.
// @expect: rejected
// @witness: Corpus.Types.PartialPropertyStore.Init()
// @witness: Corpus.Types.PartialPropertyStore.With()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed partial record PpsR
{
    public partial int X { get; init; }
}

public sealed partial record PpsR
{
    public partial int X { get => 7; init { } }
}

[Verifiable]
public static class PartialPropertyStore
{
    public static bool Init()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the implementing getter returns 7.");
        var r = new PpsR { X = 5 };
        return r.X == 5;
    }

    public static bool With()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the implementing getter returns 7.");
        var r = new PpsR() with { X = 3 };
        return r.X == 3;
    }
}
