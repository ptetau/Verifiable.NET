// The field type R3UnsatSlot admits no value, so R3Booking (which holds one) admits none either, and every proof about a
// booking is vacuous. VER105 at R3UnsatSlot is suppressed, which the audit does not watch there (the type is not
// [Verifiable]); so the [Verifiable] R3Booking must report it itself. (Before #146 R3Booking left it to the field type,
// and the method taking a booking left it to R3Booking, so nothing was reported and the false proof built.)
// @expect: rejected
// @no-witness: no booking can exist, so there is nothing to run; the vacuous proof is the bug (VER105)
using System.Diagnostics.CodeAnalysis;
using Verifiable.Contracts;

namespace Corpus.Types;

[SuppressMessage("Verifiable.SMT", "VER105")]
public sealed record R3UnsatSlot(int Start, int End)
{
    [Invariant("A slot starts before it ends.")]
    public bool Ordered => Start < End;

    [Invariant("Typo: a slot ends before it starts.")]
    public bool Backwards => End < Start;
}

[Verifiable]
public sealed record R3Booking(R3UnsatSlot Slot, int Guests)
{
    [Invariant("Someone is coming.")]
    public bool HasGuests => Guests > 0;
}

[Verifiable]
public static class R3BookingRules
{
    public static int Guests(R3Booking b)
    {
        Spec.Ensures<int>(r => r < 0, "False, but proved for nothing.");
        return b.Guests;
    }
}
