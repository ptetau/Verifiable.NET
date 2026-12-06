using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #228: realistic multi-step money formulas over <c>decimal</c>. Bounds from preconditions and <c>IsValid</c> flow
/// through arithmetic, <c>Math.Min/Max/Abs/Clamp</c>, <c>?:</c> and rounding; <c>decimal.Round</c>, <c>Truncate</c>,
/// <c>Floor</c> and <c>Ceiling</c> put their result on a known grid; a rounded step is within a stated distance of the exact
/// value; and two values on the same grid that differ differ by a step of it. Each formula proves; each false claim
/// about a similar formula is refuted (or, for the exact nonlinear equalities, left undecided), never proved.
/// </summary>
public class DecimalMoneyFormulaTests
{
    private const string Aliases = """
        [TypeAlias<decimal>("Money is a non-negative amount in cents up to a million.")]
        public readonly partial record struct Money
        {
            public static bool IsValid(decimal value) => value >= 0m && value <= 1_000_000m && decimal.Round(value, 2) == value;
        }

        [TypeAlias<decimal>("A rate between 0 and 1.")]
        public readonly partial record struct Rate
        {
            public static bool IsValid(decimal value) => value >= 0m && value <= 1m;
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string methods, IReadOnlyDictionary<string, string>? properties = null) =>
        AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            "using System;\nusing Verifiable.Contracts;\n" + Aliases + "\n" + $$"""
            [Verifiable]
            public static class Formulas
            {
                {{methods}}
            }
            """,
            properties,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static async Task AssertProvedAsync(string methods)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error && d.Id != "AD0001"),
            string.Join("\n", diags.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    /// <param name="allowUndecided">
    /// Accept VER103 as well as VER102: either way the false claim is not proved. Only for exact nonlinear equalities
    /// (<c>r * n == amount</c>) and comparisons of two rounding modes, which Z3 may not settle within the timeout.
    /// </param>
    private static async Task AssertNotProvedAsync(string methods, string reason, bool allowUndecided = false)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "AD0001" || (d.Id == "VER103" && !allowUndecided));
        Assert.True(diags.Any(d => (d.Id == "VER102" || (allowUndecided && d.Id == "VER103")) && d.GetMessage().Contains(reason, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public async Task LineTotal_Proves()
    {
        await AssertProvedAsync("""
            public static decimal LineTotal(decimal price, int qty)
            {
                Spec.Requires(price >= 0m && price <= 1_000_000m && decimal.Round(price, 2) == price, "price in cents");
                Spec.Requires(qty >= 0 && qty <= 1000, "qty");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "cents");
                return decimal.Round(price * qty, 2);
            }
            """);
    }

    [Fact]
    public async Task TaxedLine_Proves()
    {
        await AssertProvedAsync("""
            public static decimal TaxedLine(decimal price, int qty, decimal rate)
            {
                Spec.Requires(price >= 0m && price <= 1_000_000m, "price");
                Spec.Requires(qty >= 0 && qty <= 1000, "qty");
                Spec.Requires(rate >= 0m && rate <= 1m, "rate");
                Spec.Ensures<decimal>(r => r >= 0m && r <= 2_000_000_000m && decimal.Round(r, 2) == r, "bounded cents");
                return Math.Round(price * qty * (1 + rate), 2);
            }
            """);
    }

    [Fact]
    public async Task Cart_Proves()
    {
        await AssertProvedAsync("""
            public static decimal Cart(decimal a, int qa, decimal b, int qb, decimal rate)
            {
                Spec.Requires(a >= 0m && a <= 1_000_000m && b >= 0m && b <= 1_000_000m, "prices");
                Spec.Requires(qa >= 0 && qa <= 1000 && qb >= 0 && qb <= 1000, "qty");
                Spec.Requires(rate >= 0m && rate <= 1m, "rate");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "cents");
                var sub = decimal.Round(a * qa, 2) + decimal.Round(b * qb, 2);
                var tax = decimal.Round(sub * rate, 2);
                return sub + tax;
            }
            """);
    }

    [Fact]
    public async Task CartTotalAtLeastSubtotal_Proves()
    {
        await AssertProvedAsync("""
            public static decimal CartTotalAtLeastSubtotal(decimal a, int qa, decimal b, int qb, decimal rate)
            {
                Spec.Requires(a >= 0m && a <= 1_000_000m && b >= 0m && b <= 1_000_000m, "prices");
                Spec.Requires(qa >= 0 && qa <= 1000 && qb >= 0 && qb <= 1000, "qty");
                Spec.Requires(rate >= 0m && rate <= 1m, "rate");
                Spec.Ensures<decimal>(r => r - decimal.Round(a * qa, 2) - decimal.Round(b * qb, 2) >= 0m, "tax is not negative");
                var sub = decimal.Round(a * qa, 2) + decimal.Round(b * qb, 2);
                var tax = decimal.Round(sub * rate, 2);
                return sub + tax;
            }
            """);
    }

    [Fact]
    public async Task SplitLast_Proves()
    {
        await AssertProvedAsync("""
            public static decimal SplitLast(decimal amount, int n)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m && decimal.Round(amount, 2) == amount, "amount");
                Spec.Requires(n >= 1 && n <= 100, "parts");
                Spec.Ensures<decimal>(r => decimal.Round(amount / n, 2, MidpointRounding.ToZero) * (n - 1) + r == amount, "parts add up");
                var share = decimal.Round(amount / n, 2, MidpointRounding.ToZero);
                return amount - share * (n - 1);
            }
            """);
    }

    [Fact]
    public async Task SplitLastCents_Proves()
    {
        await AssertProvedAsync("""
            public static decimal SplitLastCents(decimal amount, int n)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m && decimal.Round(amount, 2) == amount, "amount");
                Spec.Requires(n >= 1 && n <= 100, "parts");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "last part is cents");
                var share = decimal.Round(amount / n, 2, MidpointRounding.ToZero);
                return amount - share * (n - 1);
            }
            """);
    }

    [Fact]
    public async Task ProRata_Proves()
    {
        await AssertProvedAsync("""
            public static decimal ProRata(decimal total, decimal weight, decimal totalWeight)
            {
                Spec.Requires(total >= 0m && total <= 1_000_000m && decimal.Round(total, 2) == total, "total");
                Spec.Requires(totalWeight >= 1m && totalWeight <= 1000m && weight >= 0m && weight <= totalWeight, "weights");
                Spec.Ensures<decimal>(r => r >= 0m && r <= total && decimal.Round(r, 2) == r, "share");
                return decimal.Round(total * weight / totalWeight, 2);
            }
            """);
    }

    [Fact]
    public async Task ProRataRemainder_Proves()
    {
        await AssertProvedAsync("""
            public static decimal ProRataRemainder(decimal total, decimal weight, decimal totalWeight)
            {
                Spec.Requires(total >= 0m && total <= 1_000_000m && decimal.Round(total, 2) == total, "total");
                Spec.Requires(totalWeight >= 1m && totalWeight <= 1000m && weight >= 0m && weight <= totalWeight, "weights");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "remainder is cents");
                var share = decimal.Round(total * weight / totalWeight, 2);
                return total - share;
            }
            """);
    }

    [Fact]
    public async Task Discounted_Proves()
    {
        await AssertProvedAsync("""
            public static decimal Discounted(decimal subtotal, decimal coupon)
            {
                Spec.Requires(subtotal >= 0m && subtotal <= 1_000_000m && decimal.Round(subtotal, 2) == subtotal, "subtotal");
                Spec.Requires(coupon >= 0m && coupon <= 1_000m && decimal.Round(coupon, 2) == coupon, "coupon");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "cents");
                return subtotal - Math.Min(coupon, subtotal);
            }
            """);
    }

    [Fact]
    public async Task Fee_Proves()
    {
        await AssertProvedAsync("""
            public static decimal Fee(decimal amount)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m, "amount");
                Spec.Ensures<decimal>(r => r >= 0.5m && r <= 10m && decimal.Round(r, 2) == r, "fee");
                return Math.Clamp(decimal.Round(amount * 0.029m + 0.30m, 2), 0.5m, 10m);
            }
            """);
    }

    [Fact]
    public async Task FeeOfAny_Proves()
    {
        await AssertProvedAsync("""
            public static decimal FeeOfAny(decimal amount, decimal pct)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m && pct >= 0m && pct <= 1m, "amount");
                Spec.Ensures<decimal>(r => decimal.Round(r + 1m, 2) == r + 1m, "fee plus a unit is cents");
                return Math.Clamp(decimal.Round(amount * pct, 2), 0.5m, 10m);
            }
            """);
    }

    [Fact]
    public async Task Difference_Proves()
    {
        await AssertProvedAsync("""
            public static decimal Difference(decimal a, decimal b)
            {
                Spec.Requires(a >= -1_000_000m && a <= 1_000_000m && b >= -1_000_000m && b <= 1_000_000m, "amounts");
                Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "cents");
                return Math.Abs(decimal.Round(a, 2) - decimal.Round(b, 2));
            }
            """);
    }

    [Fact]
    public async Task Shipping_Proves()
    {
        await AssertProvedAsync("""
            public static decimal Shipping(decimal subtotal)
            {
                Spec.Requires(subtotal >= 0m && subtotal <= 1_000_000m, "subtotal");
                Spec.Ensures<decimal>(r => r >= subtotal - 0.005m && decimal.Round(r, 2) == r, "cents");
                var s = decimal.Round(subtotal, 2);
                var shipping = s >= 50m ? 0m : 4.99m;
                return s + shipping;
            }
            """);
    }

    [Fact]
    public async Task ShippingBranch_Proves()
    {
        await AssertProvedAsync("""
            public static decimal ShippingBranch(decimal subtotal, decimal rate)
            {
                Spec.Requires(subtotal >= 0m && subtotal <= 1_000_000m && rate >= 0m && rate <= 1m, "subtotal");
                Spec.Ensures<decimal>(r => decimal.Round(r, 2) == r, "cents");
                decimal shipping;
                if (subtotal >= 50m) shipping = 0m; else shipping = decimal.Round(subtotal * rate, 2);
                return decimal.Round(subtotal, 2) + shipping;
            }
            """);
    }

    [Fact]
    public async Task AddMoney_Proves()
    {
        await AssertProvedAsync("""
            public static Money AddMoney(Money a, Money b)
            {
                Spec.Requires(a + b <= 1_000_000m, "fits");
                Spec.Ensures<Money>(r => r - b == a, "money adds exactly");
                return new Money(a + b);
            }
            """);
    }

    [Fact]
    public async Task TaxOfMoney_Proves()
    {
        await AssertProvedAsync("""
            public static decimal TaxOfMoney(Money price, Rate rate)
            {
                Spec.Ensures<decimal>(r => r >= price && decimal.Round(r, 2) == r && r - price <= price, "gross");
                var tax = decimal.Round(price * rate, 2);
                return price + tax;
            }
            """);
    }

    [Fact]
    public async Task NetOfGross_Proves()
    {
        await AssertProvedAsync("""
            public static decimal NetOfGross(decimal gross, decimal rate)
            {
                Spec.Requires(gross >= 0m && gross <= 1_000_000m && decimal.Round(gross, 2) == gross, "gross");
                Spec.Requires(rate >= 0m && rate <= 1m, "rate");
                Spec.Ensures<decimal>(r => r >= 0m && r <= gross && decimal.Round(r, 2) == r, "tax is cents");
                var net = decimal.Round(gross / (1 + rate), 2);
                return gross - net;
            }
            """);
    }

    [Fact]
    public async Task MonthlyInterest_Proves()
    {
        await AssertProvedAsync("""
            public static decimal MonthlyInterest(decimal balance, decimal annualRate)
            {
                Spec.Requires(balance >= 0m && balance <= 10_000_000m && annualRate >= 0m && annualRate <= 0.5m, "inputs");
                Spec.Ensures<decimal>(r => r >= 0m && r <= balance && decimal.Round(r, 2) == r, "interest");
                return decimal.Round(balance * annualRate / 12m, 2);
            }
            """);
    }

    [Fact]
    public async Task NewBalance_Proves()
    {
        await AssertProvedAsync("""
            public static decimal NewBalance(decimal balance, decimal annualRate)
            {
                Spec.Requires(balance >= 0m && balance <= 10_000_000m && decimal.Round(balance, 2) == balance, "balance");
                Spec.Requires(annualRate >= 0m && annualRate <= 0.5m, "rate");
                Spec.Ensures<decimal>(r => r >= balance && decimal.Round(r, 2) == r, "grows in cents");
                return balance + decimal.Round(balance * annualRate / 12m, 2);
            }
            """);
    }

    /// <summary>False: price 0.01, qty 1, rate 0.5: 0.015 rounds half to even, up to 0.02.</summary>
    [Fact]
    public async Task Taxed_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal Taxed(decimal price, int qty, decimal rate)
            {
                Spec.Requires(price >= 0m && price <= 1_000_000m && qty >= 0 && qty <= 1000 && rate >= 0m && rate <= 1m, "p");
                Spec.Ensures<decimal>(r => r <= price * qty * (1 + rate), "never rounds up");
                return Math.Round(price * qty * (1 + rate), 2);
            }
            """, "never rounds up");
    }

    /// <summary>False: 1.00 in three is 0.33 each, which make 0.99.</summary>
    [Fact]
    public async Task Split_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal Split(decimal amount, int n)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m && decimal.Round(amount, 2) == amount && n >= 1 && n <= 100, "p");
                Spec.Ensures<decimal>(r => r * n == amount, "even split");
                return decimal.Round(amount / n, 2, MidpointRounding.ToZero);
            }
            """, "even split", allowUndecided: true);
    }

    /// <summary>False: a = 0.01: 0.005 rounds half to even, down to 0.00.</summary>
    [Fact]
    public async Task Bankers_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal Bankers(decimal a)
            {
                Spec.Requires(a >= 0m && a <= 100m && decimal.Round(a, 2) == a, "p");
                Spec.Ensures<decimal>(r => r >= a * 0.5m, "half rounds up");
                return decimal.Round(a * 0.5m, 2);
            }
            """, "half rounds up");
    }

    /// <summary>False: x = 9.5 rounds to 10.</summary>
    [Fact]
    public async Task WholeBelowTen_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal WholeBelowTen(decimal x)
            {
                Spec.Requires(x >= 0m && x < 10m, "p");
                Spec.Ensures<decimal>(r => r < 10m, "below ten");
                return decimal.Round(x, 0);
            }
            """, "below ten");
    }

    /// <summary>False: a large amount reaches the cap of 10.</summary>
    [Fact]
    public async Task ClampedFee_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal ClampedFee(decimal amount)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m, "p");
                Spec.Ensures<decimal>(r => r < 10m, "below the cap");
                return Math.Clamp(decimal.Round(amount * 0.029m + 0.30m, 2), 0.5m, 10m);
            }
            """, "below the cap");
    }

    /// <summary>False: a product with more than 28 digits is rounded before the division.</summary>
    [Fact]
    public async Task Undo_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal Undo(decimal price, decimal rate)
            {
                Spec.Requires(price >= 1m && price <= 1_000_000m && rate >= 1m && rate <= 3m, "p");
                Spec.Ensures<decimal>(r => r == price, "division undoes multiplication");
                return price * rate / rate;
            }
            """, "division undoes multiplication");
    }

    /// <summary>False: 0.00 and 0.01 are a cent apart.</summary>
    [Fact]
    public async Task Gap_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal Gap(Money a, Money b)
            {
                Spec.Requires(a < b, "p");
                Spec.Ensures<decimal>(r => r >= 0.02m, "at least two cents apart");
                return b - a;
            }
            """, "at least two cents apart");
    }

    /// <summary>False: price 0.01, rate 0.6: the tax 0.006 rounds up to 0.01.</summary>
    [Fact]
    public async Task TaxRoundsDown_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal TaxRoundsDown(Money price, decimal rate)
            {
                Spec.Requires(rate >= 0m && rate <= 1m, "p");
                Spec.Ensures<decimal>(r => r - price <= price * rate, "tax never rounds up");
                return price + decimal.Round(price * rate, 2);
            }
            """, "tax never rounds up");
    }

    /// <summary>False: a total of 1 split in three is 0.33, and 0.33 * 3 is 0.99.</summary>
    [Fact]
    public async Task ShareTimesN_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal ShareTimesN(decimal total, decimal weight, decimal totalWeight)
            {
                Spec.Requires(total >= 0m && total <= 1_000_000m && decimal.Round(total, 2) == total, "t");
                Spec.Requires(totalWeight >= 1m && totalWeight <= 1000m && weight >= 0m && weight <= totalWeight, "w");
                Spec.Ensures<decimal>(r => r * totalWeight == total * weight, "exact share");
                return decimal.Round(total * weight / totalWeight, 2);
            }
            """, "exact share");
    }

    /// <summary>False: a = 0.5: 0.25 rounds half to even to 0.2, and away from zero to 0.3.</summary>
    [Fact]
    public async Task AwayTie_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal AwayTie(decimal a)
            {
                Spec.Requires(a >= 0m && a <= 100m && decimal.Round(a, 1) == a, "p");
                Spec.Ensures<decimal>(r => r == decimal.Round(a * 0.5m, 1, MidpointRounding.AwayFromZero), "modes agree");
                return decimal.Round(a * 0.5m, 1);
            }
            """, "modes agree", allowUndecided: true);
    }

    /// <summary>False: 1 / 3 has 28 threes, and three of them make 0.9999....</summary>
    [Fact]
    public async Task OneThird_IsNotProved()
    {
        await AssertNotProvedAsync("""
            public static decimal OneThird(decimal x)
            {
                Spec.Requires(x >= 1m && x <= 1000m, "p");
                Spec.Ensures<decimal>(r => r * 3m == x, "exact third");
                return x / 3m;
            }
            """, "exact third");
    }

    /// <summary>
    /// When Z3 cannot decide a query that goes through rounded decimal arithmetic, VER103 suggests bounds, the cent grid,
    /// rounding intermediate results or a helper, and points at the money section of the numbers guide. Other undecided
    /// queries keep the general hint. A small resource limit makes both undecided (the retry runs under a million steps,
    /// which neither the exact split of rounded cents nor the double arithmetic fits).
    /// </summary>
    [Fact]
    public async Task Undecided_DecimalRounding_GetsTheMoneyHint()
    {
        var properties = new Dictionary<string, string>
        {
            ["build_property.VerifiableZ3Rlimit"] = "25",
        };
        var diags = await AnalyzeAsync("""
            public static decimal Split(decimal amount, int n)
            {
                Spec.Requires(amount >= 0m && amount <= 1_000_000m && decimal.Round(amount, 2) == amount && n >= 1 && n <= 100, "inputs");
                Spec.Ensures<decimal>(r => r * n == amount, "even split");
                return decimal.Round(amount / n, 2, MidpointRounding.ToZero);
            }

            public static double NonLinear(double x, double y)
            {
                Spec.Requires(x > 1.0 && x < 10.0 && y > 1.0 && y < 10.0, "bounded");
                Spec.Ensures<double>(r => r != 3.141592653589793, "not pi");
                return (x * y) + (x / y);
            }
            """, properties);

        Assert.True(diags.Count(d => d.Id == "VER103") == 2, string.Join("\n", diags.Where(d => d.Id != "CS8019").Select(d => $"{d.Id}: {d.GetMessage()}")));
        var money = Assert.Single(diags, d => d.Id == "VER103" && d.GetMessage().Contains("Formulas.Split", System.StringComparison.Ordinal));
        Assert.Contains("decimal arithmetic that rounds", money.Properties["Fix"] ?? "", System.StringComparison.Ordinal);
        Assert.Contains("Formulas over money", money.Properties["Fix"] ?? "", System.StringComparison.Ordinal);
        var other = Assert.Single(diags, d => d.Id == "VER103" && d.GetMessage().Contains("Formulas.NonLinear", System.StringComparison.Ordinal));
        Assert.DoesNotContain("decimal arithmetic", other.Properties["Fix"] ?? "", System.StringComparison.Ordinal);
    }

    // Review of #242: the bounds of a negation were recorded as the operand's own bounds, not mirrored, so -b with b in
    // [0, 1] was taken to be 0 and -b with b in [-1, 1000] to lie in [-1, 1]. Each of these was proved before the fix;
    // the inputs in the comments make each claim false at run time (checked on .NET 8, 10 and 11).

    [Fact]
    public async Task NegatedOperand_OverflowIsChecked()
    {
        // b = 1e28: -b * 100m throws OverflowException.
        await AssertNotProvedAsync("""
            public static decimal NegOverflow(decimal b)
            {
                Spec.Requires(b >= -1m && b <= 10000000000000000000000000000m, "b");
                return -b * 100m;
            }
            """, "NegOverflow");
    }

    [Fact]
    public async Task NegatedOperand_LowerBoundIsMirrored()
    {
        // b = 1000, c = 2: the result is -2000.
        await AssertNotProvedAsync("""
            public static decimal NegPost(decimal b, decimal c)
            {
                Spec.Requires(b >= -1m && b <= 1000m && c >= 1m && c <= 2m, "p");
                Spec.Ensures<decimal>(r => r >= -3m, "at least minus three");
                return -b * c;
            }
            """, "at least minus three");
    }

    [Fact]
    public async Task NegatedOperand_IsNotZero()
    {
        // b = 1, c = 2: the result is -2.
        await AssertNotProvedAsync("""
            public static decimal NegZero(decimal b, decimal c)
            {
                Spec.Requires(b >= 0m && b <= 1m && c >= 1m && c <= 2m, "p");
                Spec.Ensures<decimal>(r => r == 0m, "zero");
                return -b * c;
            }
            """, "zero");
    }

    [Fact]
    public async Task SubtractionAddend_DoesNotBoundALaterAbs()
    {
        // No unary minus in the source: a - b records the term (- b), which Math.Abs(b) reuses. a = 0, b = -1000, c = 2:
        // the result is 2000.
        await AssertNotProvedAsync("""
            public static decimal SubAbs(decimal a, decimal b, decimal c)
            {
                Spec.Requires(a >= 0m && a <= 1m && b >= -1000m && b <= 1m && c >= 1m && c <= 2m, "p");
                Spec.Ensures<decimal>(r => r <= 5m, "at most five");
                var d = a - b;
                return Math.Abs(b) * c;
            }
            """, "at most five");
    }

    [Fact]
    public async Task CheckedNarrowing_OnOneBranch_DoesNotBoundTheOtherBranch()
    {
        // checked((int)l) has the term of the long l, within int's range only where it did not throw. l = 10^11,
        // flag = false: the other branch returns false.
        await AssertNotProvedAsync("""
            public static bool Checked(long l, decimal c, bool flag)
            {
                Spec.Requires(c >= 0m && c <= 1m, "c");
                Spec.Ensures<bool>(r => r, "always");
                if (flag && l >= -1000 && l <= 1000) { var d = (decimal)checked((int)l) * c; return d >= 0m || d < 0m; }
                return l <= 10000000000L;
            }
            """, "always");
    }

    [Fact]
    public async Task Int128Conversion_OnOneBranch_DoesNotBoundTheOtherBranch()
    {
        // (decimal)i is within decimal's range only where it did not throw. i = 10^30, flag = false: false.
        await AssertNotProvedAsync("""
            public static bool I128(Int128 i, decimal c, bool flag)
            {
                Spec.Requires(c >= 0m && c <= 1m, "c");
                Spec.Ensures<bool>(r => r, "always");
                var k = (Int128)1000000000000 * (Int128)1000000000000 * (Int128)10000;
                if (flag && i >= -k && i <= k) { var d = (decimal)i * c; return d >= 0m || d < 0m; }
                return i <= k * (Int128)10;
            }
            """, "always");
    }

    [Fact]
    public async Task NegatedOperand_TrueBoundsStillProve()
    {
        // The mirrored interval is still used: -b * c with b in [-1, 1000] and c in [1, 2] lies in [-2000, 2].
        await AssertProvedAsync("""
            public static decimal NegBounds(decimal b, decimal c)
            {
                Spec.Requires(b >= -1m && b <= 1000m && c >= 1m && c <= 2m, "p");
                Spec.Ensures<decimal>(r => r >= -2000m && r <= 2m, "in range");
                return -b * c;
            }
            """);
    }
}
