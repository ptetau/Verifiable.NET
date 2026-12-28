# Troubleshooting

Start from the diagnostic ID in the build output. Each section below gives the likely cause and what to do.

- [See the whole message first](#see-the-whole-message-first)
- [A proof fails (`VER102`)](#a-proof-fails-ver102)
- [The solver cannot decide (`VER103`)](#the-solver-cannot-decide-ver103)
- [Code is refused (`VER101`, `VER006`)](#code-is-refused-ver101-ver006)
- [Contradictory premises (`VER105`, `VER106`)](#contradictory-premises-ver105-ver106)
- [Z3 is not found (`VER104`)](#z3-is-not-found-ver104)
- [A suppression is reported (`VER107`)](#a-suppression-is-reported-ver107)
- [The build is slow](#the-build-is-slow)
- [It passes locally and fails in CI](#it-passes-locally-and-fails-in-ci)
- [Asking for help](#asking-for-help)

## See the whole message first

`dotnet build` shows one line per diagnostic. The full message has the counterexample, the failing clause and a `Fix:` line.

```bash
verifiable-query check --project MyProject.csproj
verifiable-query check --project MyProject.csproj --target Orders.Total      # just one method
verifiable-query explain VER102                                               # the rule, with an example
```

## A proof fails (`VER102`)

Z3 found real inputs that break something. The message names the **obligation kind**. Read the counterexample first: it is usually an edge case you did not think of (zero, a negative number, `int.MaxValue`, an empty list).

A counterexample is not always a bug in the body. Often the body is right and a precondition is missing.

### `Overflow`

```csharp
[Verifiable]
public static class Orders
{
    public static int Total(int price, int quantity)
    {
        Spec.Requires(price >= 0 && quantity >= 0, "Prices and quantities are not negative.");
        Spec.Ensures<int>(r => r >= 0, "A total is not negative.");
        return price * quantity;   // VER102 (Overflow): price = 2144984726, quantity = 1612486605
    }
}
```

Bound the inputs so the result fits. A code fix ("Add Spec.Requires bounds ...") writes safe constant bounds for a sum, difference or product of parameters; widen them if your callers need more:

```csharp
[Verifiable]
public static class Orders
{
    public static int Total(int price, int quantity)
    {
        Spec.Requires(price >= 0 && price <= 1_000_000, "Prices are 0 to 1,000,000.");
        Spec.Requires(quantity >= 0 && quantity <= 1_000, "Quantities are 0 to 1,000.");
        Spec.Ensures<int>(r => r >= 0, "A total is not negative.");
        return price * quantity;
    }
}
```

Other ways: use a wider type (`long`), a [constrained type](guides/domain-types.md) that carries the bound, or `unchecked(...)` when wrapping is what you want. See [Integer overflow](guides/numbers.md#integer-overflow).

### `DivisionByZero`, `CollectionBounds`, `NonNullCheck`

The body does something that throws for some input: divides, indexes, reads `.First()`, or dereferences.

- Add a `Spec.Requires` (`count > 0`, `index < items.Count`, `!items.IsEmpty`, `order is not null`), or
- check in the body with an `if` and return a `Result<T, TError>`.

### `Precondition`

A call does not meet the callee's `Spec.Requires`. The second code excerpt in the message shows the callee's precondition. Either guard the call with an `if`, or add a matching `Spec.Requires` to your own method so that *your* callers must meet it.

### `Postcondition`

Check, in this order:

1. Is the counterexample a real case the body gets wrong? Fix the body.
2. Is it an input that should never happen? Add a `Spec.Requires`.
3. Does the body call another method? The prover knows only what that method's `Spec.Ensures` says, not what its body does. Strengthen the callee's postcondition.
4. Is there a loop? After a loop, the prover knows only the loop invariant and that the loop condition is false. See below.

### `LoopInvariantEntry`, `LoopInvariantStep`

The prover does not run the loop. It forgets everything the loop changes and keeps only the invariant. So an invariant must say everything later steps need, including bounds on the loop variable.

```csharp
[Verifiable]
public static class Sums
{
    public static int SumTo(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small inputs.");
        Spec.Ensures<int>(r => r >= 0, "The sum is not negative.");

        var total = 0;
        for (var i = 0; i < n; i++)
        {
            Spec.LoopInvariant(total >= 0, "The running sum is not negative.");   // too weak
            Spec.Decreases(n - i);
            total += i;
        }

        return total;
    }
}
```

This fails three ways: the step is not proved (`i` could be negative for all the prover knows), and both `n - i` and `total += i` could overflow. The fix is to state the bounds of `i` and `total`:

```csharp
[Verifiable]
public static class Sums
{
    public static int SumTo(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small inputs.");
        Spec.Ensures<int>(r => r >= 0, "The sum is not negative.");

        var total = 0;
        for (var i = 0; i < n; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= n, "The index stays in range.");
            Spec.LoopInvariant(total >= 0 && total <= i * 1000, "The running sum is bounded by the items seen.");
            Spec.Decreases(n - i);
            total += i;
        }

        return total;
    }
}
```

More in [Loops and recursion](guides/loops-and-recursion.md#writing-a-good-invariant).

### `TypeInvariant`

A value built here may break its type's rule: `Quantity.From(x)` with an `x` that is not proved valid, or a `new Order(...)` whose `[Invariant]` does not follow from what is known. Check first (`TryFrom`, an `if`), or require the fact.

### `SwitchExpressionException`

A `switch` expression may match no arm. For an enum, the prover assumes any integer value can arrive unless you turn on [closed enums](reference/language.md#enums). Add a `_ =>` arm, or set `<VerifiableClosedEnums>true</VerifiableClosedEnums>`.

### A quantifier over objects fails with "Quantified lambda safety condition"

An item of a collection of a reference type may be `null`. A lambda that reads a property of the item is then not safe:

```csharp
public sealed record Line(int Quantity);

[Verifiable]
public static class Carts
{
    public static int Count(ImmutableList<Line> lines)
    {
        Spec.Requires(lines.All(l => l.Quantity > 0), "Every line has a quantity.");
        Spec.Ensures<int>(r => r >= 0, "A count is not negative.");
        return lines.Count;
    }
}
```

Say the item is not null, or make the item a `readonly record struct`:

```csharp
public sealed record Line(int Quantity);

[Verifiable]
public static class Carts
{
    public static int Count(ImmutableList<Line> lines)
    {
        Spec.Requires(lines.All(l => l is not null && l.Quantity > 0), "Every line is present and has a quantity.");
        Spec.Ensures<int>(r => r >= 0, "A count is not negative.");
        return lines.Count;
    }
}
```

### A total (`Spec.Sum`) is not proved

Totals are proved by a fixed set of rules, not by search. A counterexample for a `Spec.Sum` claim often shows values that no real sequence could have. That means the rule you need is not one the prover applies by itself. See [What proves and what does not](guides/totals-and-lemmas.md#what-proves-and-what-does-not), and state the missing step as a [lemma](guides/totals-and-lemmas.md#lemmas).

## The solver cannot decide (`VER103`)

Z3 used up its budget without an answer. The contract may well be true. It is not proved, so the build fails.

The message names the method, the obligation kind, the contract and its line. Work on that one obligation:

| Cause | What helps |
| --- | --- |
| A product of two variables (`a * b`), or division or `%` by a variable | Bound both sides tightly. Move the arithmetic into a small helper with its own `Spec.Ensures`, so the hard fact is proved once and reused. |
| A long method with many branches | Split it into helpers with contracts. Each call is then one fact, not a body to re-examine. |
| A loop | Add the invariant the step needs. A weak invariant makes the solver search. |
| A quantifier (`Spec.ForAll`, `All`, `Any`) the solver must find a witness for | State the instance you need as a separate fact, or use a [lemma](guides/totals-and-lemmas.md#lemmas). |
| `decimal` arithmetic that rounds (`*`, `/`, `decimal.Round`) in a money formula | Bound every input on both sides with `Spec.Requires` or the type's `IsValid`, say how many places amounts have (`decimal.Round(x, 2) == x`), round intermediate amounts with `decimal.Round(..., 2)`, or move a step into a helper with its own `Spec.Ensures`. The message's fix hint says so when the query goes through such a rounding. See [Formulas over money](guides/numbers.md#formulas-over-money). |
| `double` or `float` arithmetic on values that are not constants | Floating point is exact IEEE and expensive to reason about. Use `decimal` or integers for money and counts. See [Floating point](guides/numbers.md#floating-point). |
| Regular expressions, string parsing | Keep patterns simple. See [Strings](guides/strings.md#regular-expressions). |
| The proof is simply big | Raise the budget for that project: `<VerifiableZ3Rlimit>`. See [Solver budget](reference/msbuild.md#solver-budget). |

A message "Z3 ran out of its N MB memory budget" means the query needed more memory than `<VerifiableZ3MemoryMB>` allows (1024 by default). It usually comes from a very long string or array in a counterexample. Bound the length with `Spec.Requires`, or raise the cap. See [Memory budget](reference/msbuild.md#memory-budget).

To see where the work goes: `verifiable-query check --project App.csproj --target Type.Method --profile`.

Raise the budget last. A proof near the limit tends to fall over again after the next change.

## Code is refused (`VER101`, `VER006`)

The prover models a defined subset of C# and .NET. Anything else is refused, never guessed at.

| Message says | Do this |
| --- | --- |
| A framework member is not modelled (`VER006`) | Look it up in [Framework members](framework-members.md). If it is not listed, use a listed one, or move the call to the shell and pass the result in. |
| A call to your own unverified method (`VER006`) | Mark the callee `[Verifiable]`, or `[PureAxiom]` if you choose to trust it. |
| A call into another assembly is refused (`VER006`) | The message gives the reason. See [Cross-assembly contracts](guides/cross-assembly.md#contracts-that-cannot-be-exported). |
| A loop or recursion has no `Spec.Decreases` (`VER101`) | Add a termination measure. A code fix inserts an obvious one (`n - i` for `for (...; i < n; i++)`, the shrinking argument of a recursive call), or a `TODO_MEASURE` placeholder that stops the build until you fill it in. Then check that it is not negative and goes down. See [Loops and recursion](guides/loops-and-recursion.md). |
| A `Spec.Requires` is not at the top of the method (`VER101`) | Move it into the [leading contract block](guides/contracts.md#where-contracts-go). |
| Equality, `with` or deconstruction on a type of another assembly (`VER101`) | See [Equality, `with` and deconstruction across assemblies](guides/cross-assembly.md#equality-with-and-deconstruction-across-assemblies). |
| Something about a type parameter `T` (`VER101`) | See [Generics](guides/generics.md). |
| A language feature (`VER101`) | See the [language reference](reference/language.md). Often a small rewrite helps: a `static` method for a local function, a `switch` for a delegate, reading properties for a `Deconstruct`. |

If one helper cannot be verified and does not need to be, mark it `[Unverifiable]`. Verified code then cannot call it.

## Contradictory premises (`VER105`, `VER106`)

**`VER105`**: the assumptions of a method (or the rules of a type) can never all be true. Any contract would be "proved" there, so the tool rejects it.

```csharp
[Verifiable]
public static class Limits
{
    public static int Pick(int x)
    {
        Spec.Requires(x > 10, "Large inputs.");
        Spec.Requires(x < 5, "Small inputs.");      // no x is both
        Spec.Ensures<int>(r => r == 0, "Anything at all.");
        return x;
    }
}
```

The message lists the rules that clash. Common causes:

- two `Spec.Requires` that exclude each other;
- a `Spec.Requires` that the parameter's own type already rules out (`quantity < 0` for a `Quantity` that is always positive);
- an `IsValid` or `[Invariant]` no value can meet (`value > 10 && value < 5`);
- a callee whose `Spec.Ensures` or `[PureAxiom]` promises something impossible at this call.

**`VER106`**: the prover could not tell whether the assumptions can hold, so the proofs may be empty and the build fails. Simplify the contracts the method relies on, or split it.

## Z3 is not found (`VER104`)

Nothing was proved, so the build stops.

- Reference `Verifiable.NET`. It brings Z3 for six platforms.
- Or run `verifiable-query tools install`, or set `VERIFIABLE_Z3_PATH`.
- `verifiable-query tools status` shows what is installed and where it was found.

See [Getting Z3 onto the machine](guides/ci.md#getting-z3-onto-the-machine).

## A suppression is reported (`VER107`)

Something lowers a Verifiable error: a `<NoWarn>`, a `#pragma warning disable`, a `[SuppressMessage]`, an `.editorconfig` severity, or `<VerifiableScope>`. The message names the setting.

- Remove the setting.
- To leave code out of verification on purpose, use `[Unverifiable]`.
- If the project must weaken a check for a while, set `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>`. The reports stay, as warnings.

A common surprise: a repository-wide `.editorconfig` line such as `dotnet_analyzer_diagnostic.severity = warning` lowers every analyzer, the proof checks included.

## The build is slow

- Proof answers are cached. The second build of unchanged code is fast. Check that the cache is in use: `verifiable-query check --project App.csproj --stats` shows cache hits and solver runs.
- While working on one method, check just that: `verifiable-query check --target Type.Method`.
- In the IDE, set `<VerifiableIdeLiveProving>cache-only</VerifiableIdeLiveProving>` so typing never starts Z3. See [The IDE](guides/ci.md#the-ide).
- In CI, restore the proof cache between runs. See [Sharing the cache between CI runners](guides/ci.md#sharing-the-cache-between-ci-runners).
- Find the expensive proofs with `--profile`, and split those methods.
- Leave the one-answer check (`VerifiableRequireOneAnswer`) off in everyday builds.

## It passes locally and fails in CI

| Symptom | Likely cause |
| --- | --- |
| `VER104` in CI only | Z3 is not on the runner. Reference `Verifiable.NET` or install Z3 in the job. |
| `VER103` in CI only | A wall-clock timeout (`VerifiableZ3TimeoutMs` or `--timeout`) on a slower machine. Use the default work limit, or `VerifiableZ3Rlimit`. See [Solver budget](reference/msbuild.md#solver-budget). |
| `VER107` in CI only | The CI build passes a `-nowarn` or `-p:NoWarn=...`, or uses a different `.editorconfig`. |
| Different results between two Z3 versions | Pin Z3. `verifiable-query tools install` installs the pinned build. |

## Asking for help

When you report a problem, include:

- the output of `verifiable-query check --project ... --target Type.Method` for the failing method;
- the method with its contracts, and the types it uses;
- `verifiable-query --version` and `verifiable-query tools status`.

If the tool **proved** something false, that is a soundness bug and the most serious kind. Please report it with the smallest example you can make.
