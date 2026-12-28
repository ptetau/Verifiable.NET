# Contracts

A contract says what a method needs and what it promises. Z3 proves the promise for every input that meets the need. This page covers `Spec.Requires`, `Spec.Ensures` and the helpers used inside them.

- [The basics](#the-basics)
- [Where contracts go](#where-contracts-go)
- [Forms of a postcondition](#forms-of-a-postcondition)
- [Conditional contracts](#conditional-contracts)
- [Quantifiers](#quantifiers)
- [Helpers inside contracts](#helpers-inside-contracts)
- [Nullable values](#nullable-values)
- [What is checked without a contract](#what-is-checked-without-a-contract)
- [Calling another verified method](#calling-another-verified-method)
- [Where type rules are assumed and checked](#where-type-rules-are-assumed-and-checked)
- [Constructors](#constructors)
- [Contract quality hints](#contract-quality-hints)

## The basics

```csharp
[Verifiable]
public static class Pricing
{
    public static int Total(int unitPrice, int quantity)
    {
        Spec.Requires(unitPrice >= 0 && unitPrice <= 10_000, "Prices are small and never negative.");
        Spec.Requires(quantity >= 1 && quantity <= 1_000, "An order line has 1 to 1000 units.");
        Spec.Ensures<int>(result => result >= unitPrice, "A line costs at least one unit.");

        return unitPrice * quantity;
    }
}
```

| Call | Meaning |
| --- | --- |
| `Spec.Requires(condition, because)` | A precondition. Assumed inside the method, proved at every verified call. |
| `Spec.Ensures<T>(result => condition, because)` | A postcondition on the return value. Proved at every `return`, assumed by callers. |
| `Spec.Ensures(condition, because)` | A postcondition without a lambda. Use `Spec.Result<T>()` for the return value. |
| `Spec.RequiresWhen(when, requirement, because)` | A precondition that applies only when `when` holds. |
| `Spec.EnsuresWhen<T>(when, result => condition, because)` | A postcondition that applies only when `when` holds. |
| `Spec.EnsuresWhen(when, condition, because)` | The same without a lambda. |
| `Spec.Implies(a, b)` | `!a \|\| b`, for use inside a condition. |
| `Spec.ForAll(from, to, i => condition)` | True when the condition holds for every `int` `i` with `from <= i < to`. |
| `Spec.Exists(from, to, i => condition)` | True when it holds for at least one such `i`. |
| `Spec.Sum(from, to, k => term)` | The sum of `term` over `from <= k < to`. See [Totals and lemmas](totals-and-lemmas.md). |
| `Spec.LoopInvariant`, `Spec.Decreases` | See [Loops and recursion](loops-and-recursion.md). |
| `Spec.Hole<T>(clause)` | A body that is not written yet. See [Spec traceability](spec-traceability.md#holes-bodies-not-written-yet). |

Every contract call takes an optional `because` string and an optional `clause` ID. The `because` text is shown in failure messages. A contract without one gets the hint `VER302`.

**Contracts cost nothing at run time.** `Spec.Requires`, `Spec.RequiresWhen`, `Spec.Ensures`, `Spec.EnsuresWhen`, `Spec.LoopInvariant` and `Spec.Decreases` carry `[Conditional("VERIFIABLE_SPEC")]`. Nothing defines that symbol, so the compiler removes the calls and their arguments from the compiled IL.

The helpers that return a value (`Spec.Implies`, `Spec.ForAll`, `Spec.Exists`, `Spec.Sum`, `Spec.Result<T>()`) are ordinary methods. Inside a contract they are removed with it. Called from ordinary code they run. `Spec.Hole` always throws.

To keep preconditions as run-time checks for unverified callers, see [Runtime boundary checks](inbound-ports.md#runtime-boundary-checks). With them on, a proved member starts with its generated entry guard, `VerifiableEntry.Member(this, a, b);`, which checks the other facts its proof assumes where it starts. The guard call comes before the leading contract block and is not part of it: the `Spec.*` calls after it still count as the member's contracts.

## Where contracts go

Put contracts in the method's **leading contract block**: the top-level statements before the first statement that is not a `Spec.*` call.

- `Spec.Requires`, `Spec.Ensures` and their `When` forms may come in any order inside the block.
- The same rule holds for constructors and property accessors.
- An expression-bodied member whose whole body is one `Spec.*` call also counts.

A `Spec.Requires` or `Spec.RequiresWhen` anywhere else is a `VER101` error. "Anywhere else" means inside an `if`, `else`, loop or nested block, after an ordinary statement, or inside a lambda or local function. Such a call is not assumed when the method is proved and not required of callers, so it cannot hide a bug on another path.

```csharp
[Verifiable]
public static class Misplaced
{
    public static int Half(int x, bool strict)
    {
        if (strict)
        {
            Spec.Requires(x >= 0, "Not a precondition here: VER101.");
        }
        return x / 2;
    }
}
```

For a rule that applies only in some cases, use `Spec.RequiresWhen` at the top, or have callers test the condition with an `if`.

The prover, the `[InboundPort]` run-time gate and the cross-assembly contract export all use this rule.

**Contracts change nothing (#266).** An argument of any `Spec.*` call (`Requires`, `RequiresWhen`, `Ensures`, `EnsuresWhen`, `LoopInvariant`, `Decreases`, `Implies`, `ForAll`, `Sum` and the others) that changes state is `VER101`: an assignment of any form (`x = 1`, `x += 1`, `x ??= 1`, a deconstruction), `++` or `--`, an `out var` declaration, a `ref` or `out` argument, or a call of a `void`, `[Unverifiable]` or `[Effects]` method. Initializing a new value (`new R { X = 1 }`, `r with { X = 1 }`) is fine. A contract is a fact the prover reads, not code it runs, and the compiler removes `Requires`, `Ensures`, `LoopInvariant` and `Decreases` with their arguments unless `VERIFIABLE_RUNTIME_CHECKS` is defined: `Spec.Requires((x = 1) == 1, ...)` leaves `x` as the caller passed it.

## Forms of a postcondition

Use the lambda form when you can:

```csharp
[Verifiable]
public static class Clamp
{
    public static int ToPercent(int value)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "A percentage is 0 to 100.");
        return value < 0 ? 0 : value > 100 ? 100 : value;
    }
}
```

Use `Spec.Result<T>()` when a lambda cannot capture what you need. Two common cases:

- **A struct instance method.** A lambda cannot capture `this` in a struct.
- **A `ReadOnlySpan<T>` parameter.** A ref struct cannot be captured by a lambda.

```csharp
[Verifiable]
public readonly record struct Pair(int Left, int Right)
{
    public bool AnyNonZero()
    {
        Spec.Ensures(Spec.Result<bool>() == (Left != 0 || Right != 0), "True when either side is set.");
        return Left != 0 || Right != 0;
    }
}
```

A `void` method's `Spec.Ensures(condition)` is checked where the method ends.

**Iterators take preconditions only.** A method with `yield return` or `yield break` may have `Spec.Requires`, and its body is checked (division, overflow, callee preconditions). A `Spec.Ensures` or `Spec.EnsuresWhen` on it is `VER101`: it would be about the sequence the iterator yields, which the prover does not build. Return an `ImmutableArray<T>` built in the method instead.

## Conditional contracts

```csharp
[Verifiable]
public static class Shipping
{
    public static int Fee(int weightKg, bool express)
    {
        Spec.Requires(weightKg >= 0 && weightKg <= 1000, "Parcels weigh at most a tonne.");
        Spec.RequiresWhen(express, weightKg <= 30, "Express parcels weigh at most 30 kg.");
        Spec.EnsuresWhen<int>(express, r => r >= 20, "Express costs at least 20.");
        Spec.Ensures<int>(r => Spec.Implies(!express, r <= 1005), "Standard parcels cost at most 1005.");

        return express ? 20 + weightKg : 5 + weightKg;
    }
}
```

`a && b` only evaluates `b` when `a` holds, in contracts as in code. So `x != 0 && 10 / x > 1` is safe.

## Quantifiers

`Spec.ForAll` and `Spec.Exists` take an `int` range and a single-expression lambda:

```csharp
[Verifiable]
public static class Sorted
{
    public static bool IsAscending(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length >= 1, "The array is initialized and not empty.");
        Spec.Ensures<bool>(
            r => r == Spec.ForAll(0, xs.Length - 1, i => xs[i] <= xs[i + 1]),
            "True exactly when each item is no larger than the next.");

        var i = 0;
        while (i < xs.Length - 1)
        {
            Spec.LoopInvariant(i >= 0 && i <= xs.Length - 1 && Spec.ForAll(0, i, k => xs[k] <= xs[k + 1]),
                "Every pair before i is in order.");
            Spec.Decreases(xs.Length - i, "i goes up.");

            if (xs[i] > xs[i + 1]) return false;
            i++;
        }
        return true;
    }
}
```

Rules for the lambda of `Spec.ForAll`, `Spec.Exists`, `Spec.Sum` and LINQ queries:

- It is a single expression that only reads. A lambda that assigns or increments a variable (`k => last = k`) is `VER101`, because the prover reads the lambda as one formula and would lose the write.
- The variable is an `int` in `[from, to)`. Arithmetic in the body is checked for overflow like any other.
- Some members are not supported inside a quantified lambda and are `VER101` there. Compute them in a local first. The guides list them: [strings](strings.md), [numbers](numbers.md#the-math-library), [collections](collections.md).

For order-preserving facts across `RemoveAt` and `Insert` on `ImmutableArray<T>` and `ImmutableList<T>`, state the relation with `Spec.ForAll` over the indexes.

## Helpers inside contracts

A pure helper in the same compilation can describe its result with its body. Callers then need no field-by-field postcondition on it:

```csharp
public record OrderDto(int Id, int Extras);
public readonly record struct OrderState(int Id, int Extras);

[Verifiable]
public static class Orders
{
    static OrderState Project(OrderDto dto, bool includeExtras = true) =>
        new(dto.Id, includeExtras ? dto.Extras : 0);

    public static OrderState Adapt(OrderDto dto)
    {
        Spec.Ensures<OrderState>(s => s.Extras == dto.Extras, "Extras are carried over.");
        return Project(dto);
    }
}
```

`Adapt` calls `Project` with the default `includeExtras: true`. The default is not a precondition on `Project`: other callers may pass `false`.

| Rule | Detail |
| --- | --- |
| What is expanded | A supported, statically resolved helper with an expression body, or a single `return` after leading `Spec.Requires` / `Spec.Ensures` statements. |
| Longer bodies | Used through their contract only. |
| Recursive helpers | Not expanded. Use a contract, or a [lemma](totals-and-lemmas.md#lemmas). |
| Preconditions | A call inside a contract must still meet the helper's preconditions. |
| Generic helpers | Expanded for the type arguments of the call. See [Generics](generics.md). |
| Virtual members | A call through an unsealed virtual member, or a read of an unsealed virtual property, is refused. See [virtual members](../reference/language.md#virtual-and-interface-members). |
| Specification-only helpers | Mark them `[Ghost]`. A `[Ghost]` function that returns a value may be called only inside a contract. A `[Ghost]` `static void` method is a [lemma](totals-and-lemmas.md#lemmas). |
| Cost | Each argument of an expanded helper is named once, so nested helpers such as `H2(a, b) => H1(H1(b, a), H1(a, b))` grow linearly, not exponentially. |

### Methods with a longer body

A contract can also name a checked method that cannot be expanded, such as one with a loop:

```csharp
public static decimal Fee(ImmutableList<Line> lines)
{
    Spec.Ensures<decimal>(r => r == (Total(lines) > 10m ? 5m : 0m), "Five when the total is over ten.");
    return Total(lines) > 10m ? 5m : 0m;
}
```

The prover takes `Total(lines)` in the contract as the same value that a call `Total(lines)` in the code gives. That is all it knows from the contract alone. To use what `Total` itself promises, call it in the code with the same arguments, as `Fee` does.

This is safe only when the method gives the same result each time for values the prover takes as equal. So:

- The method is `[Verifiable]`, in the same project, not generic and not virtual.
- Its result is a whole number, `decimal`, `bool`, `char`, `enum`, `DateOnly` or `string`.
- What it reads is made of those, `ImmutableArray<T>`, `ImmutableList<T>`, and sealed records or structs whose fields never change.
- Neither it nor a method it calls uses a floating-point number, a static field, `ToString()`, or `==` on two lists or records.

Anything else is refused (`VER101`), and the message says why.

A helper in another assembly is expanded only when that assembly exported its body. See [Cross-assembly contracts](cross-assembly.md).

## Nullable values

Nullable expressions work in code and in contracts with their C# meaning:

- For `decimal? value`, `value >= 10m` is false when `value` is null.
- `value ?? 0m` is zero when `value` is null.
- `x.Value` and `(int)x` on a nullable need `x.HasValue` proved.
- `Nullable<T>.GetValueOrDefault()` is the value, or the type's zero for null.

```csharp
[Verifiable]
public static class Discounts
{
    public static decimal Apply(decimal price, decimal? discount)
    {
        Spec.Requires(price >= 0m && price <= 1_000_000m, "Prices are bounded.");
        Spec.Requires(discount is null || (discount >= 0m && discount <= price), "A discount never exceeds the price.");
        Spec.Ensures<decimal>(r => r >= 0m && r <= price, "The result stays between zero and the price.");

        return price - (discount ?? 0m);
    }
}
```

See also [null and dereferences](../reference/language.md#null-and-dereferences).

## What is checked without a contract

The prover checks every operation that can throw. You do not write a contract to ask for these. Each failure is a `VER102` with a counterexample.

| Obligation | Asked when |
| --- | --- |
| `Overflow` | Integer or `decimal` arithmetic could leave its type. See [Numbers](numbers.md). |
| `DivisionByZero` | A divisor of `/` or `%` could be zero. |
| `CollectionBounds` | An index, a range or a count could be outside the collection. |
| `NonNullCheck` | A string, a nullable or a class value could be null where it is dereferenced. |
| `SwitchExpressionException` | A `switch` expression could miss a case. |
| `Precondition` | A call might not meet the callee's `Spec.Requires`. |
| `Postcondition` (non-null return) | A method whose return type, or an `out` or `ref` parameter, is a non-nullable reference type could leave it null (#250). Callers, here and in other assemblies, rely on the declared type. For an array, an interface or a type parameter `T` it is asked where the code can give null: a `!`, a `null` or `default` value, a value C# warns may be null, or a value from code where annotations are off (so `T Get<T>() => default!` is refused: return `T?`). |
| `Precondition` (non-null argument or member) | A value handed to a non-nullable reference type could be null (#268): an argument for such a parameter (any call, constructor, `: this(...)`, indexer, extension `this`, framework member), a value stored in such a field or property (initializer, `with`), or an element of such a collection or tuple. The receiving code is proved as if it is not null. For an array, an interface or a type parameter it is asked where the code can give null, as for a return, also through a variable that a silenced null (`x!` on a value that may be null) was stored in; for a record, a class or an immutable collection it is asked always, and the solver follows the code. A lambda's result is handed to the delegate's return type (`Select(x => x!)`), and a cast through `object` has its parts checked. A value whose type differs only in nested annotations (`Box<Square?>` passed as `Box<Square>`) has each part checked. |
| `TypeInvariant` | A value handed on might not meet its type's rules. |
| Framework exceptions | A modelled framework member could throw, for example `Substring` with a bad range. [Framework members](../framework-members.md) lists what each member asks. |

The same checks apply inside contracts. A contract is ordinary C# that is evaluated at run time when run-time checks are on, so a division inside a `Spec.Ensures`, a callee's `Spec.Requires` at a call, or a loop invariant has the same divisor check as code.

```csharp
[Verifiable]
public static class Average
{
    public static int Of(int total, int count)
    {
        Spec.Requires(total >= 0 && count >= 0, "Totals and counts are never negative.");
        return total / count;   // VER102 DivisionByZero: count = 0
    }
}
```

**Methods with no contract.**

- A method the prover translated completely, with nothing to prove, is passed over in silence.
- A method the prover could not translate gets `VER101`, always an error (#250): callers, here or in another assembly, are proved as if the call returns normally with a value of its declared type, which a method nobody checked has not earned. That holds even if nothing seems to call it, since the compiler adds calls the source never names (an interpolated string handler's `AppendFormatted`, for example). Without contracts it is reported as `METHOD NOT CHECKED`. Rewrite it with supported code, or mark it `[Unverifiable]` if it needs no proof.
- A loop or recursion without `Spec.Decreases`, and a `switch` expression that may miss a case, are errors even in a method without contracts, because callers are proved as if the call returns.

## Calling another verified method

At a call, the prover:

1. proves the callee's preconditions (`VER102` `Precondition` otherwise);
2. assumes the callee's postconditions about the result;
3. checks the arguments and the receiver against their types' rules.

```csharp
[Verifiable]
public static class Fees
{
    public static int Percent(int amount, int rate)
    {
        Spec.Requires(amount >= 0 && amount <= 1_000_000, "Amounts are bounded.");
        Spec.Requires(rate >= 0 && rate <= 100, "A rate is a percentage.");
        Spec.Ensures<int>(r => r >= 0 && r <= amount, "A fee never exceeds the amount.");
        return amount * rate / 100;
    }

    public static int Net(int amount)
    {
        Spec.Requires(amount >= 0 && amount <= 1_000_000, "Amounts are bounded.");
        Spec.Ensures<int>(r => r >= 0, "The net amount is never negative.");
        return amount - Percent(amount, 3);
    }
}
```

`Net` does not look inside `Percent`. It uses the contract: the fee is at most `amount`, so the difference is not negative.

The same holds for a read of an indexer, which calls its getter with the arguments (see [indexers](../reference/language.md#indexers)), and for an `in` argument, which the callee reads as a value.

A call to code that is not verified is refused (`VER006`). See [Scope and adoption](scope-and-adoption.md).

## Where type rules are assumed and checked

A value's **type rules** are: a `[TypeAlias<T>]`'s `IsValid`, its `[Invariant]` members, a closed enum's members, and the rules of the types of its fields.

| Where | What happens |
| --- | --- |
| A value enters a method: a parameter, `this` in an instance method, a call's result, an element or field read from one of those | Its type rules are **assumed**. |
| A value is handed on: a call's argument, a call's receiver, a return value | Its type rules are **checked**. |
| `new PosInt(x)` of a type alias | Checked at the `new`, because the generated constructor throws for an invalid `x`. |
| Values inside values: a nullable's payload, the elements of a sequence, the values of a dictionary, a successful `Result`'s `Value` (nothing is assumed of its `Error`), the fields of a record, struct or tuple (generic or not, such as `Box<PosInt>` or `(PosInt, int)`), a plain public field | The same rules are assumed and checked, to eight parts down from the value that comes in. Deeper parts are not assumed to keep them. |

Details and limits:

- **A receiver is checked.** `(a with { Balance = -100 }).ReadBalance()` must meet `Account`'s invariant, because `ReadBalance` assumes it of `this`.
- **Unverified code is not proved.** A type with a rule runs it in its [construction check](domain-types.md#construction-check), so an invalid `new` in unverified code throws. A `default` of a ruled struct or of a type alias skips the check, as does reflection. An [`[InboundPort]` gate](inbound-ports.md) returns violations instead of throwing.
- **Generic results.** The result of a generic method is not assumed to keep the rules of its type argument. The method was checked against `T`, which has none, and `default(T)` or `new T()` may have made the value. So `MakeDefault<PosInt>().Value > 0` is not proved, and a `T` that is a closed enum is not assumed to be a declared member. The method's postconditions still hold. This applies only where a value of `T` can be stored: a generic type none of whose stored fields depends on a type parameter (the unit of a `Quantity<TUnit>(decimal Value)`) keeps all its rules.
- **`Length` of a `[TypeAlias<string>]`.** Reading it needs the `Value` proved non-null, like a string's `Length`. This matters when `IsValid` lets null in.
- **Elements of collections.** An element read from a sequence or dictionary (`xs[i]`, `d[k]`, `foreach`) keeps its type's rules only when the collection came in from outside (a parameter, `this`, a call's result, a field or element of one of those). A collection built in the method holds whatever was put in it, which the prover sees. So `ImmutableList<Account>.Empty.Add(new Account(x))[0].Balance >= 0` is not proved, while the same read from a list of accounts that came in is.
- **Values a loop carries round.** A local or parameter assigned in a loop body is assumed at the head of the loop to keep its type's rules. So it is checked on entry and after every pass, like an invariant: `a = new Account(x)` in a loop body needs `x >= 0`.
- **Static fields.** The value of a `static readonly` field or a static auto-property is known only to have its type, not its type's `IsValid` or `[Invariant]` rules. See [static initializers](../reference/language.md#static-initializers).

## Constructors

A constructor takes contracts like a method.

```csharp
[Verifiable]
public sealed record Meter
{
    public int Reading { get; }

    public Meter(int reading)
    {
        Spec.Requires(reading >= 0, "A meter never reads below zero.");
        Spec.Ensures(Reading == reading, "The reading is stored as given.");
        Reading = reading;
    }
}

[Verifiable]
public static class Meters
{
    public static int FirstReading()
    {
        Spec.Ensures<int>(r => r == 7, "The reading comes straight from the constructor.");
        return new Meter(7).Reading;
    }
}
```

The full rules for base calls, initializers and what is known after `new` are in the [language reference](../reference/language.md#constructors).

## Contract quality hints

Two hints help keep contracts readable. Both are `Info` by default and you may set their severity in `.editorconfig`.

| Rule | Reported when | Fix |
| --- | --- | --- |
| `VER301` | A `Spec.Requires` / `Spec.Ensures` has more than 3 top-level `&&` clauses, or uses nested ternaries. The limit is `VerifiableMaxSpecClauses` or `verifiable.max_spec_clauses`. | Split it into several calls. A code fix does this. Separate clauses fail separately and say which part broke. |
| `VER302` | A `Spec.Requires` / `Spec.Ensures` in `[Verifiable]` code has no `because` text, or a blank one. | Add the reason in plain English. |
