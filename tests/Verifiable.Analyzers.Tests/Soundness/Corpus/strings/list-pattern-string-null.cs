// A null string matches no list pattern (the compiler tests for null first), so a switch with only [] and [_, ..]
// throws SwitchExpressionException for null, whatever the annotation says.
// @expect: rejected
// @witness: Corpus.Strings.ListPatternStringNull.Kind(null!)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ListPatternStringNull
{
    public static int Kind(string s)
    {
#pragma warning disable CS8655
        return s switch { [] => 0, [_, ..] => 1 };
#pragma warning restore CS8655
    }
}
