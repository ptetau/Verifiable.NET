// checked((UInt128)n) of a nint throws OverflowException for a negative n, at either width.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128FromNint.Wide((nint)(-1))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128FromNint
{
    public static UInt128 Wide(nint n) => checked((UInt128)n);
}
