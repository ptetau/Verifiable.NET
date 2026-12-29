# Boundaries: inbound ports, runtime checks and effects

A proof covers verified callers only. The outer shell (controllers, repositories, message handlers) is not verified, so it can still hand in bad data. This page shows how to guard that edge.

- [Validate at the door: `[InboundPort]`](#validate-at-the-door-inboundport)
- [Runtime boundary checks](#runtime-boundary-checks)
- [Enforce the boundary: `VER008`](#enforce-the-boundary-ver008)
- [Effects for the outer shell: `[Effects]`](#effects-for-the-outer-shell-effects)
- [Testing the shell against the model](#testing-the-shell-against-the-model)

## Validate at the door: `[InboundPort]`

Raw HTTP and JSON data uses primitives. Put `[InboundPort]` on an entry method and the generator writes a gate that takes the primitives, validates them and calls your method:

```csharp
[TypeAlias<int>("Quantities are 1 to 100.")]
public readonly partial record struct Quantity
{
    public static bool IsValid(int value) => value >= 1 && value <= 100;
}

[Verifiable]
public static class OrderEngine
{
    [InboundPort]
    public static int Reserve(Quantity quantity, int stock)
    {
        Spec.Requires(stock >= quantity, "You cannot reserve more than the stock.");
        Spec.Requires(stock <= 1_000_000, "Stock is bounded.");
        Spec.Ensures<int>(r => r >= 0, "Stock never goes negative.");
        return stock - quantity;
    }
}

// The unverified shell calls the generated port with raw values.
public static class Shell
{
    public static string Handle(int rawQuantity, int rawStock)
    {
        MarshalResult<int> result = OrderEnginePort.Reserve(rawQuantity, rawStock);
        if (!result.IsValid)
        {
            return string.Join("; ", result.Violations.Select(v => v.Field + ": " + v.Message));
        }
        return "Remaining: " + result.Value.ToString(CultureInfo.InvariantCulture);
    }
}
```

The generated port (`<Type>Port.<Method>`) checks, in order:

1. every `[TypeAlias<T>]` / `[Refined<T>]` rule, with your description as the message;
2. every `[Invariant("...")]` on input records, including nested ones;
3. every `Spec.Requires(..., "...")` in the method's [leading contract block](contracts.md#where-contracts-go).

It returns `MarshalResult<T>`: `IsValid`, `Value`, and `Violations` (each a `ContractViolation` with `Field`, `Predicate` and `Message`).

For a record parameter such as `TodoBoard`, the generator also writes a wire DTO (`RawTodoBoard`) and a gate (`TodoBoardGate.TryMarshal(raw, fieldName)`), which you can use on their own, for example when loading rows from a database.

### Nullability

- Non-nullable reference fields and required collections reject an explicit `null` with a `ContractViolation`, even when the `Raw*` DTO property defaults to `= new()`.
- Nullable composites (`Note?`) and nullable collections allow `null`, and are validated recursively when present.
- `[NonDefault] ImmutableArray<T>` parameters and properties reject an explicit `null`.

### Supported wire types

| Kind | Types |
| --- | --- |
| Primitives and known framework types | The numeric types, `Half`, `Int128`, `UInt128`, enums, `Guid`, the date and time types. |
| Constrained types | `[TypeAlias<T>]`, `[Refined<T>]`. |
| Nullables | Nullable references and `Nullable<T>`. |
| Collections | `ImmutableArray<T>`, `ImmutableList<T>`, `IImmutableList<T>`, `IReadOnlyList<T>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableDictionary<K, V>`, `ImmutableSortedDictionary<K, V>`, `ImmutableStack<T>` (top-first order), `ImmutableQueue<T>`. |
| Memory | `ReadOnlyMemory<char>` (bound as `string?`) and `ReadOnlyMemory<T>` (`List<RawT>?`). |
| Unions | Closed abstract record unions: an `abstract record` with a private constructor and sealed derived cases, marshaled as `Kind` plus the case payload. |
| Results | `Result<T, TError>` with any types of this table inside, marshaled as [`RawResult`](#result-parameters). |
| Records, classes and structs | A type of your own whose public constructor and own public settable properties hold all of it. |
| .NET values, by their parts | `Index` (`Value`, `IsFromEnd`), `Range` (`Start`, `End`), `Rune` (`Value`), `Complex` (`Real`, `Imaginary`), `Vector2` (`X`, `Y`), `Point` (`X`, `Y`), `Size` (`Width`, `Height`), `KeyValuePair<K, V>` (`Key`, `Value`), `Tuple<...>` of up to seven items (`Item1`, ...). A part the type refuses, such as a negative `Index`, is a violation. |

`[Ghost]` fields and properties are left out of the generated raw DTOs.

A parameter a port cannot carry, such as an array, a `List<T>`, `object`, an interface or another .NET type, is [`VER210`](../reference/diagnostics.md#ver210), which says what to write instead. It does not see every way input can be lost: read the limits below.

A port builds a fresh object through your public constructor and public setters. Private state is not input: a lock, a cache, a lazy value or any other private field starts anew, as your constructor and initializers make it.

The raw form has a member for each parameter of the public constructor with the most parameters, and for each public `set` or `init` property the type itself declares. A public member with a name in the raw form is fine. A public auto-property (`{ get; }`, `{ get; private set; }`, `{ get; private init; }`) or public field of the type itself without one is `VER210`, unless what it stores is given a value made from a parameter of that constructor, by an initializer or by the constructor or one it calls with `this(...)` (`Key = id`, `Twice { get; } = N * 2`). A constant, such as `At = DateTime.UnixEpoch`, is not made from one.

**Limits.** A port does not report these, and the value is lost:

- **A getter that hands out a private field.** No getter body is looked at. In `private readonly List<int> _items = new(); public IReadOnlyList<int> Items => _items;`, `Items` has no place in the raw form and arrives empty. Take the items in the constructor, or make `Items` an auto-property with `{ get; init; }`.
- **An inherited property** that no constructor parameter of the type names is not in the raw form, and is not reported: a value sent for it is dropped, and it holds what the base constructor and initializers give it. Take it in the constructor.
- **An explicit interface auto-property** (`int I.X { get; set; }`) is not public, so it is neither in the raw form nor reported.
- A type of a referenced assembly or project has no bodies to read: an auto-property there that has no public setter and no constructor parameter of its name is refused, but a private field is not seen at all. Declare such a type in the project of the port.
- A public `set` or `init` property that the same class's constructor also fills from a parameter of another name stays in the raw form, and its default overwrites the constructor's value when it is left out.

A .NET value such as `Index` gets its raw class in the .NET namespace (`System.RawIndex`). Two assemblies that each have such a port, one referencing the other, give the warning `CS0436`, and a third that names the class gets `CS0433`.

### Result parameters

A `Result<T, TError>` arrives as `RawResult<RawT, RawError>`, with `IsSuccess`, `Value` and `Error`. For a method `Ship(Result<Quantity, string> order)`:

```json
{ "IsSuccess": true, "Value": 3 }
{ "IsSuccess": false, "Error": "Out of stock." }
```

The side that is present is checked like any other value. The other side must be absent, and is not asked for. Each of these is a `ContractViolation`, never a silent choice:

| Raw form | Field |
| --- | --- |
| No result at all, for a parameter that is not `Result<...>?` | `order` |
| No `IsSuccess` | `order.IsSuccess` |
| `IsSuccess` true without a `Value`, unless `T` is nullable | `order.Value` |
| `IsSuccess` false without an `Error`, unless `TError` is nullable | `order.Error` |
| `IsSuccess` true with an `Error`, or false with a `Value` | The side that must be absent |

So a port never builds `default(Result<T, TError>)`, which is a failure without an error, where the error is required.

`RawResult` is a plain class, so `System.Text.Json` reads it by reflection, or with a source-generated context when the payloads are types you can name in it. The context cannot name a generated `Raw*` DTO of its own project, because one source generator does not see another's types.

### HTTP error responses

`MarshalResult<T>` has two helpers for RFC 7807 ProblemDetails:

| Helper | Returns |
| --- | --- |
| `result.ToValidationErrors()` | A dictionary of field name to messages. |
| `result.ToValidationProblem(title, type, detail, instance)` | A `ValidationProblemPayload` with HTTP status `400` and deduplicated field errors. Root violations use the field name `"$"`. |

Both serialize directly in ASP.NET Core and Minimal API endpoints.

## Runtime boundary checks

A caller that is not verified (a controller, another assembly, a test, reflection) can pass input a precondition rules out. The verified method then runs on an assumption that is false.

```xml
<PropertyGroup>
  <VerifiableRuntimeBoundaryChecks>true</VerifiableRuntimeBoundaryChecks>
</PropertyGroup>
```

With this property (the build defines `VERIFIABLE_RUNTIME_CHECKS`), every fact of the cage entry contract a proof assumes where a proved member starts is checked there at run time:

- each `Spec.Requires` and `Spec.RequiresWhen` becomes a check at the start of its method;
- every other fact the proof assumes of the receiver and the parameters, and of every part of them (fields, elements, keys and values, the payload of a `Nullable<T>`, tuple elements, the case of a [closed family of records](../reference/language.md#closed-families-of-records), at any depth), is checked by the member's **entry guard**: that a non-nullable reference is not `null`, that a closed enum holds a declared member, that a `[NonDefault]` array (or any `ImmutableArray` with `VerifiableNonDefaultImmutableArrays`) is not `default`, that a `TypeAlias` or `Refined` value meets `IsValid` (a `default` one included), and that an `[Invariant]` type holds its invariants. A `sealed` class that ends its constructors with `VerifiableEntry.Built(this)` and can only exist through them is not asked again for what that check read: its rules, and of each part one level down. The parts below are still walked. A value that reflection made or changed is not caught there;
- a call that breaks one throws `PreconditionViolationException`, an `ArgumentException` that names the value (`order.Lines[i]`), the fact and the member.

The entry guard is generated. A proved member calls its own as its first statement, before its contracts, and its type (and every type it is nested in) is `partial`:

```csharp
[Verifiable]
public sealed partial record Account
{
    public Account(decimal balance)
    {
        Balance = balance;
        VerifiableEntry.Built(this);
    }

    public decimal Balance { get; }

    [Invariant("Balance cannot be negative.")]
    public bool NonNegative => Balance >= 0m;

    public Account Withdraw(Money amount)
    {
        VerifiableEntry.Withdraw(this, amount);
        Spec.Requires(amount.Value <= Balance, "Cannot overdraw.");
        return new Account(Balance - amount.Value);
    }
}
```

The generator writes a private nested `VerifiableEntry` class with one guard per such member, named after it (`Constructor` for a constructor), taking the receiver (for an instance member that is not a constructor) and the parameters (but `out` ones). With the property on, `VER009` reports a proved member that assumes a fact and does not start with its guard, and its message gives the call to add. An expression-bodied member needs a block body. A guard checks a value it reaches twice, or through a cycle, once, and the guards of the `[Invariant]` members it evaluates reuse what it has already checked. A rule that hands its own value, or a value that reaches it, to a guarded member fails the check, since that member would run on facts not checked yet; a rule (`IsValid`, an `[Invariant]` member) that throws counts as broken. A guard runs no code of yours but proved rules: it reads fields rather than a getter with a body, and enumerates only collections whose enumeration runs no code of the program (spans, `ArraySegment<T>`, `List<T>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `Dictionary<TKey, TValue>`, arrays and the immutable collections). With the property on, `VER009` reports a part it could only check by running other code: the items of an interface such as `IReadOnlyList<T>`, of a wrapper such as `ReadOnlyCollection<T>`, or of a `ReadOnlyMemory<T>`, an `[Invariant]` member that is not proved, that a derived type may override, or that the value's type overrides or hides, and a type alias whose `IsValid` is not proved. It walks the whole value each time the member is called, so this is a mode for testing and for boundaries that need it, not free.

With the property on, `VER009` also reports code that would run before the guard, or a guard that would not run where the member is called: a `base(...)` or `this(...)` argument that computes with the constructor's parameters (pass them as they are), and an iterator (its body runs at the first `MoveNext`; return an `ImmutableArray<T>` instead).

Verified callers are proved to meet every fact, so only code that is not verified can trip a check. The prover takes a member's leading guard call for a check that changes nothing, and refuses a guard call anywhere else. In every build `VER009` checks that a leading `VerifiableEntry` call is the generated guard of its own member, given its receiver and parameters as they are; that no guard is called anywhere else; that no file has `#define` or `#undef VERIFIABLE_RUNTIME_CHECKS` (the compiler drops the calls by the symbol where they are written, so a file could switch off the checks the build promises); and that each guard file is exactly what the generator writes for the code that is proved.

Off (the default), the guards and the `Spec.Requires` calls carry `[Conditional("VERIFIABLE_RUNTIME_CHECKS")]`, so the compiler removes every call. The guard file is the same text either way and its body compiles to nothing, so the checks cost nothing.

**What it does not check:**

- members the compiler declares (a record's `Equals`, a default constructor), and members the Verifiable generators write (`MapTo`, `[Dated]` dispatchers), which cannot start with a guard;
- a primary constructor: it has no body, so one whose member initializers or base-constructor arguments rely on a fact is `VER009` (write an explicit constructor);
- a value whose type the guard cannot name or whose field it cannot read, and a primary-constructor parameter a class keeps: `VER009` names them;
- an `[Invariant]` type is checked where it is built by its own [construction check](domain-types.md#construction-check), in every build, not by the guard. A `default` of a ruled struct skips that check and is caught only where it reaches a proved member.

## Enforce the boundary: `VER008`

`VER008` is opt-in:

```xml
<PropertyGroup>
  <VerifiableEnforceInboundBoundary>true</VerifiableEnforceInboundBoundary>
</PropertyGroup>
```

A project with `.cshtml` files (Razor Pages, MVC) cannot turn this on yet: it does not build, because the properties Razor writes into each page and view are [`VER008`](../reference/diagnostics.md#ver008) and cannot be edited.

The prover assumes a fixed set of facts when a proved method starts: the cage entry contract. They are its `Spec.Requires`, non-null references, values that follow their `TypeAlias` or `Refined` rules, `[Invariant]` types that hold their invariant, closed enums that hold a declared member (with `VerifiableClosedEnums`), and `ImmutableArray` values that are not `default` (with `VerifiableNonDefaultImmutableArrays`). `VER008` checks that every caller that is not proved keeps that contract. Candidate, `[PureAxiom]` and `[Ghost]` code counts as not proved.

It is then reported when unverified shell code:

- calls an `[InboundPort]` method directly;
- calls a member guarded by `Spec.Requires` directly, including generated members such as `ReadUnchecked`;
- passes a value into a proved member that may break an entry fact, such as `null`, an enum value with no declared member, a `default` `ImmutableArray`, or a type alias or struct whose `default` breaks its rules and that was not just made by its constructor;
- constructs or mutates an `[Invariant]` type outside the generated `*Gate` / `*Port` wrappers;
- turns a proved member into a delegate or method group;
- makes a `default` value, or an array of `default` values, of a type whose `default` breaks its rules;
- declares a field or auto-property of such a type that is not set on every path.

Every way of reaching a proved member counts: calls, constructors, `with`, property and indexer access, user operators and conversions, and calls the compiler inserts (`foreach`, `using`, deconstruction, patterns, interpolation).

Fix: route the call through `<Type>Port.<Method>` or validate with `<Type>Gate.TryMarshal(...)`. A code fix ("Route call through `<Type>Port.<Method>`") rewrites direct `[InboundPort]` calls.

## Effects for the outer shell: `[Effects]`

Verified code cannot do I/O. It can return a description of the I/O for the shell to carry out. Declare the effects once:

```csharp
[Effects]
public partial interface IBookingEffects
{
    void SendConfirmation(string email, int bookingId);
    void ChargeCard(int bookingId, decimal amount);
}

[Verifiable]
public static class Booking
{
    public static ImmutableList<BookingEffect> Confirm(string email, int bookingId, decimal price)
    {
        Spec.Requires(email is not null, "An email is present.");
        Spec.Ensures<ImmutableList<BookingEffect>>(r => r.Count == 2, "A confirmation sends a mail and charges the card.");

        return ImmutableList.Create<BookingEffect>(
            BookingEffects.SendConfirmation(email, bookingId),
            BookingEffects.ChargeCard(bookingId, price));
    }
}

// The unverified shell implements the interface and runs the effects.
public sealed class Shell : IBookingEffects
{
    public void SendConfirmation(string email, int bookingId) { /* send the mail */ }
    public void ChargeCard(int bookingId, decimal amount) { /* call the payment provider */ }

    public void Run(ImmutableList<BookingEffect> effects) => this.HandleAll(effects);
}
```

For an interface `IBookingEffects` the generator writes:

| Generated | Purpose |
| --- | --- |
| `BookingEffect` | A closed union with one sealed record per effect, such as `BookingEffect.ChargeCard(BookingId, Amount)`. |
| `BookingEffects.ChargeCard(...)` | Factories for verified code. Use them rather than `new`: the prover does not model constructors of derived records. |
| `HandleAsync` / `HandleAllAsync` (returning `ValueTask`) | Extension methods on the interface, for the shell. |
| `Handle` / `HandleAll` | The synchronous forms, generated only when every effect is `void` without a `CancellationToken`. |

Rules:

- Pure code returns effects as values, for example `ImmutableList<BookingEffect>`.
- The shell implements the interface. A missing handler, including for a newly added effect, is a compile error (`CS0535`).
- An effect must return `void`, `Task` or `ValueTask`, be a non-generic instance method without `ref` / `out`, and have a distinct name. The interface must be a non-nested partial interface. Otherwise `VER208`.
- An effect may have at most one optional trailing `CancellationToken`. It is stripped from the union record and the factory, so verified code never sees it.
- An effect may not have a default body or be `static` (`VER208`). A default body would let old shells compile, and the effect would silently do nothing.
- **The union is closed.** Only its generated cases override its abstract member `OnlyTheGeneratedCasesMayDeriveFromThisUnion`, so another record deriving from it is a compile error (`CS0534`). Another assembly cannot override that member at all. A type in the same project that overrides it anyway is `VER209`, and the union's copy constructor throws for any type but the generated cases. `with` on a case works as usual.

## Testing the shell against the model

Repository code is not proved. It is trusted because tests run random command sequences against both the pure model and the database. `Verifiable.Testing.DomainModel<TDb, TState>` does this for any domain. See [the agent guide](../agents.md#model-versus-database-tests-domainmodel).
