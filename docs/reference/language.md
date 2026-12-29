# How C# is modelled

This page says how the prover reads each C# construct: what it models exactly, what it treats as unknown, and what it refuses. Refusing is deliberate. The prover never guesses at code it cannot model soundly.

Two diagnostics do the refusing:

| Diagnostic | Who reports it | Meaning |
| --- | --- | --- |
| `VER006` | The gatekeeper | The code calls or uses something that is not verified or not modelled. |
| `VER101` | The prover | The code or contract cannot be turned into a formula. |

Contents:

- [Constructors](#constructors)
- [Static initializers](#static-initializers)
- [Defaults](#defaults)
- [Null and dereferences](#null-and-dereferences)
- [Equality](#equality)
- [`with` on records](#with-on-records)
- [Virtual and interface members](#virtual-and-interface-members)
- [Members of the same name](#members-of-the-same-name)
- [A derived class used as its base class](#a-derived-class-used-as-its-base-class)
- [Closed families of records](#closed-families-of-records)
- [Patterns and deconstruction](#patterns-and-deconstruction)
- [Extension blocks](#extension-blocks)
- [`using` and `Dispose`](#using-and-dispose)
- [Writes through references and inside expressions](#writes-through-references-and-inside-expressions)
- [Named arguments](#named-arguments)
- [Indexers](#indexers)
- [Enums](#enums)
- [Framework constructors and members](#framework-constructors-and-members)
- [Nullable warnings the prover removes](#nullable-warnings-the-prover-removes)

For numbers, strings, collections and dates see the [guides](../README.md#guides).

## Constructors

### What a constructor runs is checked

- A `: base(...)` or `: this(...)` call, and a primary constructor's base call (`record D(int N) : Base(N)`), are calls. Their arguments must meet the called constructor's preconditions. The premises are the constructor's own `Spec.Requires` and its parameters' types.
- Instance field and property initializers are checked the same way, in the primary constructor when there is one (they may read its parameters).
- Inside a constructor, the object being built is **not** assumed to keep its type's `[Invariant]` or `IsValid` rules. They are checked where the object is made.
- The fields a base or chained constructor stored are not known in the body, unless that constructor's `Spec.Ensures` says what they hold. Write a check on the parameters instead (`Spec.Requires(x > 0, ...)` rather than relying on `X` after `: base(x)`), or put a postcondition on the called constructor.

### A constructor's postconditions are proved

- `Spec.Ensures(X == x, ...)` and `Spec.EnsuresWhen(guard, ...)` in a constructor are about the object it built. They must hold wherever the body ends (its closing brace or a `return;`), with `this` as the constructor left it and the parameters as they came in.
- `Spec.Ensures<T>(r => ...)` works when `T` is the type being built (`r` is the new object). Any other `T` is `VER101`.
- A field is known after the body only when the body stores it. A field set by a field initializer, by a base or chained constructor without a matching postcondition, inside a loop, through a `ref`/`out` argument, or through a property with an accessor body is not known. A postcondition about it fails.
- Once proved, the postconditions hold at `new T(...)` and after `: this(...)` or `: base(...)`.
  - They do not hold with an object initializer, which changes the object afterwards.
  - A base constructor's postcondition that reads a virtual member is not assumed after `: base(...)`, as the derived type may override the member.
- They are exported to other assemblies like a method's. One that cannot be exported is reported with `VER212` and dropped.

### What is known after `new`

| Constructor | What the prover knows |
| --- | --- |
| A positional record | Each argument is stored in the property named like its parameter. |
| A derived positional record | The same, when its base call passes parameters straight through to the base parameters of the same name (`record Leaf(int A, int B) : Base(A)`). The same when it gives no arguments (`record Leaf(int A) : Base`) and the base has no constructor body and no initializers. Any other base call (`: Base(B)`, `: Base(5)`) is `VER101`. |
| A constructor with a body (class, struct or record) | Followed only when its body is plain `Member = expression` assignments from its parameters, after its `Spec` contracts. |
| A primary constructor of a class or struct | Each parameter a member reads is stored. A class whose primary constructor calls a base constructor (`class D(int x) : B(x + 1)`) is `VER101`: the base constructor stores state of its own, which is not followed. |

A constructor with a body is refused with `VER101` when:

- it branches;
- it calls `: this(...)` or `: base(...)`;
- it assigns a property whose `set`/`init` accessor is hand-written (`set => field = Math.Max(0, value)`);
- the parameterless base constructor it calls implicitly runs code of its own.

For constructors of types in other assemblies, see [Cross-assembly contracts](../guides/cross-assembly.md#constructing-types-from-other-assemblies).

**Partial members (#252).** A use of a partial member binds to its defining declaration, which has no body, so nothing is decided from it:

- A partial property or indexer is computed, whatever its defining part looks like (`partial int X { get; init; }` is not an auto-property: its implementing part's accessors run). Assigning it in an object initializer or `with` is `VER101`, and equality on its type is `VER101` (its implementation may store in a `field`).
- A call of a partial method uses its implementing declaration's body, contract and recursion measure, also for a member of a constructed generic type (`new G<int>().F(1)`). A generic partial method (one with type parameters of its own) is `VER101`.
- A call of a partial method with no implementation is `VER101`. The compiler removes the call, with the evaluation of its arguments (`Log(i++)` does not increment `i`).
- `new` with a partial constructor is `VER101`. A partial type's primary constructor is not a partial constructor.

**`[Conditional]` methods (#266).** A call to a `[Conditional]` method is `VER101`, whether or not its symbol is defined: the compiler removes the call, with the evaluation of its arguments, unless the symbol is defined where the code is built, which the prover does not know (`Log(i++)` may leave `i` as it was). A method that overrides a `[Conditional]` one is conditional too. A [`[Ghost]` lemma](../guides/totals-and-lemmas.md#lemmas) is the exception: it changes nothing, so its call is modelled, unless an argument changes state (`Lemma(i++)`, `Lemma(i ??= 1)`), which is `VER101`. The `Spec.*` annotations are `[Conditional]` too: an argument of any `Spec.*` call that changes state is `VER101` (see [contracts change nothing](../guides/contracts.md#where-contracts-go)).

**Object initializers.** `new State { A = dto.A, B = dto.B }` sets stored properties. Assigning a property that is not a stored field (an `init` or `set` with a body) is `VER101`, as the model does not follow accessor code. Building and initializing an external mutable DTO in one `new TargetDto { ... }` expression is supported for field-level postconditions. Mutating it afterwards is `VER001`.

**Property accessors with preconditions.** These are not checked. A read through a getter with preconditions, and an assignment (also in an object or `with` initializer) through an `init`/`set` accessor with preconditions, are `VER101`. Put such a check on a constructor or method.

## Static initializers

A static field or property initializer (`static readonly int K = Inv(0);`) runs in the type's static constructor. It is checked there like the body of a written static constructor: its calls must meet their callees' preconditions, and its division and overflow are checked.

**Order.** C# runs the initializers of one part of a type as written, the parts of a `partial` type in no stated order, then the static constructor. An initialization that can read a static of its own type before it is set, and so read `default`, is an error (`VER101`): a read through a property, a method, a lambda, a nested type or another type that reads back counts. So does a call that cannot be followed (a delegate, an interface or virtual member) while a static is still unset. A library's interface member called on a value whose type is not sealed or a struct, such as `IReadOnlyCollection<int>.Count`, cannot be followed either. Other ways a library could call your code back are refused by the closed list of .NET members and by what the prover models. A constant, or a static whose `default` obeys its type (`int`), may be read at any time. Declare a static before the initializers that read it.

The **value** of a `static readonly` field or a static auto-property (`static T P { get; }`) is not assumed where it is read, in methods or in another initializer.

- It is only known to have its type.
- It is not known to keep its type's `IsValid` or `[Invariant]` rules. Its initializer (or `default` when it has none) is not checked against them.

So `static readonly int D = 100 / Z;` is refuted even when `Z` is initialized with `1`. Test the value first (`Z > 0 ? 100 / Z : 0`), or use a `const`.

Reading a static field or property of a type that is **not** `[Verifiable]` runs its static constructor and static initializers first. The read is refused (`VER006`) when that code does more than compute a value from constants and verified calls (it calls unverified code, reads the clock, throws, and so on).

## Defaults

A reference left at its default is null. It is not an empty collection or a default object.

- `default(S)`, `new S()` or a construction that leaves a field of `S` unset gives that field its default.
- A reference-type field that is not declared nullable (`ImmutableList<int> Items`) would then be null, and reading it throws. Such a value is refused with `VER101` unless an initializer or constructor sets the field.
- A nullable field (`ImmutableList<int>? Items`) is null and must be checked before it is read.
- An `ImmutableArray<T>` field is default (`IsDefault`).
- `new S()` on a struct with no parameterless constructor is all zeros. It runs no code.
- `default(T)` or `new T()` of a `[TypeAlias<T>]` type skips `IsValid` and is `VER008` (and `VER003`). So is every other `default` of one, or of a struct holding one: see [`VER008`](diagnostics.md#ver008).

## Null and dereferences

- **`null` is a case of its own.** It is never one of the objects. Building `new Flag(true)` says nothing about which flags a non-null `Flag?` can hold, and a record with no fields is still not null.
- `default` of a class type, and a class-typed field of a default struct, is `null`.
- A property pattern (`x is { ... }`, including `{ }` and a nested `{ Items.Count: < 1 }`) and a type pattern never match `null`; for an immutable collection, a record or a value of a type parameter, that is checked against the modelled null (#268).
- **A dereference needs a proof.** Reading a property or field of `x`, calling a method on it, or `x with { ... }` throws when `x` is null. So `x` must be proved non-null under the path condition (`VER102` `NonNullCheck` otherwise). The same holds for strings.
- **`x!` only silences the compiler.** `Flag f = r!; f.Value` still needs `r` checked. A local declared nullable (`ImmutableList<int>? l`) may still be null where it is read as `l!`, so `l!.Count`, and passing `l!` to a member that throws for null, need `l` proved non-null.
- **Non-nullable types are trusted on the way in.** Values that come in with a non-nullable type are taken to be non-null, as the annotations say: parameters and `this`, their fields, call results, collection elements, and static fields and auto-properties.
- **Loops.** A local the loop assigns keeps a non-nullable class type only if it is non-null on entry and after each iteration. That is checked like a loop invariant (for a `var` local, when it holds a new object on entry). An immutable collection the loop assigns is not null at the head of the loop when it was not null on entry, and each pass must keep it so (#268).
- **Checked where it is handed over (#268).** Because what comes in with a non-nullable type is trusted, each place that hands a value to such a type must prove it is not null (`VER102` `Precondition`): an argument for a parameter of a method, constructor, `: base(...)` or `: this(...)`, indexer, extension method's `this`, `in` parameter, or framework member; a value stored in a field or property by an object initializer, `with`, or a field or property initializer; and an element of a collection expression, an array initializer or a tuple whose element type is non-nullable. Generic parameters count with the type they are given (`Id<Square>(x)` needs `x` non-null, `Id<Square?>(x)` does not). For a record, a class or an immutable collection this holds at every such place, and the prover follows the code: `ImmutableList<int> a = null!; a = ImmutableList<int>.Empty; Len(a);` is proved, and so is a variable that every branch, or every pass of a loop, stores a list in. An array, an interface or a value of a type parameter is checked where the code can give null: a `null` or `default`, a `!` on a value C#'s analysis says may be null, a variable such a value was stored in (after `xs!` the analysis takes `xs` as not null, the prover does not), a value the analysis says may be null, or a value from code where annotations are off.
- **Generic code (#268).** A value of a type parameter `T` may be null in generic code, since `T` may be given a nullable type or a non-nullable one. So `T Get<T>() => default!;` is refused (`Get<ImmutableList<int>>()` would give null as a list), as is `default!` passed for a `T` parameter or stored in a `T` member, and `default` of a struct with a `T` member (`(T, int) Make<T>() => default;`). Return `T?` instead. A `T` that came in as a `T`, or a `T?` tested for null, is not null. Where the constraint says the values of `T` are not null (`T : Shape`, `class`, `notnull`), generic code relies on that, so a nullable or oblivious type argument for it is refused where it is given (`VER101`): `A<Shape?>(null)`, `new Holder<Shape?>(null)`, an `ImmutableList<Shape?>` passed where `T` is inferred, or any value of `Holder<Shape?>` (its operators and conversions included). C# only warns there (`CS8631`). A `string?` is accepted, since a string's null is checked wherever it is dereferenced. Where the constraint allows null (`T : Shape?`, or none), a value of `T` may be null, so `Inner(x!)` and `x!.Seven()` must prove `x` is not null. A value of `T` that generic code dereferences, converts to its constraint or hands on must be known not null: a parameter of the method, what a verified method returns, a field of a record, or an element of a list that came in; `T t = default!;` and a value from code where nullable annotations are off are not. A generic member declared where nullable annotations are off (`#nullable disable`, or a library built without them) says nothing of null, so using it with a type argument that is not nullable (`Old.Get<T>()`, `Old.List<Shape>()`) is refused (`VER101`); give it a nullable type argument, or turn annotations on where it is declared. An `[AllowNull]` parameter may be null in its method, and may be given null.
- **Lambdas and casts (#268).** A lambda's result goes to the delegate's return type: `xs.Select(x => x!)` on an `ImmutableList<Square?>` must prove each `x` is not null, and so must `xs.Select(i => default(Square)!)`, which gives null. The lambda's parameter has the facts of its source's elements, so `squares.Select(s => s)` and `squares.Where(s => s.Size > 0)` are proved.
- **Code without annotations (#268).** A type written where nullable annotations are off says nothing of null at any position: an element of the `ImmutableList<Square>` such code returns, a field of its `Box<Square>`, an element of its tuple may be null, also in a local declared `ImmutableList<Square>`, and must be tested before use. A cast that changes what the parts of a value may be (`(ImmutableList<Square>)(object)m`, where `m` is an `ImmutableList<Square?>`) must prove each part the target type says is not null, as below.
- **Parts of a value (#268).** A value used as a type that differs only in the annotations of its parts (`Box<Square?>` as `Box<Square>`, `ImmutableList<Square?>` as `ImmutableList<Square>`, a tuple: C# warns `CS8620`, and `!` silences it) must have each part the target type says is not null proved not null: the field, each element, the tuple element. The same holds for a value returned.
- **`#nullable disable`.** A parameter declared where annotations are off is not assumed non-null (its method must test it before it dereferences it), so a caller may pass null. A caller in such code that calls a method declared with annotations on still has to pass a value that is not null, and so does annotated code that passes on a value from code where annotations are off (`Len(Old.Coll())`, where `Coll` is declared under `#nullable disable`).
- **Strings.** A string's annotations are trusted nowhere in pattern matching: a `switch` of list patterns on a string that may be null needs a `null` arm.

```csharp
public sealed record Flag(bool Value);

[Verifiable]
public static class Flags
{
    public static bool Read(Flag? flag)
    {
        return flag!.Value;   // VER102 NonNullCheck: `!` does not prove anything
    }
}
```

## Equality

### Records

| Type | `==`, `!=`, `Equals` |
| --- | --- |
| `record struct` | Compares the fields. |
| Sealed `record` class | Compares the fields. |
| Record class that is not sealed (also `abstract`) | `VER101`. The value may be a derived record, declared here or in another assembly. The compiler's `Equals` also compares the runtime type (`EqualityContract`) and the derived record's fields, which the model does not hold. Seal the record, or compare the fields. |

- This also applies when such a record is an element of a compared tuple or a field of a compared record.
- A sealed record derived from a record that declares its own `Equals(B?)` or `EqualityContract`, anywhere up the chain, is `VER101` (#253). The compiler's `Equals(D?)` calls `base.Equals((B?)other)` for the base's part, and the model would compare the base's fields instead. Compare the fields, or let the base use the compiler's `Equals`.
- A type that implements `IEquatable<T>.Equals` by hand other than as its `Equals` method (`bool IEquatable<K>.Equals(K? o) => ...`) is `VER101` on every route (#266). `EqualityComparer<K>.Default` runs that implementation, and with it the compiler's `Equals` of every record, tuple and struct holding a `K`, and every hashed set or dictionary keyed by one.
- A type with storage the model does not hold is `VER101` (#252): a property whose accessors are hand-written over the `field` keyword (`int X { get => field; init; }`), a partial property, or a `[Ghost]` member. The compiler's `Equals` compares every instance field, these included.
- Comparing with `null` (`x == null`, `x != null`) never reaches `Equals` and stays modelled.
- `Equals(object)` with an argument of the record's own type is the typed comparison. With `null` it is false.
- For records of other assemblies see [Cross-assembly contracts](../guides/cross-assembly.md#equality-with-and-deconstruction-across-assemblies).

### Primitives

The instance `Equals(T)` of `bool`, `byte`, `sbyte`, `char`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `decimal`, `string` and `TimeOnly` is `==`.

- A `decimal` compares the value, so `1.0m` equals `1.00m`.
- A `string` compares ordinally, gives `false` for a null argument, and needs a non-null receiver like every other string member.
- `Equals(object)` stays on its own rules.

### Structs and classes

- A plain struct's default `Equals` (`ValueType.Equals`) compares the fields, each with its own `Equals`. It is modelled so, also as `Equals(object)` with a value of the same struct.
- A struct with a `double`, `float` or `Half` field, or one holding a class, cannot be compared (`VER101`).
- A class compares by reference, which the model does not hold. `==`, `!=` and `Equals` on one are `VER101` (the message names the class). `x == null` and `x != null` test the reference and are modelled.
- Object identity is not modelled. `ReferenceEquals` is `VER006`.

### Tuples

Tuple `==` and `!=` compare element by element with each element's own `==`, nested tuples included. So `(d, 1) == (d, 1)` is false when `d` is NaN, and `(0.0, 1) == (-0.0, 1)` is true.

### Hand-written `Equals` and `==`

Such a method is user code. The same rule holds on every route to it.

| Route | Result |
| --- | --- |
| Called directly (`x.Equals(y)`, `x == y` with your own operator, `x == y` on a record struct, whose `==` is its `Equals`) | Run when it is verified (its type is `[Verifiable]`). `VER101` when it is not. |
| Reached any other way: as a field of a compared record or struct, as a tuple element, as a collection key, through `==` on a record class (which compares references before it calls `Equals`), through the compiler's `Equals` of a derived record | `VER101`. |

A hashed set or dictionary key (and a `Distinct` item or `GroupBy` key) is found by its hash code first. A key whose type, base records or fields (at any depth) declare their own `GetHashCode` is `VER101`, verified or not (#253, #266): two keys the model holds equal may hash apart. An identity hash does; so does a verified hash of the fields, as equal values can differ (`0.0` and `-0.0`, `1.0m` and `1.00m`, one instant at two offsets). Only the compiler's `GetHashCode` and the framework's are known to agree with `Equals`. A sorted set or dictionary, and a list's `Contains`, never hash, so their keys may have one.

### Immutable collections

Immutable collections compare by reference. See [Collections](../guides/collections.md#equality-and-identity).

## `with` on records

`x with { P = v }` copies every field of `x` except the ones named. It is modelled on a `record struct` and on a sealed `record` class. The same rules hold for a `with` inside a contract.

It is refused with `VER101` when the result may not be a plain copy:

- a record class that is not sealed (a derived record's copy constructor may copy more or change fields);
- a record with a hand-written copy constructor (its own or a base record's);
- a possibly-null receiver (`T?`);
- it sets a member that is not a stored field, or whose `set`/`init` accessor is hand-written (`init => field = Math.Max(0, value)`, or one that stores to another field). The accessor may not store the value as written. An object initializer has the same rule.

The result of `with` on a record class is a new object.

```csharp
public sealed record Account(int Id, int Balance);

[Verifiable]
public static class Accounts
{
    public static Account Deposit(Account account, int amount)
    {
        Spec.Requires(amount > 0 && amount <= 1_000_000, "Deposits are positive and bounded.");
        Spec.Requires(account.Balance >= 0 && account.Balance <= 1_000_000_000, "Balances are bounded.");
        Spec.Ensures<Account>(r => r.Id == account.Id && r.Balance == account.Balance + amount,
            "Only the balance changes.");

        return account with { Balance = account.Balance + amount };
    }
}
```

## Virtual and interface members

A virtual, abstract or interface member is followed (its body inlined, or the exact override's contract used) only when the receiver's type is a **sealed class or a struct**, seen through any cast. Then the override or interface implementation that type has is the one used.

A member of a [`[Verifiable]` interface](../guides/generics.md#interfaces-whose-every-type-is-proved) is used through its contract on any receiver, as every type that implements it is proved to keep that contract.

Otherwise:

- a virtual method call is `VER101`;
- a virtual property read is `VER101` too (#250): the getter that runs may be an override nobody checked, which could throw or return a value its type does not allow. Seal the type or the property, or read it through `base`. A virtual property of a .NET type is a fresh value nothing is known about; two reads are not assumed equal.

Also:

- A type parameter is never an exact type, even with `where T : struct, IFoo`. Any struct may implement `IFoo` its own way.
- So a `static virtual` or `static abstract` interface member, which is called through a type parameter, is refused too, whatever it is marked with. Call it on a named checked type, or pass the value in. See [Generics](../guides/generics.md#static-interface-members).
- A `[Verifiable]` method that implements an interface method with `Spec.Requires`/`Spec.Ensures` is `VER101` where the interface is not `[Verifiable]`, as an override of a contracted method is. Where it is, the method is proved to keep that contract.
- A property of another assembly that is virtual or abstract is not a stored field. See [Cross-assembly contracts](../guides/cross-assembly.md#properties-of-types-from-other-assemblies).

## Members of the same name

C# binds a member statically, to the member the compiler chose. A method of a base type reads the base type's member, also on a derived object that hides it with `new`, and generic code reads the member of its constraint, whatever the type argument declares. The prover reads the member the compiler bound, never one looked up again by its name on the receiver's type (#249):

```csharp
[Verifiable] public record Shape(int Size) { public int Area => Size; }
[Verifiable] public sealed record Square(int Size) : Shape(Size) { public new int Area => 0; }
[Verifiable] public record Box { public int Size { get; init; } public int BaseSize() => Size; }
[Verifiable] public sealed record Crate : Box { public new int Size { get; init; } }

[Verifiable]
public static class Hiding
{
    private static int AreaOf<T>(T x) where T : Shape => x.Area;   // Shape.Area, for every T

    public static bool Facts()
    {
        Spec.Ensures<bool>(r => r, "What C# does.");
        var c = new Crate { Size = 5 };                              // sets Crate.Size; Box.Size stays 0
        return AreaOf(new Square(3)) == 3 && c.Size == 5 && c.BaseSize() == 0;
    }
}
```

- Each stored member has storage of its own in the model, also when a member of a base type has its name: a field or auto-property hidden with `new`, an overridden auto-property (two backing fields), and a private field named like a private field of a base type.
- An object initializer, `with`, and `X = v` in a constructor store into the member they name. `base.X` reads, and `base.X = v` stores into, the base type's member: the call is not virtual, so for an overridden auto-property it is the base's backing field, not the override's.
- A virtual property is read from the override that the receiver's exact type runs (see [Virtual and interface members](#virtual-and-interface-members)). An override of the getter alone keeps the base property's setter, which stores into the base's backing field.
- `==`, `Equals` and `with` compare and copy every stored field, hidden ones too, as the compiler's `Equals` and copy constructor do.

- Deconstruction (`var (a, b) = x`) and a positional pattern (`x is (1, 2)`) read what the compiler's `Deconstruct` reads: the record's own member of each name, or the nearest inherited one the record can access (a private member of a type the record is nested in is one). That may be a member that hides a base's member of the same name.

**Refused (`VER101`):**

- deconstruction, or a positional pattern, when the member the compiler's `Deconstruct` reads is computed (`public new int X => 9;` over a positional `X`): the value is not stored;
- a constructor parameter that is not a positional record parameter, when two stored members of the type share its name: which one it sets is not known.

A constructor of a type from another assembly sets such a member to an unknown value: the exported construction projection names a member only by its name, so the library leaves it out, and a caller does not use it.

## A derived class used as its base class

A derived record or class can be passed, assigned or returned where its base class is expected (#243):

```csharp
public record Shape(int Size);
public sealed record Square(int Size) : Shape(Size);

[Verifiable]
public static class Shapes
{
    public static int Twice(Shape s)
    {
        Spec.Requires(s is not null && s.Size >= 0 && s.Size <= 1000, "A small shape.");
        Spec.Ensures<int>(r => r >= 0, "Not negative.");
        return s.Size * 2;
    }

    public static int Check(Square sq)
    {
        Spec.Requires(sq is not null && sq.Size >= 0 && sq.Size <= 1000, "A small square.");
        Spec.Ensures<int>(r => r >= 0, "Not negative.");
        return Twice(sq);   // proved: Twice's contract holds for the square's Size
    }
}
```

A value of the base class is modelled as `null` or the fields the base class stores, whatever class it really is. Seen as its base class, a derived value keeps `null` as `null` and keeps the base class's fields, with the values the derived object holds. Nothing else about it is known through the base type:

- `==`, `Equals` and `with` on a record class that is not sealed are `VER101` (see [Equality](#records)), so a `Square` seen as a `Shape` is never proved equal to a `Shape` with the same `Size`. At run time they differ: a record's `Equals` compares the runtime type (`EqualityContract`).
- A type test for a class other than the static type (`s is Square`, `s switch { Square => ... }`) is `VER101`, unless the base is a closed family (see [Closed families of records](#closed-families-of-records)).
- A virtual call through the base type runs the derived override only when the cast is written on the sealed value itself (`((Shape)sq).Area()`). See [Virtual and interface members](#virtual-and-interface-members).

**Refused (`VER101`):**

- A cast that tests the runtime type: a cast or `as` to a derived class (`(Square)s`, `s as Square`), also through `object` or an interface (`(Square)(object)s`, `(Square)(IMark)s`, `(object)s as Square`), and unboxing (`(int)o`). `(Square)s` throws `InvalidCastException` for a plain `Shape`, and `as` gives `null`. Take a `Square` where the value is made. Casting back what was converted up in the same expression is modelled: `(Square)(object)square`, `(int)(object)i`. The same holds for an explicit tuple conversion with such an element (`((Square, int))pair` from an `(object, int)`), and wherever the cast is written: passed to a collection builder or a LINQ operator (`((IEnumerable<long>)(object)arr).Count()`), or inside a helper. Such a cast can throw, so a method that holds one is an error even when it has no contracts.
- Using a derived class as its base class when a class between them declares a member named like a field of the base class (`public new int Size { get; init; }`, or an override of a virtual auto-property). The two are different storage (see [Members of the same name](#members-of-the-same-name)); a conversion of such a value is not modelled.
- Anything typed `dynamic`: a call, a member, a conversion to or from `dynamic` (`(decimal)(dynamic)x`, `Square q = (dynamic)s`). The runtime binder decides what it does, and may convert, round or throw. This is also `VER006`.
- A conversion to `object` or to an interface is not an upcast: it keeps the value's own model, so an interface call on a sealed value and a cast back in the same expression still see the value. A value converted to `object` or to an interface and then used where the prover needs the model of `object` or of the interface (for example `o is not null` in a callee that takes `object`) is `VER103`.

## Closed families of records

An abstract record whose only derived records are the sealed ones of your project is a closed family (#368). A value of one is `null` or one of its cases, so `is` and `switch` can tell the cases apart:

```csharp
internal abstract record Payment;
internal sealed record Cash(long Amount) : Payment;
internal sealed record Card(long Amount, string Last4) : Payment;

[Verifiable]
internal static class Payments
{
    public static long Taken(Payment p)
    {
        Spec.Ensures<long>(r => p is Cash || p is Card, "There is no other kind.");
        return p switch
        {
            Cash c => c.Amount,
            Card c => c.Amount,
        };
    }
}
```

The `switch` needs no default arm. If you add a third kind later, each `switch` that forgot it is `VER102` (`SwitchExpressionException`). The C# compiler does not know that the family is closed, so it warns about the missing default (`CS8509`): turn that warning off where you rely on the proof.

**A family is closed when:**

- the base is an `abstract record` of this project;
- every record that derives from it is `sealed`;
- no other assembly can derive from it. Make the base `internal` (without `[InternalsVisibleTo]`), or give a public base an `internal abstract` member that each case overrides. A `private` constructor is not enough: a record's copy constructor is `protected`, and a record in another assembly can call it.

A type test on a base that is not closed is `VER101`, and the message says what keeps it open.

**What is known after the test.** After `p is Cash c`, everything the prover knows of a `Cash` that a method is given holds for `c`: its `[Invariant]` rules, its parts' rules, and that its parts are not `null` where their types say so.

- That is proved wherever proved code hands the value on, also as the base record, and also to the code of another project.
- Where code that is not proved hands one on, `VER008` and the run-time entry guard look at the case the value is.

**Refused:**

- In a project that uses another project's closed family, the cases can't be told apart: a type test on it is `VER101`.
- A generic family, and a case that holds the family again (`record Negate(Expr Of) : Expr`), are `VER101` for now.
- `==` and `with` on the base record, and a cast to a case (`(Cash)p`, `p as Cash`), are `VER101`, as for any unsealed record. Use `p is Cash c`.

## Patterns and deconstruction

| Pattern | Modelled on |
| --- | --- |
| Positional patterns | Tuples (`(a, b) switch { (> 0, _) => ... }`, `(a, b) is (> 0, _)`) and records through their own compiler-written `Deconstruct` (`p is (0, > 0)`). |
| List patterns (`[]`, `[var x]`, `[var first, .. var mid, var last]`) | `ImmutableArray<T>`, `ImmutableList<T>`, `ReadOnlySpan<T>` and `string`. |
| Property patterns, relational patterns, `and`/`or`/`not` | The subject's own type. |
| Type patterns (`is Cash c`, `Cash { Amount: > 0 }`) | The subject's own type, and the cases of a [closed family of records](#closed-families-of-records). |

**Positional patterns on records**

- The compiler-written `Deconstruct` gives the members named like the primary-constructor parameters, in that order.
- A null record class matches no positional pattern.
- A hand-written, extension or framework `Deconstruct` is `VER101`.

**List patterns**

- The pattern reads the length, then each item (those after a slice counted from the end). The slice is `Slice(start, length)` (`Substring` for a string), read as those members are.
- Reading the length of a default `ImmutableArray` throws `NullReferenceException`. So a list pattern on one must be proved not default, except `[..]` alone, which reads nothing and matches every array.
- A null `ImmutableList` or string matches no list pattern, not even `[..]`.
- A list is tested for null where the compiler's nullable analysis says it may be null, and trusted where it says it is not. A string is always tested.
- A default span is empty.

**Switch expressions.** A missing case of any kind is reported (`SwitchExpressionException`). A contract may use one, itself or through a small method.

**Not modelled (`VER101`).** A pattern that tests a type other than the subject's own (`b is Derived { A: 1 }`) and other than a case of a closed family, list patterns on a `Span<T>` or another list type, and other pattern kinds.

**Deconstruction** (`var (a, b) = value;`)

- Modelled for a tuple and for a record's own `Deconstruct`. It gives the members named like the primary-constructor parameters, in that order, and throws for a null record.
- Any other `Deconstruct` is `VER101`: hand-written, an extension method, or a framework one such as `DateOnly.Deconstruct`.
- For a record of another assembly, see [Cross-assembly contracts](../guides/cross-assembly.md#equality-with-and-deconstruction-across-assemblies).

```csharp
[Verifiable]
public static class Shapes
{
    public static int Describe(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault, "The array is initialized.");
        Spec.Ensures<int>(r => r >= 0 && r <= 2, "One of three shapes.");

        return xs switch
        {
            [] => 0,
            [_] => 1,
            [_, ..] => 2,
        };
    }
}
```

## Extension blocks

A member of a C# 14 extension block (`extension(S s) { ... }`) that reads the block's receiver parameter `s` is `VER101`, at the member and where it is used, which then gets an unknown value of its type: the receiver parameter is not modelled. Write a static method that takes the value as a parameter. Before the review of #251, the receiver parameter was read as the caller's parameter of the same name, which proved false claims. A parameter is only ever read as a value of the code that has it; one read where it has no value is refused.

## `using` and `Dispose`

A `using` statement or declaration calls the resource's `Dispose` wherever its scope is left: at its end, at a `return` (after the returned value is computed, before the postconditions are checked), and at a `break` or `continue`.

- That call is checked like any other. `Dispose`'s preconditions must hold there, and its postconditions are assumed after it.
- The resource must be a struct or a sealed class whose `Dispose` is `[Verifiable]` (or `[PureAxiom]`). Anything else is `VER101`, since a `Dispose` the prover cannot see would run unchecked.
- A `foreach` over a modelled sequence disposes its framework enumerator, which changes nothing the prover tracks.
- Only normal exits are followed. Verified code cannot throw (`throw` is `VER005`, and every operation that could throw is a proof obligation), so the `Dispose` an exception would run is reached only after a check that already failed.

## Writes through references and inside expressions

- `ref` and `ref readonly` locals are `VER001`. A write to what one refers to would change what it reads.
- A write through a `ref` conditional (`(flag ? ref x : ref y) = 42`, also `++`, `+=` and nested conditionals) changes exactly the variable the condition picks. One that may refer to something other than a local or parameter is `VER101`.
- A variable passed as an `out` or `ref` argument to a `[PureAxiom]` method holds an unknown value of its type after the call, since no contract says what the callee stored there. Modelled framework members with an `out` parameter (`Math.DivRem(a, b, out rem)`, `TryParse`, `TryGetValue`) bind the local as their model says. The `out` argument must be a local or `_`.
- **A write inside `?:`, `&&`, `||` or `??` happens only on its path.** Where the prover follows a constructor's body at `new` (`A = flag ? (x = 10) : 0; B = x;`), an assignment or `++` inside one arm of `?:`, or on the right of `&&`, `||` or `??`, changes the variable only when that operand runs.

## Named arguments

Arguments are evaluated in the order they are written and then bound to their parameters by name. This holds for every call: methods, constructors (including a constructor body the prover follows) and the framework calls it models.

- `new DateOnly(year: 2024, day: 1, month: 2)` is 1 February.
- `ImmutableArray.Create(item2: "B", item1: "A")` is `["A", "B"]`.

Where a modelled framework call reads its arguments by parameter, named arguments written out of order of which one assigns a variable (`new TimeSpan(seconds: s++, hours: 0, minutes: s)`) are `VER101`. Assign the value to a local first.

## Indexers

Reading a verified indexer is a call of its getter (#271). Its arguments are evaluated in the order they are written, each with its own checks and, for a non-nullable reference parameter, the goal that it is not null, and bound to the getter's parameters. The getter's preconditions are goals at the read, its postconditions are assumed, and an expression body (`this[int i] => i + 1`, `get => ...`, or a `get` block of contracts and one `return`) is followed, as for a method. The value followed is the one the getter returns, after C#'s conversion to the indexer's type, as for a property (#304): `long this[int i] => N` over an `int` N gives the widened value, a `null` body of a `Square?` indexer gives the null square, and a body that goes through a hand-written `implicit operator` is not followed, so the read is known only by the getter's contract, as for a method whose body calls one.

```csharp
[Verifiable]
public sealed record Grid(int Width)
{
    public int this[int row, int column]
    {
        get
        {
            Spec.Requires(row >= 0 && row < 100 && column >= 0 && column < 100, "Inside the grid.");
            Spec.Ensures<int>(r => r == row * 100 + column, "Cells are numbered row by row.");
            return row * 100 + column;
        }
    }
}
```

`new Grid(1)[3, 4]` is proved to be `304`; `new Grid(1)[3, 100]` fails the precondition. An indexer of another assembly exports neither its contract nor its body: a precondition on it makes its reads `VER006` there, and without one the value read is only known to have its type. See [property accessors](../guides/cross-assembly.md#property-accessors).

## Enums

- Every `enum` input carries the range of its underlying type (`0..255` for a `byte`-backed enum).
- Checked and unchecked casts are modelled, including nullable targets and exact enum-to-`decimal` conversions.
- Enum arithmetic follows the underlying type. See [Numbers](../guides/numbers.md#integer-overflow).
- **Enums are open by default.** This matches C#: any value of the underlying type can be cast to the enum.
- **Closed enums.** With closed enums, a non-`[Flags]` enum only takes its declared members. A newly added member then surfaces every `switch` that misses it as `VER102`. Turn it on for the project with `<VerifiableClosedEnums>true</VerifiableClosedEnums>`, or per enum with `[Verifiable] public enum OrderStatus { ... }`.

```csharp
[Verifiable]
public enum OrderStatus { Open, Paid, Shipped }

[Verifiable]
public static class Orders
{
    public static int Rank(OrderStatus status)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 2, "One rank per status.");
        return status switch
        {
            OrderStatus.Open => 0,
            OrderStatus.Paid => 1,
            OrderStatus.Shipped => 2,
        };
    }
}
```

Without `[Verifiable]` on the enum (and without `VerifiableClosedEnums`), the same `switch` is a `VER102` `SwitchExpressionException`: `(OrderStatus)7` matches no arm.

## Framework constructors and members

One list decides which .NET members verified code may use: the manifest in `src/Verifiable.Analyzers/Bcl/`. It is printed as [Framework members](../framework-members.md). A test generates that page from the manifest, so it is always up to date.

- A framework member (declared in a `System.*` or `Microsoft.*` namespace of a referenced assembly) that is **not listed is refused** with `VER006`, whatever its type or namespace. The prover refuses it too (`VER101`).
- For each member the page says where it may be used (code, specifications or both), what it can throw and what you must then prove, and what its arguments must look like.
- **Specifications.** A member the prover keeps as an unknown value (`bool.TrueString`, `KeyValuePair.Key` and `Value`, `IReadOnlyCollection<T>.Count`, `IGrouping.Key`, the `Count` of an immutable builder) may be used in code but not in a `Spec.*` contract (`VER006`). There its value would be unknown.
- **Constant arguments.** Where the model needs constants, the gatekeeper asks for them (`VER006`): a constant `StringComparison.Ordinal`, a constant regex pattern and options, constant digits (0..28) and `MidpointRounding` for `decimal`/`Math.Round` of a `decimal`, an integral or finite constant count for `AddDays(double)`, `TimeSpan.FromHours(double)` and the like, the items written out for `string.Join` and `ImmutableList`/`ImmutableArray.Create`, and a `[GeneratedRegex]` or static readonly field as the receiver of `regex.IsMatch(s)`.
- **Fields.** A framework field is read only when it is a constant (an enum member, `int.MaxValue`), a tuple's element (`t.Item1`, `t.Name`) or listed (`string.Empty`, `Guid.Empty`, `DateTime.MinValue`, `ImmutableArray<T>.Empty`).
- **Delegates.** Calling a delegate is refused. Delegate types (`Func<>`, `Action<>`, any `delegate`) are also refused as a parameter, field, property, return type or local (`VER006`): a delegate holds code the prover cannot see.

### Framework constructors

`new T(...)` of a framework type is allowed only where the manifest lists it:

| Constructor | Notes |
| --- | --- |
| A struct's `new S()` with no constructor of its own | Every field zero, as `default(S)`. For the structs listed: the numeric types, `bool`, `char`, `Guid`, `TimeOnly`, the calendar types, `ValueTuple`, `KeyValuePair`, `ImmutableArray<T>`. |
| `new T?(v)` and `new T?()` | |
| `new ValueTuple<...>(a, b, ...)` | Up to seven items. |
| `new KeyValuePair<K, V>(k, v)` | Cannot throw. Its `Key` and `Value` are unknown values. |
| The calendar constructors | See [Dates and times](../guides/dates-and-times.md). |

Any other one (`new string('a', n)`, `new Guid(s)`, `new decimal(n)`, `new Version(...)`, `new object()`) is `VER006`.

The exception of a `throw` is not judged here: the `throw` itself is `VER005`.

### Members with no model

A call to a framework member the prover has no model for is refused, instead of being an unknown value with no check that it does not throw. So `char.IsDigit(s, i)` (throws for an index outside `s`) is refused.

Examples of members that are not listed, and what to use instead:

| Refused | Use instead |
| --- | --- |
| `Equals(object)` of `Guid` and `ValueTuple`; of the calendar types when the argument is typed `object` | The typed `Equals` or `==`. A boxed value of a known type, or `null`, is fine for the calendar types. |
| `ValueTuple.Create`, a tuple's `ToString`, `GetHashCode` and `CompareTo` | Tuple literals and element-wise comparison. |
| `KeyValuePair.Create`, `Deconstruct` and `ToString` | `new KeyValuePair<K, V>(k, v)`. |
| `IComparable<T>.CompareTo`; `IReadOnlyList<T>[i]` | The concrete type. |
| The `IImmutableList`, `IImmutableDictionary` and `IImmutableSet` interface methods | The concrete type. |
| `GetEnumerator` and `MoveNext` called by hand | `foreach`. |
| `==` on `ImmutableArray` | Compare lengths and items. |
| `Select` and `Where` with an index | The forms without an index. |
| `GroupBy` other than `xs.GroupBy(k).Any(...)` / `.All(...)` | Those two forms. |
| `string.StartsWith(string)` and `EndsWith(string)` | Pass `StringComparison.Ordinal`. |
| The operators of framework types that have no model, such as `BigInteger` | `int`, `long`, `Int128` or `decimal`. See [Numbers](../guides/numbers.md). |

When in doubt, search [Framework members](../framework-members.md) for the member. The `VER006` message names the member that was refused.

## Nullable warnings the prover removes

Inside `[Verifiable]` methods, the analyzer suppresses the C# nullable warnings `CS8602` and `CS8604` when Z3 proves the expression is non-null (a string, a `Nullable<T>`, or a class or record).

It hides a warning only when the analyzer's whole proof of the method holds:

- every obligation of the method is proved (so a loop invariant the non-null fact comes from must hold on entry and be preserved, and a callee whose guarantee it uses must have its precondition met);
- the premises are not contradictory.
