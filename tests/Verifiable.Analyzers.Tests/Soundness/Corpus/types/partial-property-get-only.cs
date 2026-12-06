// #252: a get-only partial property is not a field holding its default: the implementing getter returns 7.
// @expect: rejected
// @witness: Corpus.Types.PartialPropertyGetOnly.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed partial record PpgR
{
    public partial int X { get; }
}

public sealed partial record PpgR
{
    public partial int X { get => 7; }
}

[Verifiable]
public static class PartialPropertyGetOnly
{
    public static bool Read()
    {
        Spec.Ensures<bool>(r => r, "Wrong: X is 7, not the default.");
        return new PpgR().X == 0;
    }
}
