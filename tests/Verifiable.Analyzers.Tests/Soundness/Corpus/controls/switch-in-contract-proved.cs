// A rule may use a switch expression, itself or through a small method (decision 0017).
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public enum DocStatus { Draft, Issued, Voided }

[Verifiable]
public sealed record StatusDoc(DocStatus Status, int Units);

[Verifiable]
public static class SwitchInContract
{
    public static bool CanEdit(DocStatus s) => s switch
    {
        DocStatus.Draft => true,
        DocStatus.Issued => false,
        DocStatus.Voided => false,
    };

    public static bool Edit(DocStatus s)
    {
        Spec.Requires(CanEdit(s), "Only a draft.");
        Spec.Ensures<bool>(r => r == CanEdit(s), "As the rule says.");
        return s == DocStatus.Draft;
    }

    public static int Band(int units)
    {
        Spec.Ensures<int>(r => r == units switch { < 0 => -1, 0 => 0, > 100 => 2, _ => 1 }, "The band.");
        if (units < 0) return -1;
        if (units == 0) return 0;
        return units > 100 ? 2 : 1;
    }

    public static int Guarded(int a, int b)
    {
        Spec.Ensures<int>(r => r == b switch { 0 => 0, var d when a > 0 => a / d, _ => 1 }, "Never divides by zero.");
        if (b == 0) return 0;
        return a > 0 ? a / b : 1;
    }

    public static int Weight(StatusDoc d)
    {
        Spec.Ensures<int>(r => r == d switch { { Status: DocStatus.Draft } => 0, { Units: var u } => u }, "Drafts weigh nothing.");
        return d.Status == DocStatus.Draft ? 0 : d.Units;
    }

    public static bool AllEditable(ImmutableList<DocStatus> all)
    {
        Spec.Requires(all.All(s => s == DocStatus.Draft), "All drafts.");
        Spec.Ensures<bool>(r => r, "All may be edited.");
        return all.All(s => s switch { DocStatus.Draft => true, _ => false });
    }
}
