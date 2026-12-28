// No arm takes 2, so the rule itself throws.
// @expect: rejected
// @witness: Corpus.Controls.SwitchNotCovered.Pick(2)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class SwitchNotCovered
{
#pragma warning disable CS8509
    public static int Pick(int n)
    {
        Spec.Ensures<int>(r => r == n switch { 0 => 5, 1 => 7 }, "Five or seven.");
        return n == 0 ? 5 : 7;
    }
#pragma warning restore CS8509
}
