// Wrong: a width past 0x3FFFFFDF asks for a string longer than the CLR allows, so PadRight throws (#272):
// OutOfMemoryException, or OverflowException on some OSes (macOS, for int.MaxValue). Either way the witness throws.
// @expect: rejected
// @witness: Corpus.Strings.PadPastLimit.Pad(1073741792)
// @witness: Corpus.Strings.PadPastLimit.Pad(2147483647)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class PadPastLimit
{
    public static int Pad(int i)
    {
        Spec.Requires(i > 1073741791, "A width past the longest string.");
        _ = "ab".PadRight(i);
        return 1;
    }
}
