// The model bounds how far a rounded product is from the exact one, but the rounding goes either way:
// 0.01m * 1 * 1.5m is 0.015m, which Math.Round(_, 2) takes half to even, up to 0.02m (#228).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalRoundsUp.Taxed(0.01m, 1, 0.5m)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalRoundsUp
{
    public static decimal Taxed(decimal price, int qty, decimal rate)
    {
        Spec.Requires(price >= 0m && price <= 1_000_000m && qty >= 0 && qty <= 1000 && rate >= 0m && rate <= 1m, "Inputs.");
        Spec.Ensures<decimal>(r => r <= price * qty * (1 + rate), "Never rounds up.");
        return Math.Round(price * qty * (1 + rate), 2);
    }
}
