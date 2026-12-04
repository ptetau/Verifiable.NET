// Atan2(-0.0, -1.0) is -pi on every platform, so "the angle of a point on the x axis is not negative" is wrong for -0.0.
// @expect: rejected
// @witness: Corpus.Calls.LibmAtan2KeepsSignOfZero.Angle(-0.0, -1.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class LibmAtan2KeepsSignOfZero
{
    public static double Angle(double y, double x)
    {
        Spec.Requires(y == 0.0 && x < 0.0, "On the negative x axis.");
        Spec.Ensures<double>(r => r >= 0.0, "Not negative.");
        return Math.Atan2(y, x);
    }
}
