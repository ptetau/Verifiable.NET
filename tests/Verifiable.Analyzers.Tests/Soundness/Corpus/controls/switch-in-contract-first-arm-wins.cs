// The first arm that matches gives the value: 200 is over 10, so it is 1, not 2.
// @expect: rejected
// @witness: Corpus.Controls.SwitchFirstArmWins.Band(200)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class SwitchFirstArmWins
{
    public static int Band(int n)
    {
        Spec.Ensures<int>(r => r == n switch { > 10 => 1, _ when n > 100 => 2, _ => 0 }, "The band.");
        return n > 100 ? 2 : n > 10 ? 1 : 0;
    }
}
