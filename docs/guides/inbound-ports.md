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
| Primitives and known framework types | The numeric types, `Half`, `Int128`, `UInt128`, `Index`, `Range`, enums, `Guid`, the date and time types. |
| Constrained types | `[TypeAlias<T>]`, `[Refined<T>]`. |
| Nullables | Nullable references and `Nullable<T>`. |
| Collections | `ImmutableArray<T>`, `ImmutableList<T>`, `IImmutableList<T>`, `IReadOnlyList<T>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableDictionary<K, V>`, `ImmutableSortedDictionary<K, V>`, `ImmutableStack<T>` (top-first order), `ImmutableQueue<T>`. |
| Memory | `ReadOnlyMemory<char>` (bound as `string?`) and `ReadOnlyMemory<T>` (`List<RawT>?`). |
| Unions | Closed abstract record unions: an `abstract record` with a private constructor and sealed derived cases, marshaled as `Kind` plus the case payload. |

`[Ghost]` fields and properties are left out of the generated raw DTOs.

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

With this property:

- each `Spec.Requires` and `Spec.RequiresWhen` becomes a run-time check at the start of its method (the build defines `VERIFIABLE_RUNTIME_CHECKS`);
- a call that breaks one throws `PreconditionViolationException`, an `ArgumentException` that names the `because` text and the clause;
- every method that states a precondition is checked, public or not, and nothing else.

Verified callers are proved to meet every precondition, so only code that is not verified can trip a check.

Off (the default), the compiler removes the calls. The output is the same bytes as before and the checks cost nothing.

**What it does not check:**

- the facts a method assumes without a `Spec.Requires`;
- that a non-nullable reference parameter is not `null`;
- that a `[NonDefault]` array is not `default`;
- that a record passed in, or built by `new` or `with` in code that is not verified, meets its `[Invariant]`.

A source generator cannot add code to a method body it did not write, or to the constructor and `with` of a record. To check one of these at run time, state it: `Spec.Requires(order is not null)`, `Spec.Requires(!items.IsDefault)`, `Spec.Requires(account.IsValid)`. Or build such values through an `[InboundPort]` gate.

## Enforce the boundary: `VER008`

`VER008` is opt-in:

```xml
<PropertyGroup>
  <VerifiableEnforceInboundBoundary>true</VerifiableEnforceInboundBoundary>
</PropertyGroup>
```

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
