// DateTime.CompareTo(object) throws ArgumentException for a boxed value of another type.
// @expect: rejected
// @witness: Corpus.Types.ObjectCompare.Cmp(new System.DateTime(5), 7)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ObjectCompare
{
    public static int Cmp(DateTime a, int other)
    {
        Spec.Ensures<int>(r => r == 0 || r == -1 || r == 1, "Never reached: another type throws.");
        return a.CompareTo((object)other);
    }
}
