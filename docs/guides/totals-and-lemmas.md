# Totals and lemmas

Use `Spec.Sum` to say "the result is the sum of these items". Use a `[Ghost]` lemma to prove a fact once and reuse it.

- [Totals: `Spec.Sum`](#totals-specsum)
- [What proves and what does not](#what-proves-and-what-does-not)
- [Overflow of a sum](#overflow-of-a-sum)
- [Sums of `decimal`, `double` and `float`](#sums-of-decimal-double-and-float)
- [Limits of `Spec.Sum`](#limits-of-specsum)
- [Lemmas](#lemmas)

## Totals: `Spec.Sum`

`Spec.Sum(start, end, k => term)` is the sum of `term` for every `int` index `k` with `start <= k < end`.

```csharp
[Verifiable]
public static class Ledgers
{
    public static long Balance(ImmutableArray<long> entries)
    {
        Spec.Requires(!entries.IsDefault && entries.Length <= 1000 &&
            entries.All(e => e >= -1_000_000 && e <= 1_000_000), "A bounded ledger.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, entries.Length, k => entries[k]),
            "The balance is the sum of the entries.");

        long total = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= entries.Length &&
                total >= -1_000_000L * i && total <= 1_000_000L * i &&
                total == Spec.Sum(0, i, k => entries[k]), "total is the sum of the entries before i.");
            Spec.Decreases(entries.Length - i, "i goes up.");

            total += entries[i];
        }
        return total;
    }
}
```

The pattern is always the same: the invariant says `total == Spec.Sum(0, i, ...)`, and the postcondition says the same with the full length.

Facts about `Spec.Sum`:

- There are five overloads, by the type of the term: `int`, `long`, `decimal`, `double` and `float`.
- A range with `end <= start` is empty and sums to `0`.
- Use it anywhere `Spec.ForAll` works: in `Spec.Requires`, `Spec.Ensures`, `Spec.LoopInvariant`, `[Invariant]` members, and in ordinary code.
- The term is a single-expression lambda that only reads, like the predicate of `Spec.ForAll`. A lambda that assigns or increments a variable is `VER101`.

`LedgerEngine.SumEntrySides` and `LedgerEngine.ComputeTrialBalance` in the [AccountingApp sample](../../samples/AccountingApp/README.md) state their totals this way.

### A sequence and its update

When a method sums a sequence and also its update (`entries.Add(x)`), the prover links the two sums: over any range they are equal unless the two sequences differ at some index in it. So the sum over the new entries below the old length is the old sum, and one step adds the new entry.

```csharp
public sealed record Ledger(ImmutableArray<long> Entries, long Balance);

[Verifiable]
public static class Posting
{
    public static Ledger Post(Ledger ledger, long amount)
    {
        Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
        Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
        Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
        Spec.Ensures<Ledger>(r => r is not null && !r.Entries.IsDefault &&
            (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced.");

        return new Ledger(ledger.Entries.Add(amount), ledger.Balance + amount);
    }
}
```

This link is used for terms that read the sequence only at the index (`xs[k]`, `xs[k].Amount`).

## What proves and what does not

**How a sum is proved.** Each distinct term gets its own function in Z3, defined by `sum(s, e) = 0` when `e <= s`, and otherwise `sum(s, e - 1) + term(e - 1)`. At each place a sum is used, the analyzer states two steps of that definition (for `e` and for `e - 1`), or every step when both bounds are constants at most 64 apart. Z3 never unfolds a sum on its own, so proofs stay fast.

| Fact | Proves? |
| --- | --- |
| One step: from `total == Spec.Sum(0, i, ...)` to `total + term(i) == Spec.Sum(0, i + 1, ...)` | Yes. This is what a loop needs. |
| An empty range is `0`; a range of one term is that term | Yes. |
| A short constant range (bounds are constants at most 64 apart) | Yes, computed completely. |
| The sum over a list built in the method from up to 16 known items (`[a, b]`, `.Add(a).Add(b)`) | Yes, computed completely. An entry of known lines that adds up to zero proves. |
| A LINQ count is a sum of ones: `xs.Count(x => p(x)) == Spec.Sum(0, xs.Count, k => p(xs[k]) ? 1 : 0)` | Yes, when both write the condition the same way. Not under `[CheckedArithmetic]`. |
| A total for each of several things: from `total == Spec.Sum(..., k => xs[k].Account == account ? ... : 0)` for one account to `Spec.ForAll(0, n, a => balances[a] == Spec.Sum(..., k => xs[k].Account == a ? ... : 0))` for all | Yes, when both write the term the same way. |
| A wrong total | Refuted with a `VER102` counterexample. |
| The step at the start of the range: `sum(s, e) = term(s) + sum(s + 1, e)` for `s < e` | Yes, for exact sums (below). A loop that counts down needs it. |
| The split law: `a <= b <= c` implies `sum(a, c) == sum(a, b) + sum(b, c)` | Yes, for exact sums, for each two sums of the same term used in the method that share an end point. |
| Other facts that need induction over a range of unknown length: `Spec.Sum(0, n, k => 1) == n`, `Spec.Sum(0, n, k => xs[k]) <= 100 * n` | No. Prove them with a [lemma](#lemmas), or with a loop whose invariant keeps the bounds you need. |
| Terms that multiply unknowns (`k => (long)k * k`) | Often undecided (`VER103`): the arithmetic is nonlinear. |

**Exact sums** are `int` and `long` sums, and `decimal` sums whose terms can never make a partial sum round, such as `(decimal)xs[k]` of `int` items.

The start step and the split law are **not** stated for:

- a `decimal` sum that may round. `decimal` `+` rounds each step, so it is not associative. On every runtime, `Spec.Sum(0, 3, ...)` of `[1e28, 0.5, 0.5]` is `1e28` (each `0.5` is rounded away), but `Spec.Sum(0, 1, ...) + Spec.Sum(1, 3, ...)` is `1e28 + 1`;
- `double` and `float` sums, which round each step too.

**Reading a failure.** A fact that needs induction fails with `VER102`. The counterexample may hold only for the steps the analyzer stated, not for the real sum. Read it as "not proved".

**The `+` between two sums** in `Spec.Sum(0, k, ...) + Spec.Sum(k, n, ...)` is ordinary C# arithmetic, checked for overflow like any other. To show it fits, bound the two sums, for example with a lemma.

## Overflow of a sum

At run time `Spec.Sum` returns the exact sum and throws `OverflowException` when that sum does not fit the result type. The partial sums never overflow on the way (`int` terms add up in a `long`, `long` terms in an `Int128`), so the order of the terms does not matter.

The prover reads the sum as an exact integer and checks, wherever `Spec.Sum` is evaluated, that it is within the range of the result type.

- The check is made in every arithmetic mode, also under `[UncheckedArithmetic]`, because `Spec.Sum` itself always checks.
- A failure is a `VER102` `Overflow`.
- The result is never assumed to be in range, since that would make its own check pass by assumption.
- The term's own arithmetic is checked like the body of `Spec.ForAll`, for every `k` in the range.

How to make the check pass:

| Situation | What to do |
| --- | --- |
| **Widen the terms.** `int` terms of a `long` sum; `int` or `long` terms of a `decimal` sum. | Nothing to check. A range has fewer than 2^32 indices, so these can never overflow. Write `k => (long)xs[k]` or `k => (decimal)entries[k]`. |
| **Terms narrower than the result** (`byte` terms of an `int` sum). | Bound the length. The prover knows `n` terms add up to at most `n` times the largest value. |
| **Items with their own rules** (`amounts[k].Value`, `order.Lines[k].Amount`). | Often nothing. Each element keeps its `IsValid` and `[Invariant]` rules. If every term is within the result type's range divided by 2^32 - 1 (about ±1.8 · 10^19 for `decimal`, ±2^31 for `long`), the sum fits. So a `decimal` total of amounts that are at most 1000 by their alias proves with no bound on the length. |
| **Same-type sums** (`int` terms of an `int` sum). | Get the bound from somewhere else, usually a loop invariant that bounds the running total, as in the first example. Item rules do not help: 2^31 - 1 items of 1000 do not fit an `int`. |

For items with their own rules, no quantifier is added. The check picks one index (a fresh constant standing for an index whose term would be out of bounds) and uses the element rules at that index. The rules are assumed at the indices the analyzer unfolds.

## Sums of `decimal`, `double` and `float`

**`decimal`**

- The terms are added one by one with `decimal` `+`, in index order, exactly as a loop `total += term(k)` would. So the result and its rounding are the loop's, and the prover reads it the same way: each step is the rounding of the exact step.
- A partial sum that leaves the `decimal` range does not throw. It is kept exactly until the sum is back in range, where it is rounded as `+` rounds. `Spec.Sum` throws only when the final sum is outside `decimal.MinValue..MaxValue`.
- Terms with a known size and scale (such as `(decimal)entries[k]` of `long` entries) add up exactly.

**`double` and `float`**

- The terms are added one by one from `+0.0` (`+0.0f`), in index order, each with the type's own `+` (nearest-even, one rounding per term), exactly as a loop `var total = 0.0; ... total += term(k);` would.
- An empty range is `+0.0`. The sum of one `-0.0` is `+0.0`. NaN and infinities propagate as in a loop.
- Floating-point addition is not associative. `Spec.Sum(0, 3, k => xs[k])` is `(0 + xs[0] + xs[1]) + xs[2]`, never `xs[0] + (xs[1] + xs[2])`.
- It never throws and has no overflow check. An overflow is an infinity, as in the loop.
- A term that calls a math library function (`Math.Sin(xs[k])`) is `VER101`. Compute it in a local first.
- A loop whose invariant states `total == Spec.Sum(0, i, ...)` over `double` or `float` terms proves. But the check that the assumptions are satisfiable can run out of its budget and report `VER106`. That is an error: a proof that is not confirmed non-vacuous does not count. Simplify the loop or split it into helpers if that happens.

**C# 12 and earlier.** A `ulong` term converts to both `decimal` and `double`, which is ambiguous before C# 13. (The `double` and `float` overloads have `[OverloadResolutionPriority(-1)]`, which C# 13 honours.) Write `k => (decimal)xs[k]` or `(double)xs[k]`.

## Limits of `Spec.Sum`

- The term is a single-expression lambda.
- `Spec.Sum` may be nested in `Spec.ForAll`, `Spec.Exists` and another `Spec.Sum`. For prefix sums: `Spec.ForAll(0, n, j => prefix[j] == Spec.Sum(0, j, k => xs[k]))`.
- It may not appear inside the lambda of a LINQ query such as `xs.All(...)` (`VER101`).
- A sum nested in another sum's term gets no unfolding steps, so facts about it rarely prove.
- `Spec.Sum` over `nint` is not modelled.
- **Under `[CheckedArithmetic]`** (bit-vectors) the sum's value is a bit-vector and its overflow check uses a separate exact sum, twice as wide. Loops prove with widened terms (`k => (long)(k % 2)` in a `long` sum), which need no check. The check of a same-type sum (`int` terms of an `int` sum) does not prove there, because nothing links the running total to the exact sum. Use the default integer model for those.

## Lemmas

A lemma is a fact proved once and used where it is needed. It is a `static void` method of a `[Verifiable]` type, marked `[Ghost, Conditional("VERIFIABLE_SPEC")]`. Its fact is its `Spec.Ensures`.

```csharp
[Verifiable]
public static class Halving
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Bounded(ImmutableArray<int> xs, int s, int e)
    {
        Spec.Requires(!xs.IsDefault && 0 <= s && s <= e && e <= xs.Length && xs.All(x => x >= 0 && x <= 100), "Small items.");
        Spec.Decreases(e - s, "The range gets shorter.");
        Spec.Ensures(Spec.Sum(s, e, i => (long)xs[i]) >= 0 && Spec.Sum(s, e, i => (long)xs[i]) <= 100L * (e - s), "At most 100 a term.");

        if (s < e) Bounded(xs, s, e - 1);   // the induction step
    }

    public static long Halves(ImmutableArray<int> xs, int k)
    {
        Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100), "k is inside.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]), "The total.");

        Bounded(xs, 0, k);                  // so the + below cannot overflow
        Bounded(xs, k, xs.Length);
        return Spec.Sum(0, k, i => (long)xs[i]) + Spec.Sum(k, xs.Length, i => (long)xs[i]);   // the split law
    }
}
```

How a lemma works:

- **It is proved where it is declared**, like any method.
- **A recursive call to itself is the induction step.** So a recursive lemma needs a `Spec.Decreases`. Without it the call would assume what it proves.
- **Verified code calls it as a statement.** The call must meet its preconditions (`VER102` otherwise). After the call the lemma's postconditions are assumed, on that path only.
- **It costs nothing at run time.** `[Conditional("VERIFIABLE_SPEC")]` makes the compiler remove each call, with the evaluation of its arguments. So an argument that changes state (`Lemma(i++)`, `Lemma(i ??= 1)`, a call of a `void`, `[Unverifiable]` or `[Effects]` method) is `VER101`: do that before the call.
- A lemma may call other lemmas, and is checked for termination like any recursive method.
- A lemma may be generic, with type parameters [limited to a class or record](generics.md#a-type-says-what-it-holds). It is proved once for every type argument, and assumed at each call for the call's type arguments.
- A lemma whose preconditions can never hold is `VER105`.

What is refused (`VER006`):

| Code | Why |
| --- | --- |
| A call to a `[Ghost]` function (one that returns a value) outside a contract | It is specification-only. |
| A call to a lemma that lacks `[Conditional("VERIFIABLE_SPEC")]` | It would run proof-only code. |
| A call to a lemma declared outside a `[Verifiable]` type | It is not proved, so it is not a lemma. |

A lemma of another assembly built with `Verifiable.Generators` exports its preconditions and postconditions, and is used the same way.
