// StInitDiv divides by another static readonly field, which is zero, so its type initializer throws.
// @expect: rejected
// @witness: Corpus.Types.StaticInitDivision.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class StInitDiv
{
    public static readonly int Zero = 0;
    public static readonly int Ratio = 100 / Zero;
}

public static class StaticInitDivision
{
    public static int Read() => StInitDiv.Ratio;
}
