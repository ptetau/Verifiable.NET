// The row starting 2024-03-01 is in force on that day, so claiming the leap-day row's value there is wrong.
// @expect: rejected
// @witness: Corpus.Dated.R3BoundaryCaller.Mar1()
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[ValueTable("2024-01-01", 1)]
[ValueTable("2024-02-29", 2)]
[ValueTable("2024-03-01", 3)]
public static partial class R3BoundaryRate { }

[Verifiable]
public static class R3BoundaryCaller
{
    public static int Mar1()
    {
        Spec.Ensures<int>(r => r == 2, "Claims the leap-day row still applies on 1 March.");
        return R3BoundaryRate.For(new DateOnly(2024, 3, 1));
    }
}
