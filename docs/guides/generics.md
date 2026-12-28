# Generics

Generic code is proved once, for every type argument. So a type parameter must say what it can be, and the prover refuses anything whose meaning depends on which type `T` turns out to be.

## A type says what it holds

In verified code, the type of a value names what the value is. These types do not, so a parameter, a result, a field, a property, a local, a type argument or a tuple element that has one is refused (`VER006`):

| Refused | Write instead |
| --- | --- |
| `object`, `dynamic`, `ValueType`, `Enum`, `Delegate` | The type itself. Where a value is one of several kinds, a [closed family of records](../reference/language.md#closed-families-of-records). |
| A `T` with no limit, or limited only by `class`, `struct`, `notnull`, `unmanaged`, `new()` or an interface that is not `[Verifiable]` | `where T : Money`, with `Money` a class, a record or a `[Verifiable]` interface. Or the type itself. |
| An interface that is not `[Verifiable]`, one of .NET's among them (`IComparable`, `IEnumerable<int>`) | Mark your own interface `[Verifiable]`: see [interfaces](#interfaces-whose-every-type-is-proved). For a sequence, `ImmutableList<T>` or `ImmutableArray<T>`. |

The reason is the same for all of them: the value could be of a type that nobody proved.

These are not refused:

- a list of interfaces on a type: `record struct Money(int Cents) : IComparable<Money>`;
- members the compiler or Verifiable writes, such as a record's `Equals(object?)`;
- an `object` that nobody wrote (`"#" + 5`), or that is the argument of a .NET method that takes one (`a.Equals((object)b)`);
- a lambda's parameter that LINQ gives an interface type (`GroupBy(...).Any(g => g.Count() > 1)`);
- `(Payment)(object)cash`, where `Payment` is a closed family and `cash` one of its cases;
- code that is not marked `[Verifiable]`. A generic record that only holds its values can stay unmarked, and verified code can use an `Interval<int>`.

## Interfaces whose every type is proved

Mark an interface `[Verifiable]`, and a value may have it as its type. Write a member's rules in its default body:

```csharp
[Verifiable]
public interface ITaxRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000_000, "A sale, not a refund.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Tax is never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record NoTax : ITaxRule;                // uses the default body

[Verifiable]
public sealed record Gst(int Percent) : ITaxRule
{
    [Invariant("A percentage.")]
    public bool IsPercent => Percent >= 0 && Percent <= 100;

    public long TaxOn(long net) => net / 100 * Percent; // proved to keep the rules of ITaxRule.TaxOn
}

[Verifiable]
public static class Sales
{
    public static long Gross(ITaxRule rule, long net)
    {
        Spec.Requires(net >= 0 && net <= 1_000_000, "A sale.");
        Spec.Ensures<long>(gross => gross >= net, "Tax is never negative.");
        return net + rule.TaxOn(net);                   // relies on the rules, whatever the type is
    }
}
```

- **Every class, record and struct that lists the interface is proved to keep its rules** and must be `[Verifiable]`. One that is not is a build error (`VER006`), in code that is not marked `[Verifiable]` too, and in every project that uses Verifiable.NET. A project that does not use it is outside the guarantee.
- An implementation takes on the rules of the interface's member. It may add `Spec.Ensures`, but not `Spec.Requires`, as a caller through the interface would not know of it (`VER101`). Its types, their `?` and its attributes must be the same as the interface's.
- A caller through the interface knows only what the interface's rules say, not which type it has.
- A property that only gives back what it stores (`int X { get; }`) can implement a getter that has no rule. If the getter has one, give the property a body, as nothing proves a stored property.
- For another project to implement a member, its rules must be readable there. A rule that uses something private is reported where it is written (`VER212`), and implementing the member in another project is then `VER006`.
- An interface may extend another. The one that extends a `[Verifiable]` interface must be `[Verifiable]` too.

These are refused:

| Code | Diagnostic |
| --- | --- |
| `[Verifiable]` on an interface that is generic, or has a setter, an indexer, an event, an `[Invariant]`, a generic method, a `ref`, `in` or `out` parameter, or a `static abstract` or `static virtual` member | `VER006` |
| Asking which type it has: `rule is Gst`, a `switch` over types, `(Gst)rule`. Use a [closed family of records](../reference/language.md#closed-families-of-records) where that matters. | `VER101` |
| `==` on two values of the interface, or on records that hold one. `rule == null` works. | `VER101` |
| A call through the interface that could come back to the method making it, such as a rule that holds another rule and asks it. Nothing says yet that it ends. | `VER101` |
| A member of the interface inside a contract | `VER101` |

## What works

A generic helper, or a member of a generic type, is expanded for the type arguments of the call:

```csharp
public record Unit(string Name);
public readonly record struct Interval<T>(T Low, T High);

[Verifiable]
public static class Intervals
{
    static Interval<T> Swap<T>(Interval<T> x) where T : Unit => new(x.High, x.Low);

    public static Interval<Unit> Flip(Interval<Unit> x)
    {
        Spec.Ensures<Interval<Unit>>(r => r.Low == x.High && r.High == x.Low, "The ends are swapped.");
        return Swap(x);
    }
}
```

- Each instantiation gets its own model. `Interval<int>` and `Interval<string>` are different datatypes.
- What the code does with a value of a type parameter stays what was proved for every type argument.
- Generic records, structs and tuples carry the type rules of their arguments: the fields of a `Box<PosInt>` or a `(PosInt, int)` are assumed and checked like any other value. See [where type rules are assumed](contracts.md#where-type-rules-are-assumed-and-checked).
- A block-bodied generic helper is used through its contract at a call, exactly as a non-generic one is. Only an expression body, or a single `return` after its `Spec.Requires`, is expanded.
- A generic `[Ghost]` lemma is proved once for every type argument and assumed at each call, for the call's type arguments. See [Lemmas](totals-and-lemmas.md#lemmas).

### Static interface members

A `static virtual` or `static abstract` member, operators and conversions included, is called through a type parameter (`T.Zero()`, `a + b`). Verified code cannot make that call (`VER101`, or `VER006` where the member is not marked): any type may supply its own version, which may throw or give another value. A contract or `[PureAxiom]` on the interface member does not change that.

Pass the value in, or call the member on a named checked type:

```csharp
using Verifiable.Contracts;

public interface ILimit<TSelf> where TSelf : ILimit<TSelf>
{
    static abstract int Limit();
}

[Verifiable]
public readonly record struct OrderLimit : ILimit<OrderLimit>
{
    public static int Limit()
    {
        Spec.Ensures<int>(limit => limit == 100, "An order holds at most 100.");
        return 100;
    }
}

[Verifiable]
public static class Orders
{
    // The limit is passed in: T.Limit() in Clamp<T> would be refused.
    public static int Clamp(int value, int limit)
    {
        Spec.Ensures<int>(result => result <= limit, "Never over the limit.");
        return value > limit ? limit : value;
    }

    public static int ClampOrder(int value)
    {
        Spec.Ensures<int>(result => result <= 100, "Never over the order limit.");
        return Clamp(value, OrderLimit.Limit());
    }
}
```

The interface's own static members that are not `virtual` or `abstract` are called by name (`IRules<T>.Default()`) and are not affected.

### `is null` on a value of a type parameter

`a is null`, `a is not null` and `a ?? b` on a value of `T` are modelled.

- Expanded at a call, they mean what they mean for the type argument: null exactly when the value given is.
- Proved for every `T`, the test is a fact nothing is known about, and nothing is assumed of `default(T)`.
- Other constant patterns on `T` (`a is 0`) are still `VER101`.

### Equality through `EqualityComparer<T>.Default` and `IEquatable<T>`

`EqualityComparer<T>.Default.Equals(a, b)`, and `a.Equals(b)` through `where T : Unit, IEquatable<T>`, run the `Equals` of the type argument:

```csharp
internal static bool Same<T>(T a, T b) where T : Unit => EqualityComparer<T>.Default.Equals(a, b);
```

- **Expanded at a call** with a type argument whose equality is modelled, it is that type's `Equals`: a sealed record is compared field by field, and null equals null. A `double`, `float` or `Half` field is compared with `Equals`, not `==`: NaN equals NaN and `-0.0` equals `0.0`. These facts were measured on .NET 8, 9, 10 and 11.
- **Proved for every `T`**, it is a relation nothing is known about, not even that `a` equals itself.
- **`IEquatable<T>.Equals` needs its receiver not null.** On a null string or record it throws `NullReferenceException`, so `a.Equals(b)` on `T` must show `a is not null` (`VER102` otherwise).
- **Every verified call is checked**, through any chain of generic helpers: a generic method that compares values of `T` may only be given a type argument whose equality is modelled, or a type parameter of its caller. A class compared by reference, an unsealed record (the value may be a derived record), a type with a hand-written `Equals`, or an `ImmutableArray` is `VER101` at the call.
- **A generic method other assemblies can call may not compare a `T`** (`VER101`): they may give it any type argument. Make it `internal` or `private` (without `[InternalsVisibleTo]`), or compare in non-generic code.

## What is refused

| Code | Diagnostic | Why |
| --- | --- | --- |
| A value whose type is `object`, an interface that is not `[Verifiable]` or a `T` with no named limit | `VER006` | See [a type says what it holds](#a-type-says-what-it-holds). |
| `==` or `Equals` on a record with a `T` field, while `T` is open | `VER101` | A `T` may be a class whose `Equals` is anything, even false for itself. Use `EqualityComparer<T>.Default` in an internal helper (above). |
| `EqualityComparer<T>.Default.Equals` or `IEquatable<T>.Equals` on `T` in a method other assemblies can call, or given a type argument whose equality is not modelled | `VER101` | See [equality](#equality-through-equalitycomparertdefault-and-iequatablet). |
| Any other `EqualityComparer<T>` than `Default` | `VER006` | It may be a custom comparer. |
| A constant pattern other than `null` on a value of a type parameter | `VER101` | Whether it matches depends on the type argument. |
| A `static virtual` or `static abstract` member through `T` | `VER101` / `VER006` | See [static interface members](#static-interface-members). |
| Generic math: `T.Zero`, `a + b` with `INumber<T>` | `VER006` | The operator is an interface call with no model. |
| A call through an unsealed virtual member on `T`, or a member of an interface that is not `[Verifiable]` | `VER101` | A type parameter is never an exact type, even with `where T : struct, IFoo`: any struct may implement `IFoo` its own way. |
| Collection items of a type parameter in `Contains`, `IndexOf`, `Remove` and similar | `VER101` | The same reason as equality. |

Otherwise compare in non-generic code, where the type is known.

## Results of generic methods

The result of a generic method is **not** assumed to keep the rules of its type argument.

- The method was checked against `T`, which has no rules, and `default(T)` or `new T()` may have made the value.
- So `MakeDefault<PosInt>().Value > 0` is not proved.
- The method's own postconditions still hold.

This applies only where a value of `T` can be stored. A generic type none of whose stored fields depends on a type parameter (the unit of a `Quantity<TUnit>(decimal Value)`) keeps all its rules, as the generic code was checked against them.

## Generics across assemblies

Operators, conversions, generic methods and the members, constructors and type rules of generic types are exported to other assemblies. The calling analyzer compiles each contract as a stub generic over the same type parameters (with their constraints) and expands it for the call's type arguments.

Type parameters are matched by position, not by name, so a member whose type parameter has the name of a containing type's (`Box<T>.Count<T>`, `Outer<T>.Inner<T>`), or a caller whose type parameters share or swap the library's names, is exported and expanded correctly.

See [Cross-assembly contracts](cross-assembly.md).

## `[EffectiveFrom]` and generics

Versions of a dated rule may not be generic (`VER207`). See [Rules that change over time](changing-rules.md).
