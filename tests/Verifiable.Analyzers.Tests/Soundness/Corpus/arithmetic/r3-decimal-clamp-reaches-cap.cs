// Math.Clamp keeps the fee within [0.50, 10], but a large amount reaches the cap itself, so it is not below 10 (#228).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalClampCap.Fee(1000000m)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalClampCap
{
    public static decimal Fee(decimal amount)
    {
        Spec.Requires(amount >= 0m && amount <= 1_000_000m, "An amount.");
        Spec.Ensures<decimal>(r => r < 10m, "Below the cap.");
        return Math.Clamp(decimal.Round(amount * 0.029m + 0.30m, 2), 0.5m, 10m);
    }
}
