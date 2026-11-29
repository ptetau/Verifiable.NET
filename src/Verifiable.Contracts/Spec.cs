using System;
using System.Diagnostics;
using System.Numerics;

namespace Verifiable.Contracts;

/// <summary>
/// Type-safe, zero-runtime-overhead compile-time specification calls analyzed by the Verifiable.NET Z3 SMT prover
/// and stripped from compiled IL via <see cref="ConditionalAttribute"/>.
/// </summary>
public static class Spec
{
    /// <summary>
    /// The reserved clause value <c>"-"</c>, which is not a clause ID. Write <c>clause: Spec.Technical</c> on a proof-only <c>Requires</c> or <c>Ensures</c>
    /// (or <c>Clause = Spec.Technical</c> on an attribute): it is proved and checked like any contract, and only left out of the
    /// clause coverage gate (<c>VER403</c>). It is not a clause ID. Not allowed on <c>Spec.Hole</c> or <c>[Clause]</c>.
    /// </summary>
    public const string Technical = "-";

    /// <summary>
    /// Marks a method body that has not been written yet. The build always fails on it (<c>VER408</c>, Debug and Release alike),
    /// the method is never treated as proved, and with <c>VERIFIABLE_AGENT=1</c> the build lists the hole with its signature,
    /// contracts and clause text so an agent knows what to write. Use it as <c>return Spec.Hole&lt;T&gt;("C3");</c>.
    /// </summary>
    /// <typeparam name="T">Return type of the enclosing method.</typeparam>
    /// <param name="clause">Optional ID of the spec clause the missing body implements (for example <c>"C3"</c>). It must be a constant string.</param>
    /// <returns>Never returns: at run time it throws <see cref="InvalidOperationException"/>.</returns>
    /// <exception cref="InvalidOperationException">Always, because the body is unfilled.</exception>
    public static T Hole<T>(string? clause = null) =>
        throw new InvalidOperationException(clause is null ? "Unfilled Spec.Hole" : "Unfilled Spec.Hole for clause " + clause);

    /// <summary>
    /// The statement form of <see cref="Hole{T}(string?)"/>, for methods that return <see langword="void"/>.
    /// </summary>
    /// <param name="clause">Optional ID of the spec clause the missing body implements (for example <c>"C3"</c>). It must be a constant string.</param>
    /// <exception cref="InvalidOperationException">Always, because the body is unfilled.</exception>
    public static void Hole(string? clause = null) =>
        throw new InvalidOperationException(clause is null ? "Unfilled Spec.Hole" : "Unfilled Spec.Hole for clause " + clause);

    /// <summary>
    /// Declares a method precondition that callers inside <c>[Verifiable]</c> scopes must satisfy under their dominant path condition,
    /// and that <c>[InboundPort]</c> wrappers enforce at runtime.
    /// </summary>
    /// <param name="condition">A pure C# boolean expression over method parameters and visible state.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void Requires(bool condition, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a method postcondition over the return value <typeparamref name="TResult"/> that must hold on every return path.
    /// </summary>
    /// <typeparam name="TResult">Return type of the enclosing method.</typeparam>
    /// <param name="predicate">A pure lambda predicate referencing the return value and method inputs.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void Ensures<TResult>(Func<TResult, bool> predicate, string? because = null, string? clause = null)
    {
        _ = predicate;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a method postcondition over the return value via <see cref="Result{TResult}"/> that must hold on every return path.
    /// </summary>
    /// <param name="condition">A pure C# boolean expression referencing <see cref="Result{TResult}"/> and method inputs.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void Ensures(bool condition, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Symbolic placeholder representing the enclosing method's return value inside <see cref="Ensures(bool, string?, string?)"/>.
    /// </summary>
    /// <typeparam name="TResult">Return type of the enclosing method.</typeparam>
    [PureAxiom]
    public static TResult Result<TResult>() => default!;

    /// <summary>
    /// Declares an inductive loop invariant checked on loop entry and preserved across every loop back-edge.
    /// Place it among the first statements of the body of the loop being verified, before any other statement.
    /// </summary>
    /// <param name="condition">A pure C# boolean expression over loop variables.</param>
    /// <param name="because">Optional human-readable explanation of why this invariant holds.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void LoopInvariant(bool condition, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a non-negative integer ranking expression that strictly decreases on every iteration of the enclosing loop.
    /// Every <c>while</c>, <c>do</c> and <c>for</c> loop needs one, placed among the first statements of its body.
    /// At the top of a recursive method it is the measure that goes down at every recursive call.
    /// </summary>
    /// <param name="measure">A non-negative <see cref="int"/> expression that strictly decreases per iteration.</param>
    /// <param name="because">Optional human-readable explanation of why this loop terminates.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void Decreases(int measure, string? because = null, string? clause = null)
    {
        _ = measure;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a conditional method precondition that must hold whenever <paramref name="condition"/> is true.
    /// Equivalent to <c>Spec.Requires(Spec.Implies(condition, requirement), because)</c>.
    /// </summary>
    /// <param name="condition">Guard condition under which <paramref name="requirement"/> applies.</param>
    /// <param name="requirement">A pure C# boolean expression that must hold when <paramref name="condition"/> is true.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void RequiresWhen(bool condition, bool requirement, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = requirement;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a conditional method postcondition over the return value <typeparamref name="TResult"/>
    /// that must hold on every return path where <paramref name="condition"/> was true at method entry.
    /// </summary>
    /// <typeparam name="TResult">Return type of the enclosing method.</typeparam>
    /// <param name="condition">Guard condition over method inputs under which <paramref name="predicate"/> must hold.</param>
    /// <param name="predicate">A pure lambda predicate referencing the return value and method inputs.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void EnsuresWhen<TResult>(bool condition, Func<TResult, bool> predicate, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = predicate;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Declares a conditional method postcondition over <see cref="Result{TResult}"/>
    /// that must hold on every return path where <paramref name="condition"/> was true at method entry.
    /// </summary>
    /// <param name="condition">Guard condition over method inputs under which <paramref name="postcondition"/> must hold.</param>
    /// <param name="postcondition">A pure C# boolean expression referencing <see cref="Result{TResult}"/> and method inputs.</param>
    /// <param name="because">Optional human-readable explanation of the spirit of this requirement.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void EnsuresWhen(bool condition, bool postcondition, string? because = null, string? clause = null)
    {
        _ = condition;
        _ = postcondition;
        _ = because;
        _ = clause;
    }

    /// <summary>
    /// Logical implication (<c>antecedent =&gt; consequent</c>). Lowered directly to SMT-LIB <c>(=&gt; antecedent consequent)</c>
    /// and equivalent to <c>!antecedent || consequent</c> at runtime.
    /// </summary>
    /// <param name="antecedent">Condition that, when true, requires <paramref name="consequent"/> to be true.</param>
    /// <param name="consequent">Consequence that must hold whenever <paramref name="antecedent"/> is true.</param>
    [PureAxiom]
    public static bool Implies(bool antecedent, bool consequent) => !antecedent || consequent;

    /// <summary>
    /// Quantifies universally over every integer index <c>i</c> in the half-open range
    /// <c>[startInclusive, endExclusive)</c>. Lowered by Z3 to a bounded <c>forall</c> quantifier.
    /// </summary>
    /// <param name="startInclusive">Inclusive lower index bound.</param>
    /// <param name="endExclusive">Exclusive upper index bound.</param>
    /// <param name="predicate">Pure predicate evaluated for each index <c>i</c>.</param>
    [PureAxiom]
    public static bool ForAll(int startInclusive, int endExclusive, Func<int, bool> predicate)
    {
        for (var i = startInclusive; i < endExclusive; i++)
        {
            if (!predicate(i)) return false;
        }
        return true;
    }

    /// <summary>
    /// Quantifies existentially over integer indices <c>i</c> in the half-open range
    /// <c>[startInclusive, endExclusive)</c>. Lowered by Z3 to a bounded <c>exists</c> quantifier.
    /// </summary>
    /// <param name="startInclusive">Inclusive lower index bound.</param>
    /// <param name="endExclusive">Exclusive upper index bound.</param>
    /// <param name="predicate">Pure predicate evaluated for each index <c>i</c>.</param>
    [PureAxiom]
    public static bool Exists(int startInclusive, int endExclusive, Func<int, bool> predicate)
    {
        for (var i = startInclusive; i < endExclusive; i++)
        {
            if (predicate(i)) return true;
        }
        return false;
    }

    /// <summary>
    /// The sum of <paramref name="term"/> over every integer index <c>k</c> in the half-open range
    /// <c>[startInclusive, endExclusive)</c>; an empty range (<c>endExclusive &lt;= startInclusive</c>) sums to 0.
    /// The prover reads it as the exact sum, defined step by step (sum to e = sum to e - 1, plus the term at e - 1).
    /// </summary>
    /// <param name="startInclusive">Inclusive lower index bound.</param>
    /// <param name="endExclusive">Exclusive upper index bound.</param>
    /// <param name="term">Pure term evaluated once for each index <c>k</c>, in increasing order.</param>
    /// <returns>The exact sum. The partial sums never overflow: they are kept in a <see cref="long"/>.</returns>
    /// <exception cref="OverflowException">The exact sum is outside the range of <see cref="int"/>, in every arithmetic mode.</exception>
    [PureAxiom]
    public static int Sum(int startInclusive, int endExclusive, Func<int, int> term)
    {
        // At most 2^32 - 1 terms of magnitude at most 2^31: the total stays within (-2^63, 2^63).
        long total = 0;
        for (var k = startInclusive; k < endExclusive; k++)
        {
            total += term(k);
        }
        return checked((int)total);
    }

    /// <summary>
    /// The sum of <paramref name="term"/> over every integer index <c>k</c> in the half-open range
    /// <c>[startInclusive, endExclusive)</c>; an empty range (<c>endExclusive &lt;= startInclusive</c>) sums to 0.
    /// The prover reads it as the exact sum, defined step by step (sum to e = sum to e - 1, plus the term at e - 1).
    /// </summary>
    /// <param name="startInclusive">Inclusive lower index bound.</param>
    /// <param name="endExclusive">Exclusive upper index bound.</param>
    /// <param name="term">Pure term evaluated once for each index <c>k</c>, in increasing order.</param>
    /// <returns>The exact sum. The partial sums never overflow: they are kept in an <see cref="Int128"/>.</returns>
    /// <exception cref="OverflowException">The exact sum is outside the range of <see cref="long"/>, in every arithmetic mode.</exception>
    [PureAxiom]
    public static long Sum(int startInclusive, int endExclusive, Func<int, long> term)
    {
        // At most 2^32 - 1 terms of magnitude at most 2^63: the total stays within (-2^95, 2^95).
        Int128 total = 0;
        for (var k = startInclusive; k < endExclusive; k++)
        {
            total += term(k);
        }
        return checked((long)total);
    }

    /// <summary>
    /// The sum of <paramref name="term"/> over every integer index <c>k</c> in the half-open range
    /// <c>[startInclusive, endExclusive)</c>; an empty range (<c>endExclusive &lt;= startInclusive</c>) sums to 0.
    /// The prover reads it as the exact sum, defined step by step (sum to e = sum to e - 1, plus the term at e - 1).
    /// </summary>
    /// <param name="startInclusive">Inclusive lower index bound.</param>
    /// <param name="endExclusive">Exclusive upper index bound.</param>
    /// <param name="term">Pure term evaluated for each index <c>k</c>, in increasing order (once more when a partial sum overflows).</param>
    /// <returns>
    /// The terms added one by one with <see cref="decimal"/> <c>+</c>, in increasing order of <c>k</c>, so the result
    /// (and its rounding) is exactly that of a loop <c>total += term(k)</c>. A partial sum outside the range of
    /// <see cref="decimal"/> does not throw: the exact sum, rounded once, is returned instead.
    /// </returns>
    /// <exception cref="OverflowException">The exact sum is outside <see cref="decimal.MinValue"/>..<see cref="decimal.MaxValue"/>.</exception>
    [PureAxiom]
    public static decimal Sum(int startInclusive, int endExclusive, Func<int, decimal> term)
    {
        var total = 0m;
        for (var k = startInclusive; k < endExclusive; k++)
        {
            var value = term(k);
            try
            {
                total += value;
            }
            catch (OverflowException)
            {
                return ExactDecimalSum(startInclusive, endExclusive, term);
            }
        }
        return total;
    }

    /// <summary>The exact sum of the terms, rounded once (half to even); <see cref="OverflowException"/> when it does not fit.</summary>
    private static decimal ExactDecimalSum(int startInclusive, int endExclusive, Func<int, decimal> term)
    {
        var total = BigInteger.Zero;
        var scale = 0;
        for (var k = startInclusive; k < endExclusive; k++)
        {
            var bits = decimal.GetBits(term(k));
            var termScale = (bits[3] >> 16) & 0xFF;
            var mantissa = new BigInteger((uint)bits[0])
                | (new BigInteger((uint)bits[1]) << 32)
                | (new BigInteger((uint)bits[2]) << 64);
            if (bits[3] < 0) mantissa = -mantissa;
            if (termScale > scale)
            {
                total *= BigInteger.Pow(10, termScale - scale);
                scale = termScale;
            }
            total += mantissa * BigInteger.Pow(10, scale - termScale);
        }
        return ExactToDecimal(total, scale);
    }

    /// <summary>The decimal nearest to <c>units / 10^scale</c> (ties to even); <see cref="OverflowException"/> when it does not fit.</summary>
    private static decimal ExactToDecimal(BigInteger units, int scale)
    {
        var limit = (BigInteger.One << 96) - 1;
        var negative = units.Sign < 0;
        var magnitude = BigInteger.Abs(units);
        for (var drop = 0; drop <= scale; drop++)
        {
            var divisor = BigInteger.Pow(10, drop);
            var q = BigInteger.DivRem(magnitude, divisor, out var rem);
            var twice = rem * 2;
            if (twice > divisor || (twice == divisor && !q.IsEven))
            {
                q += 1;
            }
            if (q <= limit)
            {
                var lo = unchecked((int)(uint)(q & uint.MaxValue));
                var mid = unchecked((int)(uint)((q >> 32) & uint.MaxValue));
                var hi = unchecked((int)(uint)(q >> 64));
                return new decimal(lo, mid, hi, negative && !q.IsZero, (byte)(scale - drop));
            }
        }
        throw new OverflowException("Spec.Sum: the sum is outside the range of decimal.");
    }

    /// <summary>
    /// Declares a non-negative 64-bit integer ranking expression that strictly decreases on every iteration of the enclosing loop.
    /// </summary>
    /// <param name="measure">A non-negative <see cref="long"/> expression that strictly decreases per iteration.</param>
    /// <param name="because">Optional human-readable explanation of why this loop terminates.</param>
    /// <param name="clause">Optional ID of the spec clause this contract came from (for example <c>"C2"</c>). It must be a constant string. It never changes a proof; the build uses it to report which clauses have code.</param>
    [Conditional("VERIFIABLE_SPEC")]
    [PureAxiom]
    public static void Decreases(long measure, string? because = null, string? clause = null)
    {
        _ = measure;
        _ = because;
        _ = clause;
    }
}
