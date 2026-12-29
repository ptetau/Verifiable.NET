# Loops and recursion

The prover does not run a loop. It needs two facts from you: what stays true on every pass, and why the loop stops.

- [A loop with an invariant](#a-loop-with-an-invariant)
- [What Z3 checks](#what-z3-checks)
- [The rules](#the-rules)
- [`foreach`](#foreach)
- [Recursion](#recursion)
- [Writing a good invariant](#writing-a-good-invariant)

## A loop with an invariant

```csharp
[Verifiable]
public static class Counting
{
    public static int CountPositive(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault, "The array is initialized.");
        Spec.Ensures<int>(r => r >= 0 && r <= xs.Length, "The count is between zero and the length.");

        var count = 0;
        var i = 0;
        while (i < xs.Length)
        {
            Spec.LoopInvariant(i >= 0 && i <= xs.Length && count >= 0 && count <= i,
                "The index stays in range and the count never passes it.");
            Spec.Decreases(xs.Length - i, "One fewer item remains on each pass.");

            if (xs[i] > 0) count++;
            i++;
        }
        return count;
    }
}
```

| Call | Meaning |
| --- | --- |
| `Spec.LoopInvariant(condition, because)` | A fact that holds before the loop and at the top of every pass. |
| `Spec.Decreases(measure, because)` | A non-negative `int` or `long` that gets smaller on every pass. It shows the loop ends. |

After the loop, the prover knows only the invariant and that the loop condition is false. Anything else you knew about the variables the loop changes is gone.

## What Z3 checks

| Check | `VER102` kind when it fails |
| --- | --- |
| The invariant holds right before the loop is entered. | `LoopInvariantEntry` |
| The invariant still holds at the end of every pass. | `LoopInvariantStep` |
| The measure starts `>= 0`. | `LoopDecreasesEntry` |
| The measure stays `>= 0` and strictly drops on every pass that goes round again. | `LoopDecreasesStep` |

The measure is read at the top of the body. So a pass after which the loop condition fails (the loop exits) may leave it negative. For `for (; i < j; i++, j--)` with `Spec.Decreases(j - i, ...)` that last pass is fine.

## The rules

- **First in the body.** `Spec.LoopInvariant` and `Spec.Decreases` are the first statements of the loop body, before any other statement. They are checked where the loop is entered and at the top of every pass, so one written further down would not mean what it says. That is `VER101`.
- **Every `while`, `do` and `for` loop needs a `Spec.Decreases`.** Without it nothing shows the loop ends, and a proof about what follows it would hold without ever being used. That is `VER101`.
- **A `while` or `do` body with neither call is `VER005`.** A `foreach` needs neither.
- **Loops can be nested.** Each loop has its own invariant and measure. An inner loop runs all its passes on every pass of the outer one.
- **Values the loop carries round keep their type's rules.** A local assigned in the body is checked against its type's rules on entry and after every pass. See [where type rules are assumed](contracts.md#where-type-rules-are-assumed-and-checked).

A `for` loop works the same way:

```csharp
[Verifiable]
public static class Totals
{
    public static long Sum(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length <= 1000, "A short, initialized array.");
        Spec.Requires(xs.All(x => x >= 0 && x <= 1000), "Items are small and not negative.");
        Spec.Ensures<long>(r => r >= 0 && r <= 1000L * xs.Length, "The total is bounded by the item bound.");

        long total = 0;
        for (var i = 0; i < xs.Length; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= xs.Length && total >= 0 && total <= 1000L * i,
                "The running total is bounded by the items seen so far.");
            Spec.Decreases(xs.Length - i, "i goes up.");

            total += xs[i];
        }
        return total;
    }
}
```

To state that the loop computes an exact total, use `Spec.Sum`. See [Totals and lemmas](totals-and-lemmas.md).

## `foreach`

A `foreach` over a finite collection ends on its own and needs no `Spec.Decreases`. It needs a `Spec.LoopInvariant` only when a proof depends on what the loop worked out.

Here nothing does, so there is no invariant:

```csharp
[Verifiable]
public static class Flags
{
    public static bool AnyNegative(ImmutableList<int> xs)
    {
        Spec.Requires(xs.All(x => x >= -100 && x <= 100), "Items are small.");

        var found = false;
        foreach (var x in xs)
        {
            if (x < 0) found = true;
        }
        return found;
    }
}
```

- Without an invariant, the prover knows nothing about a local that the loop changes, beyond its type's rules. To prove something about it after the loop, such as a bound on a total, say so in a `Spec.LoopInvariant`.
- `foreach` over an `ImmutableArray<T>` or `ImmutableList<T>` hands out the items of the sequence. Facts about them from `Spec.Requires` (for example `xs.All(...)`) hold for each item.
- The loop does not know which item it is on. Use an indexed `for` or `while` loop when the proof needs the position.
- A collection that may be null (`ImmutableList<int>?`) must be checked first, since `foreach` over null throws.
- `foreach` over a `ReadOnlySpan<T>` is modelled for anything but `char`.

## Recursion

A method that calls itself needs a termination measure at the top: `Spec.Decreases(measure, because)`, a non-negative `int` or `long` expression over the parameters. The same holds for each method in a cycle of `[Verifiable]` methods that call each other.

```csharp
[Verifiable]
public static class Triangle
{
    public static int Sum(int n)
    {
        Spec.Requires(n >= 0 && n <= 200, "Small non-negative input.");
        Spec.Ensures<int>(r => 2 * r == n * (n + 1), "The triangle number.");
        Spec.Decreases(n, "n goes down by one at each call.");

        return n == 0 ? 0 : n + Sum(n - 1);
    }
}
```

| Situation | Result |
| --- | --- |
| A recursive method without `Spec.Decreases` | `VER101` |
| At a recursive call, the callee's measure is negative or not smaller than the caller's measure on entry | `VER102` `RecursionDecreases` |

Without this rule, a method that never returns would prove any postcondition.

Local functions are not analysed and are `VER005`. Use a `static` method.

## Writing a good invariant

When a loop proof fails, the kind of failure tells you what to change.

| Failure | Usual cause | Fix |
| --- | --- | --- |
| `LoopInvariantEntry` | The invariant is false before the first pass. | Check the initial values. Is the range right for an empty collection? |
| `LoopInvariantStep` | The body can break the invariant, or the invariant is too weak to prove itself. | Add the missing fact. Bounds on the index (`i >= 0 && i <= n`) are needed almost always. |
| `Postcondition` after the loop | The invariant does not say enough about the result. | Add the relation between the accumulator and the index, such as `count <= i`. |
| `Overflow` in the body | Nothing bounds the accumulator. | Bound the inputs in `Spec.Requires`, and carry a bound in the invariant, such as `total <= 1000L * i`. |
| `CollectionBounds` in the body | The invariant does not bound the index. | Add `i >= 0 && i < xs.Length`, or the bound the loop condition leaves out. |

More in [Troubleshooting](../troubleshooting.md).
