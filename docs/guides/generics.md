# Generics

Generic code is proved once, for every type argument. So the prover refuses anything whose meaning depends on which type `T` turns out to be.

## What works

A generic helper, or a member of a generic type, is expanded for the type arguments of the call:

```csharp
public readonly record struct Interval<T>(T Low, T High);

[Verifiable]
public static class Intervals
{
    static Interval<T> Swap<T>(Interval<T> x) => new(x.High, x.Low);

    public static Interval<int> Flip(Interval<int> x)
    {
        Spec.Ensures<Interval<int>>(r => r.Low == x.High && r.High == x.Low, "The ends are swapped.");
        return Swap(x);
    }
}
```

- Each instantiation gets its own model. `Interval<int>` and `Interval<string>` are different datatypes.
- What the code does with a value of a type parameter stays what was proved for every type argument.
- Generic records, structs and tuples carry the type rules of their arguments: the fields of a `Box<PosInt>` or a `(PosInt, int)` are assumed and checked like any other value. See [where type rules are assumed](contracts.md#where-type-rules-are-assumed-and-checked).

## What is refused

| Code | Diagnostic | Why |
| --- | --- | --- |
| Equality on a value of a type parameter: `==` or `Equals` on a record with a `T` field, `Contains` on an `ImmutableArray<T>` | `VER101` | A `T` may be a class whose `Equals` is anything, even false for itself. |
| `is null` on a value of a type parameter | `VER101` | Whether it matches depends on the type argument. |
| Generic math: `T.Zero`, `a + b` with `INumber<T>` | `VER006` | The operator is an interface call with no model. |
| A call through an unsealed virtual or interface member on `T` | `VER101` | A type parameter is never an exact type, even with `where T : struct, IFoo`: any struct may implement `IFoo` its own way. |
| Collection items of a type parameter in `Contains`, `IndexOf`, `Remove` and similar | `VER101` | The same reason as equality. |

Compare in non-generic code, where the type is known.

## Results of generic methods

The result of a generic method is **not** assumed to keep the rules of its type argument.

- The method was checked against `T`, which has no rules, and `default(T)` or `new T()` may have made the value.
- So `MakeDefault<PosInt>().Value > 0` is not proved.
- A `T` that is a closed enum is not assumed to be a declared member.
- The method's own postconditions still hold.

This applies only where a value of `T` can be stored. A generic type none of whose stored fields depends on a type parameter (the unit of a `Quantity<TUnit>(decimal Value)`) keeps all its rules, as the generic code was checked against them.

## Generics across assemblies

Operators, conversions, generic methods and the members, constructors and type rules of generic types are exported to other assemblies. The calling analyzer compiles each contract as a stub generic over the same type parameters (with their constraints) and expands it for the call's type arguments.

One limit: a member one of whose type parameters has the name of a containing type's type parameter is not exported.

See [Cross-assembly contracts](cross-assembly.md).

## `[EffectiveFrom]` and generics

Versions of a dated rule may not be generic (`VER207`). See [Rules that change over time](changing-rules.md).
