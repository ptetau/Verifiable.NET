# Domain types

Primitive types let bad data travel. An `int` can be `0` or `-5`. A `string` can be blank. This page shows how to make invalid values unrepresentable, and how to state rules that span several fields.

- [Constrained types: `[TypeAlias<T>]`](#constrained-types-typealiast)
- [Multi-field rules: `[Invariant]`](#multi-field-rules-invariant)
- [Migrating a positional record](#migrating-a-positional-record)
- [Records in verified code](#records-in-verified-code)
- [Errors as values: `Result<T, TError>`](#errors-as-values-resultt-terror)
- [Projections: `[MapTo]`](#projections-mapto)
- [Arrays that are never default: `[NonDefault]`](#arrays-that-are-never-default-nondefault)

## Constrained types: `[TypeAlias<T>]`

Declare a `readonly partial record struct`, give it one `IsValid` rule, and say why the rule exists:

```csharp
[TypeAlias<int>("Todo IDs start at 1 so zero never stands for a missing record.")]
public readonly partial record struct TodoId
{
    public static bool IsValid(int value) => value >= 1;
}

[TypeAlias<string>("Titles have 1 to 200 characters so blank items never enter the board.")]
public readonly partial record struct TodoTitle
{
    public static bool IsValid(string value) => value is { Length: >= 1 and <= 200 };
}

[Verifiable]
public static class Todos
{
    public static int NextRaw(TodoId id)
    {
        Spec.Requires(id < 1_000_000, "IDs stay small.");
        Spec.Ensures<int>(r => r >= 2, "The next ID is at least 2, because every ID is at least 1.");
        return id + 1;
    }
}
```

`NextRaw` has no `Spec.Requires(id >= 1)`. The type carries the rule, and the prover assumes it of every `TodoId` that comes in.

`[Refined<T>("...")]` is the same attribute under another name. Both generate identical code. `[TypeAlias<T>]` is recommended for clarity.

### What the generator writes

| Generated member | What it does |
| --- | --- |
| Primary constructor `(TUnderlying Value)` | Checks `IsValid` and throws `ArgumentOutOfRangeException` for an invalid value, like `From`. |
| `Value` | Has a private `init`. `with { Value = ... }` can be written only inside the type. Elsewhere use `From`. |
| `From(value)` | Checked construction. For the prover it has `Spec.Requires(IsValid(value), description)`. At run time it throws `ArgumentOutOfRangeException` with your description. |
| `TryFrom(value, out result)` and `TryFrom(value)` | Safe construction. The second returns `MarshalResult<T>`. |
| `TryMarshal(value, fieldName = "value")` | Returns `MarshalResult<T>` with the field name in the violation. The `[InboundPort]` gates use it. |
| Implicit conversion to `TUnderlying` | `int raw = todoId;` works, so existing arithmetic and formatting stay simple. |
| `IComparable<T>` and `<`, `<=`, `>`, `>=` | For numeric underlying types. |
| `.Length` | For `string`. |
| `ToString()`, and `ToString(format)` and `ToString(format, provider)` for numbers and `Guid` | Formats `Value`. Verified code may call `ToString()` only where the underlying type's own is total and culture-free: `string`, `bool`, `char`, `Guid` and `TimeSpan`. A number's or a date's formats by the current culture, and a format string or provider can make it throw, so those are `VER006`/`VER101` (#343): format `Value` instead, as a direct call is checked. |
| `<Name>JsonConverter` | A validating `System.Text.Json` converter. It handles JSON values and dictionary keys, and throws `JsonException` with your description for invalid wire data. |
| `UpperBoundExclusive` and `ReadUnchecked<T>(ReadOnlySpan<T>)` | Only for `int` types whose rule is a bound `0 <= value < N`. |

Things to know:

- **Do not write `Value`.** Only the type itself can, and `IsValid` does not see it: every such write is [`VER008`](../reference/diagnostics.md#ver008), in any code (a warning in `[VerifiableCandidate]` code).
- **Only `default` skips `IsValid`.** `default(TodoId)` and `new TodoId()` make a value that was never checked. In `[Verifiable]` code every `default` of one, or of a struct that holds one, is [`VER008`](../reference/diagnostics.md#ver008), also where `IsValid` admits the value. A `default` made inside a generic body is not `VER008`; the prover does not believe that such a value keeps the rule.
- **The generated members are not analysed.** `From`, the conversion and comparison operators and `ReadUnchecked` are `[PureAxiom]`, so verified code uses them through their contracts. The generator is trusted to write code that meets them. See [The Trusted Core](../trusted-core.md#what-is-still-trusted-not-proved).
- **Declaration errors.** A type that is not a `readonly partial record struct` is `VER201`. A missing or wrong `public static bool IsValid(T value)` is `VER202` (with a "Did you mean ...?" suggestion for a typo).
- **Impossible rules.** A type whose rules admit no value is `VER105`, even when no method uses it.
- **Equality is the underlying value's.** The generator writes no `Equals` or `GetHashCode`: the compiler's record-struct members compare and hash `Value`, and the prover models them so. That includes `==` and `!=`, which call `Equals`: over `double` or `float`, `a == a` is true for NaN and `0.0` equals `-0.0` (`EqualityComparer<double>.Default`), unlike `a.Value == a.Value` (#348). A type that declares its own `Equals`, `GetHashCode` or `IEquatable<T>` implementation is `VER101` wherever it is compared or used as a hashed key.

## Multi-field rules: `[Invariant]`

Each field can look valid on its own while together they break a rule. Put `[Invariant("why")]` on a parameterless `bool` method or computed property of an immutable record or struct:

```csharp
[Verifiable]
public readonly partial record struct Ledger
{
    [JsonConstructor]
    public Ledger(int totalDebits, int totalCredits)
    {
        TotalDebits = totalDebits;
        TotalCredits = totalCredits;
        VerifiableEntry.Built(this);
    }

    public int TotalDebits { get; }
    public int TotalCredits { get; }

    [Invariant("Across the ledger, total debits always equal total credits.")]
    public bool IsBalanced() => TotalDebits == TotalCredits;
}

[Verifiable]
public static class LedgerEngine
{
    public static Ledger Post(Ledger ledger, int amount)
    {
        Spec.Requires(amount > 0 && amount <= 1_000_000, "Postings are positive and bounded.");
        Spec.Requires(ledger.TotalDebits >= 0 && ledger.TotalDebits <= 1_000_000_000, "The ledger has room.");

        return new Ledger(ledger.TotalDebits + amount, ledger.TotalCredits + amount);
    }
}
```

<a id="construction-check"></a>**The form of a type with a rule.** Write an explicit constructor that ends with `VerifiableEntry.Built(this);`, get-only properties, and `partial`. The generator writes `Built`: it checks the parts and the rules each time a value is built, in every build, also when code that is not verified builds it, and throws an `ArgumentOutOfRangeException` when one fails. So no property the rule reads can be set afterwards, and `with` cannot change one: build a new value (`new Ledger(ledger.TotalDebits, 0)`), or add a method such as `WithTotalCredits`. The [`VER010`](../reference/diagnostics.md#ver010) quick fix writes this from a positional record. `[JsonConstructor]` makes System.Text.Json read a struct through the constructor.

`Post` has no `Spec.Ensures`. The invariant is checked at the `return` anyway, because the returned value is a `Ledger`. Change one `+ amount` to `+ 1` and the build fails with a `VER102` `TypeInvariant`.

Where invariants apply:

- The prover **assumes** them of every value that enters a method and **checks** them of every value handed on. See [where type rules are assumed and checked](contracts.md#where-type-rules-are-assumed-and-checked).
- The generated `[InboundPort]` gates check them at run time on incoming payloads. See [Inbound ports](inbound-ports.md).
- Code that is not `[Verifiable]` is not proved, but the [construction check](#construction-check) still runs: an invalid `new` throws. `default` of a ruled struct, reflection and similar [routes](../trusted-core.md#ways-to-make-a-ruled-value-that-are-not-checked) skip it.

## Migrating a positional record

A positional record with a proved rule no longer builds. This one is `VER010`, because unproved code can make or change an `Account` without running the rule:

```csharp
using Verifiable.Contracts;

[Verifiable]
public sealed partial record Account(int Id, decimal Balance, string? Note = null)
{
    [Invariant("No overdraft.")]
    public bool NotOverdrawn => Balance >= 0m;
}

[Verifiable]
public static class Accounts
{
    public static Account Empty(Account account) => account with { Balance = 0m };
}
```

The checked form writes the constructor out:

```csharp
using Verifiable.Contracts;

[Verifiable]
public sealed partial record Account
{
    public Account(int id, decimal balance)
    {
        Spec.Requires(balance >= 0m, "No overdraft.");
        Id = id;
        Balance = balance;
        VerifiableEntry.Built(this);
    }

    public int Id { get; }
    public decimal Balance { get; }        // the rule reads it: get-only
    public string? Note { get; init; }     // no rule reads it: still `init`

    [Invariant("No overdraft.")]
    public bool NotOverdrawn => Balance >= 0m;

    public Account WithBalance(decimal balance)
    {
        Spec.Requires(balance >= 0m, "No overdraft.");
        return new Account(Id, balance) { Note = Note };
    }
}

[Verifiable]
public static class Accounts
{
    public static Account Empty(Account account) => account.WithBalance(0m);

    public static Account Tag(Account account) => account with { Note = "vip" };
}
```

1. Make the type `partial`, and `sealed` (a class) or `readonly` (a struct).
2. Make each property the rule reads get-only, directly or through a helper.
3. Write the constructor and end it with `VerifiableEntry.Built(this);`. For a struct, mark a `public` constructor `[JsonConstructor]` where System.Text.Json is referenced.
4. Replace each `with` and object initializer on a get-only property. They no longer compile (`CS0200`). Call the constructor (`new Account(account.Id, 0m) { Note = account.Note }`) or add a method such as `WithBalance`. To change several members, pass them all in one call. `with` still works on an `init` property that no rule reads.

What changes besides the syntax:

- **Proved code** must show that each `new` meets the rule, or it is `VER102`. A method that takes the new value as a parameter, such as `WithBalance`, needs a `Spec.Requires`.
- **Unproved code** that builds an invalid value gets an `ArgumentOutOfRangeException` at the `new`.
- **Severity settings.** If the project set `VER010` to `none`, remove the setting: it is now `VER107`.

`verifiable-query fix --project App.csproj --rule VER010 --apply` (or the quick fix in the IDE) does the first three steps, except that it does not add `readonly` to a struct (add it yourself, or the build still fails). It also rewrites each `with` on the type as a constructor call. It makes every positional property get-only, `Note` included, and writes no `Spec.Requires`. It is not offered where the rewrite might change what the code does: see [`VER010`](../reference/diagnostics.md#ver010).

## Records in verified code

Verified code works on immutable values.

| Use | Avoid | Why |
| --- | --- | --- |
| `readonly record struct`, or a `sealed record` | A class that is not a record, a struct that is not `readonly` | `VER001`. Mutable state lets other code change what a proof relied on. |
| `init`-only or get-only properties | Settable properties, mutable fields | `VER001`. |
| `sealed` on record classes | Unsealed record classes | `==` and `with` on an unsealed record class are `VER101`. A derived record may add fields or change the copy. |
| A sealed derived record passed as its base record (`Twice(square)` for `Twice(Shape s)`) | `(Square)shape`, `shape is Square` | The callee's contract is proved for the base fields the derived record holds. Casting back down and type tests need the runtime type, which the model does not hold: `VER101`. See [base classes](../reference/language.md#a-derived-class-used-as-its-base-class). |
| Distinct member names across a record hierarchy | A member hidden with `new`, or a private field named like one of the base | Modelled as C# runs it: each is its own field, and a base method reads the base's. Deconstruction that reads a computed member, and a constructor parameter that names a shared name, are `VER101`. See [members of the same name](../reference/language.md#members-of-the-same-name). |
| `with` expressions for changes | Mutation | See [`with` on records](../reference/language.md#with-on-records). |
| The compiler's `Equals` all the way up a record hierarchy | A base record with its own `Equals(B?)` or `EqualityContract` | A derived record's `Equals` calls the base's for the base fields: `==` and `Equals` on the derived record are `VER101`. See [equality](../reference/language.md#records). |
| Auto-properties (`{ get; init; }`) for stored state | Partial properties, a hand-written accessor over the `field` keyword, `[Ghost]` properties on a compared record | A partial property is computed, whatever its defining part looks like: assigning it is `VER101`. Equality on a type whose storage the model does not hold is `VER101`. See [partial members](../reference/language.md#what-is-known-after-new). |
| The compiler's `GetHashCode` and `Equals` | Your own `GetHashCode` on a dictionary or set key, verified or not; an explicit `IEquatable<T>.Equals` | A hashed collection finds keys by hash code first, and a hash of the fields may tell apart equal values (`0.0` and `-0.0`): such a key is `VER101`. The default comparer runs an explicit `IEquatable<T>.Equals`: equality on its type is `VER101`. |

More detail on [equality](../reference/language.md#equality), [`with`](../reference/language.md#with-on-records), [constructors](../reference/language.md#constructors) and [null](../reference/language.md#null-and-dereferences) is in the language reference.

## Errors as values: `Result<T, TError>`

Verified code cannot `throw` (`VER005`). Return a `Result<T, TError>` instead:

```csharp
public enum WithdrawError { Insufficient }

[Verifiable]
public static class Wallet
{
    public static Result<int, WithdrawError> Withdraw(int balance, int amount)
    {
        Spec.Requires(balance >= 0 && amount > 0, "Balances are not negative and withdrawals are positive.");
        Spec.Ensures<Result<int, WithdrawError>>(
            r => r.IsSuccess == (amount <= balance),
            "A withdrawal succeeds exactly when the balance covers it.");
        Spec.Ensures<Result<int, WithdrawError>>(
            r => !r.IsSuccess || r.Value == balance - amount,
            "On success the new balance is the old one less the amount.");

        return amount <= balance
            ? Result<int, WithdrawError>.Ok(balance - amount)
            : Result<int, WithdrawError>.Fail(WithdrawError.Insufficient);
    }
}
```

`Result<T, TError>` has `IsSuccess`, `Value`, `Error`, `Ok(value)` and `Fail(error)`. `MarshalResult<T>` is the result type of the boundary gates: `IsValid`, `Value` and `Violations`.

## Projections: `[MapTo]`

A pure single-expression helper that builds one record from another needs no contract. The prover expands it. Both forms work: positional constructors (`new State(dto.A, dto.B)`) and object initializers (`new State { A = dto.A, B = dto.B }`).

`[MapTo]` removes the boilerplate for 1:1 projections:

| Form | Result |
| --- | --- |
| `[MapTo(typeof(OrderState))]` on a source type (optional `MethodName = "..."`) | A generated `[Verifiable]` extension method `dto.ToOrderState()`. |
| `[MapTo]` on a `static partial` mapper method, such as `public static partial OrderResponse ToResponse(OrderDto dto);` | A generated body. Use this form to map external types. |

A missing source member, or a type mismatch that has no implicit conversion, is `VER203`. `[MapTo]` does not validate. To turn raw primitives into `[TypeAlias<T>]` values, use [`[InboundPort]`](inbound-ports.md).

Reference-identity `==` / `Equals` on classes that are not records stays refused (`VER101`).

## Arrays that are never default: `[NonDefault]`

An `ImmutableArray<T>` can be `default`, which is not the same as empty: reading `Length` of a default array throws. The prover models `IsDefault` separately from `Empty`, so reads, `Add` / `SetItem` / `RemoveAt` / `Insert` and LINQ queries all need the array proved not default.

To avoid repeating `!arr.IsDefault`:

| Option | Effect |
| --- | --- |
| `[NonDefault]` on a parameter, field, property or return | The array is assumed initialized there. Call sites, constructors and returns are checked never to supply `default(ImmutableArray<T>)`. |
| `<VerifiableNonDefaultImmutableArrays>true</VerifiableNonDefaultImmutableArrays>` | The same for every `ImmutableArray<T>` in the project. |
| `verifiable.non_default_immutable_arrays = true` in `.editorconfig` | The same, set per file. |

```csharp
[Verifiable]
public static class Scores
{
    public static int Count([NonDefault] ImmutableArray<int> scores)
    {
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return scores.Length;
    }
}
```
