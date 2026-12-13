// Index.GetOffset is the BCL's unchecked _value + length + 1 for an index from the end, so a negative length wraps to 32 bits: ^1 of int.MinValue is int.MaxValue.
// @expect: rejected
// @witness: Corpus.Collections.IndexGetOffsetWrapsDefault.BadOffset(int.MinValue)
// @witness: Corpus.Collections.IndexGetOffsetWrapsUnchecked.BadOffset(int.MinValue)
// @witness: Corpus.Collections.IndexGetOffsetWrapsChecked.BadOffset(int.MinValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexGetOffsetWrapsDefault
{
    public static int BadOffset(int length)
    {
        Spec.Requires(length < 0, "A negative length.");
        Spec.Ensures<int>(r => r < 0, "Wrong: it wraps to a positive int for int.MinValue.");
        return Index.FromEnd(1).GetOffset(length);
    }
}

[Verifiable]
[UncheckedArithmetic]
public static class IndexGetOffsetWrapsUnchecked
{
    public static int BadOffset(int length)
    {
        Spec.Requires(length < 0, "A negative length.");
        Spec.Ensures<int>(r => r < 0, "Wrong: it wraps to a positive int for int.MinValue.");
        return Index.FromEnd(1).GetOffset(length);
    }
}

[Verifiable]
[CheckedArithmetic]
public static class IndexGetOffsetWrapsChecked
{
    public static int BadOffset(int length)
    {
        Spec.Requires(length < 0, "A negative length.");
        Spec.Ensures<int>(r => r < 0, "Wrong: the BCL is unchecked, so it wraps to a positive int for int.MinValue.");
        return Index.FromEnd(1).GetOffset(length);
    }
}
