// The table starts on 2026-01-01, so looking up 2025-12-31 breaks the lookup's precondition. The generated lookup's
// precondition is not checked at run time (generated code is not rewritten), so the run cannot show it.
// @expect: rejected
// @no-witness: the generated For's Spec.Requires is not checked when the program runs
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[ValueTable("2026-01-01", 100)]
[ValueTable("2026-07-01", 120)]
public static partial class R3EarlyRate { }

[Verifiable]
public static class R3EarlyCaller
{
    public static int NewYearsEve()
    {
        Spec.Ensures<int>(r => r == 100, "Claims the first row applies before it starts.");
        return R3EarlyRate.For(new DateOnly(2025, 12, 31));
    }
}
