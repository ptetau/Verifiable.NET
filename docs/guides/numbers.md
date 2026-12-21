# Numbers: overflow, money and floating point

The prover gives every numeric type the meaning C# gives it: real 32- and 64-bit ranges, `decimal` rounding, IEEE floating point. This page says what that means for your proofs.

- [Integer overflow](#integer-overflow)
- [Arithmetic modes](#arithmetic-modes)
- [Overflow in contracts](#overflow-in-contracts)
- [Money and `decimal`](#money-and-decimal)
- [Integer widths, casts and bit operations](#integer-widths-casts-and-bit-operations)
- [`Int128` and `UInt128`](#int128-and-uint128)
- [`nint` and `nuint`](#nint-and-nuint)
- [Floating point](#floating-point)
- [The math library](#the-math-library)
- [`System.Half`](#systemhalf)

## Integer overflow

`int`, `uint`, `long` and `ulong` arithmetic must not overflow. Z3 models these types with their real ranges and checks every `+`, `-`, `*`, unary `-`, `Math.Abs` and `MinValue / -1`. A method that can overflow is rejected with a `VER102` `Overflow` counterexample.

The fix is almost always to bound the inputs:

```csharp
[Verifiable]
public static class Counters
{
    public static int Next(int x)
    {
        Spec.Requires(x >= 0 && x <= 1000, "Small inputs only.");   // without this bound: VER102 Overflow at x = int.MaxValue
        Spec.Ensures<int>(r => r > x, "The successor is bigger.");
        return x + 1;
    }
}
```

What the prover assumes about inputs:

- Every value the method reads (a parameter, a field, a property, a call's result, an array element) is a real value of its type, so it is in its type's range.
- That is assumed only on the path where the value is read. `int.Abs(x)` read where `x != int.MinValue` says nothing about a path where `x == int.MinValue`.
- The results of `Math` and of the numeric types' own static methods (`int.Abs`, `long.Clamp`, ...) are never assumed in range. Their overflow checks decide that.
- The same holds for the length bound of a string under `[CheckedArithmetic]`.

Collection sizes and indexes:

- `Length`, `Count`, a LINQ `Count`, and the index of `xs[i]`, `Insert`, `RemoveAt` and `SetItem` are the same `int` as the rest of the method in every mode.
- A size is `0..int.MaxValue`. An `ImmutableArray<T>`'s `Length` is at most `Array.MaxLength` (0x7FFFFFC7), so `xs.Length + 1` never overflows.
- A list's `Count + 1` and the sum of two sizes are checked.

Always checked, in every mode, because C# always throws there:

- `MinValue / -1`, `MinValue % -1`, `Math.Abs(MinValue)` and `Math.DivRem(MinValue, -1)` (also `int.DivRem`, `long.DivRem`) throw `OverflowException`.
- `Math.DivRem(a, b)`, `int.DivRem(a, b)` and `long.DivRem(a, b)` also need `b != 0`. Their tuple result is `(a / b, a % b)`.
- `Math.DivRem(a, b, out rem)` (with a local variable, `out var rem`, or `out _`) returns `a / b` and binds `rem` to `a % b`.
- For the narrow two-argument `Math.DivRem` overloads (`byte`, `short`, ...) the obligations are checked and the tuple result is unconstrained.

Enum arithmetic (`e + 1`, `e - 1`, `e++`, `e - e2`) is done in the enum's underlying type. A `byte`-based enum goes from 255 to 0 in an unchecked scope. In a checked scope or the default mode that wrap is an `Overflow` refutation, exactly like `byte` arithmetic.

## Arithmetic modes

Wrap-around is allowed only where you say so.

| You write | Effect |
| --- | --- |
| Nothing (the default) | Overflow is a `VER102`. |
| `unchecked(...)` or `unchecked { }` | Just that arithmetic may wrap. The prover models the wrapped result, so `unchecked(x + 1) > x` is not provable. |
| `[UncheckedArithmetic]` on an assembly, type or method | All `int` / `long` / `uint` / `ulong` arithmetic in the scope wraps, as a default C# build does. Use it for hashes, checksums and ring-buffer indices. |
| `[CheckedArithmetic]` on an assembly, type or method | Restores the default inside an `[UncheckedArithmetic]` scope, and models integers as bit-vectors. That is the most precise model and the slowest to prove. |
| `checked(...)` or `checked { }` | Must never overflow, even inside an `[UncheckedArithmetic]` scope, because there C# throws. |

- The nearest attribute wins: method, then enclosing types, then the assembly.
- Proofs stay sound under `[UncheckedArithmetic]`. The wrapped value is what the prover reasons about. It just does not require that overflow never happens.

```csharp
[Verifiable]
public static class Hashing
{
    [UncheckedArithmetic]
    public static int Combine(int a, int b)
    {
        Spec.Ensures<int>(r => r == unchecked(a * 31 + b), "The usual multiply-and-add hash, wrapping.");
        return a * 31 + b;
    }
}
```

## Overflow in contracts

Contracts follow the same rules as code. A `Spec.Requires`, `Spec.Ensures`, `Spec.LoopInvariant`, `Spec.Decreases` measure, or the bounds and body of `Spec.ForAll` / `Spec.Exists` is evaluated as ordinary C# at run time. So its `+ - * -x` on `int`, `uint`, `long`, `ulong`, `Int128` and `UInt128` is checked like code arithmetic, in the mode of the enclosing method or type.

| Mode | Contracts |
| --- | --- |
| Default | Each operation must be shown not to overflow, under the conditions where it is evaluated. `a && b` only evaluates `b` when `a` holds, so `x <= 1000 && x + x >= 0` is fine. A failure is a `VER102` `Overflow` on the contract. |
| `[UncheckedArithmetic]` | The contract wraps like the code, and the prover reasons about the wrapped value. |
| `[CheckedArithmetic]` | Bit-vectors, as for code. |

When each kind of contract is checked:

- A `Requires` of the method itself is checked under the clauses before it.
- A callee's `Requires` is checked at each call.
- An `Ensures` is checked at each return.
- A quantifier variable `Spec.ForAll(lo, hi, i => ...)` is an `int` in `[lo, hi)`, and its body is checked the same way. So is the term of `Spec.Sum`. The sum itself must fit its type in every mode (see [Totals](totals-and-lemmas.md#overflow-of-a-sum)).

**A contract is always read in the mode of the code it is written in**, wherever it is used. That covers a callee's `Spec.Requires` and `Spec.Ensures`, a type's `IsValid` or `[Invariant]`, and a computed property or helper body that is followed into the caller. So the postcondition `r == a + b` of an `[UncheckedArithmetic]` method wraps in a default-mode caller too, and gives nothing like `r >= 0` for non-negative `a` and `b`.

## Money and `decimal`

`decimal` is a number in the prover, and its arithmetic rounds as .NET's does.

### Overflow

`decimal` `+`, `-`, `*` and `/` (and `decimal.Add`, `Subtract`, `Multiply`, `Divide`, `Remainder`) throw `OverflowException` when the result is outside `decimal.MinValue..MaxValue`, whatever the arithmetic mode. `unchecked` does not apply to `decimal`.

- The prover requires the exact result to be within that range. So `d + 1m` needs `d < decimal.MaxValue`, and `d / e` with a tiny `e` is rejected unless bounded.
- This is slightly stricter than C# right at the edge (a result a hair above `MaxValue` can round back and not throw). It never accepts a run that throws.

So money code needs bounds. A `[TypeAlias<decimal>]` is the natural place for them:

```csharp
[TypeAlias<decimal>("Amounts are positive and at most a billion, so sums of a few never overflow.")]
public readonly partial record struct Amount
{
    public static bool IsValid(decimal value) => value > 0m && value <= 1_000_000_000m;
}

[Verifiable]
public static class Bank
{
    public static decimal Withdraw(decimal balance, Amount amount)
    {
        Spec.Requires(balance >= amount && balance <= 1_000_000_000_000m,
            "A withdrawal cannot exceed the balance.");
        Spec.Ensures<decimal>(result => result >= 0m, "Balances stay non-negative after every withdrawal.");

        return balance - amount;
    }
}
```

### Rounding

.NET keeps at most 28 decimal places and 96 bits of digits. So:

- `1e-20m * 1e-20m` is `0m`;
- `1m / 3m * 3m` is `0.9999999999999999999999999999m`;
- `10000000000m + 0.0000000000000000000000000001m` is `10000000000m`.

`a + b > a` does not follow from `b > 0m`.

**When a result is exact.** The prover knows the size and number of decimal places of:

- literals;
- converted integers (`(decimal)count`);
- the exact results of those;
- a value that the method's `Spec.Requires`, or a `[TypeAlias<decimal>]`'s `IsValid`, bounds on both sides and fixes to `d` places with `decimal.Round(x, d) == x` (also through a helper such as `HasTwoDecimalPlaces(x)`);
- the result of `decimal.Round(x, d)` (and `Math.Round`), `decimal.Truncate`, `Floor` and `Ceiling` (`d` places, or a whole number) when `x` is bounded, whatever `x`'s own places: the rounded tax of a price is a bounded amount in cents again;
- `Math.Min`, `Math.Max`, `Math.Clamp`, `Math.Abs`, unary `-` and `?:` of such values, and the result of an `if` that assigns one of them on each branch.

A sum, difference or product of such values that certainly fits 96 bits at its scale is exact: `quantity * 0.5m`, `count + 0.25m`, and the sum of two amounts with two decimal places each below 10^9. A value that is already a multiple of `10^-d` is its own `decimal.Round(x, d)`, in every `MidpointRounding` mode.

Bounds also flow on their own, without the places: `price` in `[0, 1_000_000]` and `qty` in `[0, 1000]` bound `price * qty`, so the prover drops the overflow check on it and knows the size of what is rounded next.

Money values with a few decimal places never round in practice. Say so in the precondition when a proof needs the exact sum:

```csharp
[Verifiable]
public static class Cents
{
    public static decimal Add(decimal a, decimal b)
    {
        Spec.Requires(a >= 0m && a <= 1_000_000m && decimal.Round(a, 2) == a, "a is a bounded amount in cents.");
        Spec.Requires(b > 0m && b <= 1_000_000m && decimal.Round(b, 2) == b, "b is a positive bounded amount in cents.");
        Spec.Ensures<decimal>(r => r > a, "Adding a positive amount of cents makes the total strictly larger.");

        return a + b;
    }
}
```

**Otherwise** the result is unknown except for what holds of every rounding:

- It is never on the other side of zero, of an operand, or of a decimal the method compares, than the exact result. So `a + b >= a` for `b >= 0m`, `price * quantity >= price` for `quantity >= 1`, `x / 3m <= x` for `x >= 0`, and a loop invariant `total <= 1000m * i` survives `total += x` with `x <= 1000m`.
- `+` and `-` are within 0.5 of the exact result. `*` and `/` are between its floor and ceiling.
- When the operands are bounded, so is the result, and it is within `(M + 1) / 10^27` of the exact result, `M` the bound on its size (.NET keeps 28 or 29 significant digits). This is what proves `decimal.Round(total * weight / totalWeight, 2) <= total` for a weight at most the total weight: the exact share is at most `total`, and rounding to cents cannot pass an amount in cents.
- The exact product (or quotient) of two bounded operands is within the bounds their ranges allow (for `a` in `[0, 100]` and `b` in `[1, 2]`, `a * b` is at least `a` and at most `2a`).
- Two results of the same operation are in the same order as their exact values.
- The same expression always rounds the same way. A contract `r == a + b` matches code `a + b`, and `r == b + a` too.

A constant expression (`1e-20m * 1e-20m`) is the value the compiler computed.

### Rounding functions

`decimal.Round` / `Math.Round` of a `decimal` (constant scale `0..28`, all `MidpointRounding` modes, both constant), `decimal.Truncate`, `decimal.Floor` and `decimal.Ceiling` are exact.

### Formulas over money

A line total, a cart with tax, a pro-rata share, a fee clamped to limits, a split whose last part takes the remainder: these prove when the inputs are bounded and amounts say how many places they have. A sketch:

```csharp
[TypeAlias<decimal>("Money is a non-negative amount in cents up to a million.")]
public readonly partial record struct Money
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1_000_000m && decimal.Round(value, 2) == value;
}

[TypeAlias<decimal>("A rate between 0 and 1.")]
public readonly partial record struct Rate
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1m;
}

[Verifiable]
public static class Invoice
{
    public static decimal Gross(Money price, Rate rate)
    {
        Spec.Ensures<decimal>(r => r >= price && r - price <= price && decimal.Round(r, 2) == r,
            "The gross is in cents, at least the price and at most twice it.");
        var tax = decimal.Round(price * rate, 2);
        return price + tax;
    }

    public static decimal Share(decimal total, decimal weight, decimal totalWeight)
    {
        Spec.Requires(total >= 0m && total <= 1_000_000m && decimal.Round(total, 2) == total, "A total in cents.");
        Spec.Requires(totalWeight >= 1m && totalWeight <= 1000m && weight >= 0m && weight <= totalWeight, "Weights.");
        Spec.Ensures<decimal>(r => r >= 0m && r <= total && decimal.Round(r, 2) == r, "A share of the total, in cents.");
        return decimal.Round(total * weight / totalWeight, 2);
    }
}
```

What makes these go through:

- **Bound every input on both sides.** In `Spec.Requires`, or once in a `[TypeAlias<decimal>]`'s `IsValid`. Bounds come from the unconditional preconditions, not from `if` conditions inside the body.
- **Say how many places an amount has**: `decimal.Round(x, 2) == x`. Two different amounts in cents then differ by at least `0.01m`, and the prover uses that: `a < b` gives `b - a >= 0.01m` (but not `0.02m`).
- **Round intermediate results** that are amounts: `decimal.Round(sub * rate, 2)`. The result is in cents and bounded, so the sum that follows is exact.
- **Move a step into a helper** with its own `Spec.Ensures` when a method has many of them.

What does not prove, and why:

- **An exact equation through a rounding:** `decimal.Round(amount / n, 2) * n == amount` is false (`1.00m` in three is `0.33m` each), and the true version needs the remainder: return `amount - share * (n - 1)` for the last part, and state that the parts add up.
- **The size of a rounding of an unbounded value**, or of a value without places: an input without `decimal.Round(x, d) == x` can have 28 places, and then `x - 1m` is only known to within `(M + 1) / 10^27`. The prover may then report a counterexample that rounds in a way .NET does not. Give the input its places.
- **Which way a tie rounds, compared across modes** (`ToEven` against `AwayFromZero`), and other claims that need the exact digits of a non-trivial product: usually undecided (`VER103`).

### `Spec.Sum` over `decimal`

It adds with `+` in index order, so it matches a loop `total += term(k)` with its rounding. When every term has a known size and scale such that no partial sum of fewer than 2^32 terms can need more than 96 bits (`long` or `int` terms converted to `decimal`), the sum is exact. See [Totals](totals-and-lemmas.md#sums-of-decimal-double-and-float).

### Formatting

See [Strings](strings.md#formatting-with-the-invariant-culture).

## Integer widths, casts and bit operations

**Bit operators.** `~ & | ^ << >>` (and `>>>`) work on `int`, `uint`, `long`, `ulong` and on enums by their underlying type.

- A shift count is masked to 5 or 6 bits. `>>` is arithmetic on a signed type and logical on an unsigned one.
- Under `[CheckedArithmetic]`, `int` and `long` are bit-vectors and use the bit-vector operators directly.
- Otherwise the operands are converted to a bit-vector of the type's width and back. `x & 0xFF`, `x & 1` and a shift by a constant are plain arithmetic.
- Facts about the bits of unknown operands (`x ^ y ^ y == x`) can make Z3 answer `unknown` (`VER103`) in the default mode. Bounding the operands, or `[CheckedArithmetic]`, helps.

**Narrowing casts.**

- An unchecked narrowing cast keeps the low bits: `(byte)300` is 44, `(sbyte)200` is -56, `(int)` of a `long` wraps, and `(uint)-1` is `uint.MaxValue`.
- Inside `checked(...)` the value must fit, and the prover checks it.
- A `decimal` (or `double`) cast to an integer truncates toward zero. A `decimal` that does not fit throws.
- A cast to an enum is a cast to its underlying type, with the same checks: `(Level)1000m` throws for a `byte`-based enum.

**Narrow types.** `byte`, `sbyte`, `short`, `ushort` and `char` arithmetic is done in `int`. `b += 1`, `b++` and `b <<= 1` convert the result back to the narrow type, as C# does. In the default mode the conversion must not lose bits (an `Overflow` refutation, like `int` arithmetic). `unchecked(...)` and `[UncheckedArithmetic]` let it wrap.

**`Math.Clamp` and `Math.Sign`** are modelled. `Math.Clamp` throws when `min > max`, so that is checked. `Math.Sign` of a `double` or `float` throws `ArithmeticException` on NaN, so its argument must be shown not to be NaN. `double.Clamp` and `float.Clamp` are not `Math.Clamp`: on .NET 8 and 9 they behave like it, but on .NET 10 and later they return NaN when a bound is NaN, and put `-0.0` below `0.0`. The proof does not know the runtime, so their result is one of the two, and a claim that depends on the difference is not proved. Each call also gets its own value, so when a bound may be NaN two calls with the same arguments are not known to agree (`Spec.Ensures<bool>(r => double.IsNaN(r) == double.IsNaN(double.Clamp(x, lo, hi)))` on a body that returns `double.Clamp(x, lo, hi)` is not proved). Store the result in a local and use that, or use `Math.Clamp` when its semantics are what you want: its model is exact. Inside `Spec.ForAll`, `Spec.Exists`, `Spec.Sum` or a LINQ lambda the call is refused.

**Bit utilities** are modelled exactly, on the bits of the operand: `BitOperations.PopCount`, `LeadingZeroCount`, `TrailingZeroCount`, `RotateLeft`, `RotateRight`, `Log2`, `IsPow2` and `RoundUpToPowerOf2`, and the same helpers on `int`, `uint`, `long`, `ulong`, `nint` and `nuint` (`int.PopCount(x)`, `ulong.RotateLeft(x, k)`, ...), with `IsEvenInteger`, `IsOddInteger` and `CopySign`.

| Detail | Value |
| --- | --- |
| A negative `int` | Counts its two's-complement bits. |
| `LeadingZeroCount(0)`, `TrailingZeroCount(0)` | The width (32 or 64; for `nint` and `nuint` both are checked). |
| `BitOperations.Log2(0)`, `uint.Log2(0)` | 0. |
| A rotation offset | Counts modulo the width. A negative one rotates the other way. |
| `IsPow2(int.MinValue)` | False. |
| `RoundUpToPowerOf2(0)` | 0. A value above the largest power of two of its width (`2^31` for `uint`) wraps to 0, so `r >= x` does not hold for it. |
| `int.Log2`, `long.Log2`, `nint.Log2` | Throw for a negative argument, so the argument must be proved non-negative. (A negative argument that the JIT can see as a constant throws `InvalidProgramException` on .NET 8 to 11 instead of `ArgumentOutOfRangeException`. Either way it throws, and the check is the same.) |
| `CopySign(MinValue, sign)` | Needs a negative `sign` (`OverflowException` otherwise). |
| `Math.BigMul` (and `int.BigMul`, `uint.BigMul`, `long.BigMul`, `ulong.BigMul`) | The exact product: `long` and `ulong` for `int` and `uint` operands, `Int128` and `UInt128` for `long` and `ulong`. With `out low` the high half is returned (signed for `long`) and the low half bound to `low` (a local or `_`). |

Refused:

- A rotate of two compile-time constants on a 32-bit operand (`int`, `uint`, `nint`, `nuint`, `BitOperations.RotateLeft(uint, int)`) is `VER101`. The .NET 8–11 JIT folds it into a constant that is not sign-extended (dotnet/runtime#135814, fixed only in .NET 12), so a later division or comparison with it is wrong in optimized code. Write the constant instead. `long` and `ulong` are not affected.
- Not modelled (`VER006`): `BitOperations.Crc32C` (a table-driven checksum), the `BigMul` of `nint` and `nuint`, and these helpers on the types narrower than `int`.

**`BigInteger` has no model.** Its operators would be read as plain integer arithmetic. Using it anywhere in `[Verifiable]` code (a parameter, a field, a local, an expression) is `VER006`. Convert to `int`, `long`, `Int128` or `decimal` at an `[Unverifiable]` boundary.

## `Int128` and `UInt128`

`Int128` and `UInt128` are integers in their range, like `long` and `ulong`, with the same rules.

| Operation | Behaviour |
| --- | --- |
| `+ - * ++ --` and unary `-` | Must not overflow in the default mode. Wrap modulo 2^128 under `unchecked(...)` and `[UncheckedArithmetic]`. Throw inside `checked(...)` (so `-x` of a `UInt128` throws for every `x` but 0). |
| `/` and `%` | Need a non-zero divisor. `Int128.MinValue / -1` and `% -1` throw `OverflowException` checked or not. |
| `& \|`, the comparisons, `Equals(T)`, `MaxValue`, `MinValue`, `Zero`, `One`, `NegativeOne` | Modelled. |
| Conversion to another integer type | Keeps the low bits. `checked`: the value must fit. |
| To and from `nint` / `nuint` | The same at each width of the process. `checked((nint)x)` of a value past `int` throws in a 32-bit process. A `nint` widens sign-extended, a `nuint` zero-extended. |
| `(Int128)d` of a `double` or `float` | Truncates toward zero and saturates (NaN is 0, a value below the range is `MinValue`, above it `MaxValue`). `checked`: NaN and a value out of range throw. For `UInt128` so does every negative value, `-0.5` included (`-0.0` does not). |
| `(double)x` | `x` rounded to nearest, except for a size in [2^88, 2^104), where .NET 8 and 9 give another (nearby) double than .NET 10 and 11. There the prover only knows it is a finite double of `x`'s sign within 2^77 of `x`. |
| `(float)x` | `(float)(double)x` on every runtime, rounded twice. It can differ from `(float)` of the same value as a `long`. |
| `(decimal)x` | Throws past `decimal.MaxValue` in size. `(UInt128)m` of a `decimal` throws for `m <= -1`. |

- Z3 decides a conversion to `double` or `float` of a known value at once. A fact about the conversion of an unknown value (even a bounded one) costs about as much as for `long`, and may come back `unknown` (`VER103`).
- Not modelled (`VER006`): `^`, `~`, the shifts, the static methods (`Abs`, `Max`, `DivRem`, `Parse`, ...), `ToString`, `CompareTo` and the constructors.
- Refused with `VER101`: lifted operators on `Int128?`, and a conversion to `Int128` inside `??` (`n ?? 0`; write `n ?? Int128.Zero`).

## `nint` and `nuint`

`nint` and `nuint` are 32 bits in a 32-bit process and 64 bits in a 64-bit one. An AnyCPU assembly (the default) runs in either. So a proof about them holds at both widths: the prover checks each method once for both, and code that is right in a 64-bit process but overflows, wraps or throws in a 32-bit one is refuted. The message says which: `Arithmetic overflow check (Add) (in a 32-bit process)`, or `in a 32-bit process` in the counterexample.

- **Arithmetic.** Their arithmetic, comparisons, `~ & | ^ << >>`, `-x`, `++`, `op=` and conversions are those of the width. The shift count is masked to 5 bits in a 32-bit process and to 6 in a 64-bit one, so `(nint)1 << 40` is 256 in a 32-bit process.
- **Overflow.** In the default mode `x + 1` must not overflow at either width. `Spec.Requires(x < nint.MaxValue)` (or `x <= int.MaxValue - 1`) makes it prove. `unchecked` and `[UncheckedArithmetic]` wrap at the width.
- **Limits.** `nint.MaxValue`, `nint.MinValue`, `nuint.MaxValue`, `nuint.MinValue` and `nint.Size` are the process's. `nint.MaxValue >= int.MaxValue` proves; `nint.MaxValue == long.MaxValue` does not. They are properties, not constants.
- **Inputs.** A value read from outside (a parameter, a field, a call's result) is in the range of the width: `long l = n;` gives `l >= nint.MinValue`, but not `l >= int.MinValue`.
- **Conversions** follow the IL C# emits. `int` to `nint` and `nint` to `long` keep the value. `(nint)someLong`, `(int)n`, `(nuint)someInt` and `(nint)someUInt` keep the low bits of the width unchecked and must fit checked. `(nint)decimal` goes through `long` (`(nuint)decimal` through `ulong`), so it throws outside `long` in every mode, and unchecked a 32-bit process then keeps the low 32 bits. A `double` that does not fit gives an unspecified value unchecked, as for the other integer types.
- **`Math`.** `Math.Abs`, `Clamp`, `Max`, `Min` and `Sign` are modelled. `Math.Abs(nint.MinValue)` throws, so `Spec.Requires(a > nint.MinValue)` is needed (`a > long.MinValue` is not enough: it allows `int.MinValue` in a 32-bit process). `Math.Clamp` throws when `min > max`. `nint.MinValue / -1` throws in every mode.
- **`DivRem`.** `Math.DivRem` and the static `nint.DivRem` and `nuint.DivRem` return the quotient and remainder of `/` and `%`, with the same obligations: a non-zero divisor, and for `nint` not `MinValue / -1` (which throws `OverflowException` at the process's width).
- **`Equals`.** The instance `Equals(nint)` and `Equals(nuint)` are value equality, the same as `==`.
- **One platform.** An assembly built for one platform (`<PlatformTarget>` x64 or ARM64; x86 or ARM) only loads in that kind of process, so only that width is checked. The prover reads it from the compilation. `AnyCPU` and `AnyCPU32BitPreferred` mean both.
- **Not modelled, so refused:** the other members of `IntPtr` and `UIntPtr` (`ToString`, `Parse`, `IntPtr.Zero`, `new IntPtr(n)`, `IntPtr.Add`, the generic math statics such as `nint.Abs` and `nint.CreateChecked`), pointers, `Spec.Sum` over `nint`, a compound assignment that mixes `nint` with a wider operand (`n += someLong`: write `n += (nint)someLong`), and lifted arithmetic on `nint?` (as for `int?`).

## Floating point

`double` and `float` are IEEE 754 binary64 and binary32 values, as in .NET. The prover uses Z3's floating-point theory. It knows what C# computes, not what the same formula would give on real numbers.

| Topic | What the prover knows |
| --- | --- |
| **Rounding** | Every `+ - * /` rounds to the nearest value of its type (ties to even), one operation at a time. `float` arithmetic rounds to `float` after each step. So `0.1 + 0.2 == 0.3` is false, `16777216f + 1f` is `16777216f`, and `(a + b) - b == a` is not provable. A literal is the exact `double` the compiler made of it. |
| **NaN, infinities, signed zero** | A `double` input can be NaN, `+Infinity`, `-Infinity` or `-0.0`. `==`, `<`, `<=`, `>`, `>=` are IEEE comparisons: false whenever either side is NaN. So `x == x` and `x < 0 \|\| x >= 0` are not provable for an unknown `x`, and `!(x < y)` does not mean `x >= y`. `-0.0 == 0.0` is true, but `1.0 / -0.0` is `-Infinity`. |
| **Division by zero** | Does not throw. It gives an infinity or NaN. |
| **Ruling NaN out** | A precondition such as `x >= 0.0` (which NaN fails) or `!double.IsNaN(x)`. |
| **`Equals`** | `x.Equals(y)` is `==` except that NaN equals NaN. Record and tuple `Equals`, and record `==`, use it for their `double` fields. |
| **`CompareTo`** | `x.CompareTo(y)` puts NaN below every number and equal to itself. |
| **`x % y`** | Known only by its sign and size. Z3 rarely decides the exact remainder. |
| **`Sqrt`** | Exact for a constant argument. Otherwise only what IEEE guarantees is known: NaN for NaN or a negative argument, the same zero for ±0, +∞ for +∞, a positive finite result for a positive finite argument, no larger than the argument from 1 up and no smaller below 1. |
| **Exact members** | `double.IsNaN`, `IsInfinity`, `IsPositiveInfinity`, `IsNegativeInfinity`, `IsFinite`, `IsNegative`, `IsNormal`, `IsSubnormal`; and `Math` / `MathF` / `double` / `float` `Abs`, `Min`, `Max` (NaN wins, and `-0.0` is below `0.0`), `Math.Clamp`, `Sign`, `Floor`, `Ceiling`, `Truncate`, `Round` (one argument, or with a constant `MidpointRounding`) and `FusedMultiplyAdd`. |
| **More exact members** | `Math.CopySign(x, y)` is the size of `x` with the sign bit of `y` (a NaN `y` has a sign bit too, which the prover does not know: either sign; `double.NaN` itself is negative). `ScaleB(x, n)` is `x * 2^n` rounded once (subnormals and overflow included). `ILogB(x)` is the exponent (`int.MaxValue` for NaN and the infinities, `int.MinValue` for zero). `double.MaxNumber` and `MinNumber` return the number when the other is NaN (and `+0.0` is above `-0.0`). `BitIncrement` and `BitDecrement` step to the neighbouring value (`BitIncrement(+Infinity)` stays `+Infinity`, `BitIncrement(0.0)` is `double.Epsilon`). |
| **`TimeSpan` totals** | `TimeSpan.TotalDays` and the other totals are `(double)Ticks / TicksPerUnit`. `TotalMilliseconds` is clamped as .NET clamps it. |

Refused:

- `Equals(object)` and `CompareTo(object)` on a `double` are `VER101`.
- A struct (not a record struct) with a `double` or `float` field cannot be compared (`VER101`). Its default `Equals` is not known to compare them the same way on every runtime.
- Looking keys up in a dictionary keyed by, or a set of, a type holding a `double` or `float` is `VER101`. .NET finds `0.0` under `-0.0`; the model would not. (`GroupBy` on such a key is fine: it uses `Equals`.)
- `double.Parse` and the members not listed are `VER006`. Call them at an `[Unverifiable]` boundary.

**`Math.Round(x, digits)` and `Round(x, digits, mode)` on `double` and `float`.**

- With `0` digits it is `Round(x, mode)`, exact.
- With 1 to 15 digits (1 to 6 for `float`; .NET 8 to 10 throw above) and a constant digit count and mode, the result is a value within `u * (1 + 2^-52) + 2^-51 * |x|` of `x`, where `u` is `10^-digits` (half that for `ToEven` and `AwayFromZero`), with the sign of `x`, NaN, infinities and zeros kept.
- It is not exact because .NET 11 rounds the exact binary value of `x`, while .NET 8 to 10 multiply by `10^digits`, round and divide. They differ in the last digit for about one number in seven (`Math.Round(18.826, 5, MidpointRounding.ToPositiveInfinity)` is `18.826` on one and `18.82601` on the other).
- So `Math.Round(x, 2)` is proved to lie within a cent of `x` (`r - x <= 0.0051`), not to be a multiple of `0.01`.
- A digit count that is not a constant, or above the limit, is `VER006`.

**Casts.**

- An integer converted to `double` or `float` rounds to nearest. It is exact for `int` to `double`. A `long` past 2^53, or an `int` past 2^24 to `float`, rounds.
- `float` to `double` is exact. `double` to `float` rounds.
- A `double` or `float` cast to an integer type truncates toward zero. In a `checked` context NaN, the infinities and values out of range throw `OverflowException`, which is checked. Unchecked, the result of those is unspecified (it differs between .NET versions), so nothing is assumed about it.
- `(decimal)d` throws for NaN, the infinities and values beyond `decimal.MaxValue` in size, which is checked. Its value keeps the sign of `d` (zero for zero) and is within about 15 significant digits (7 for `float`) of it. That is all the prover knows: .NET 8 to 10 round to 15 (7) digits, .NET 11 converts almost exactly, so a contract may rely on neither.
- `(double)m` and `(float)m` of a `decimal` are within a few units in the last place of `m`.

**Cost.** Floating-point proofs are bit-level and slower than integer ones. Conversions between `long` and `double`, and `TimeSpan` totals of a span that is not a constant, can time out (`VER103`). Code with no `double` or `float` is unaffected.

```csharp
[Verifiable]
public static class Scaling
{
    public static double Half(double x)
    {
        Spec.Requires(x >= 0.0 && x <= 1_000_000.0, "A finite, non-negative input (this rules NaN out).");
        Spec.Ensures<double>(r => r >= 0.0 && r <= x, "Halving never grows a non-negative number.");
        return x / 2.0;
    }
}
```

## The math library

`Math`, `MathF`, `double` and `float` `Exp`, `Log`, `Log2`, `Log10`, `Pow`, `Cbrt`, `Hypot`, `Sin`, `Cos`, `Tan`, `Asin`, `Acos`, `Atan`, `Atan2`, `Sinh`, `Cosh` and `Tanh` call the C library of the machine (glibc, the Windows CRT, Apple's libm). Their results differ by units in the last place between platforms and versions, and are not always the correctly rounded value.

So **no call is computed, not even with constant arguments.**

- `Math.Exp(1.0) == Math.E` and `Math.Pow(2.0, 10.0) == 1024.0` are not provable.
- Two calls with the same argument are not known to be equal.

Each call is an unknown value of which only this is stated:

- **The results C (Annex F) and IEEE 754 fix exactly**: NaN in, NaN out; `Exp(0) == 1`; `Log(1) == 0`; `Log(0) == -Infinity`; `Pow(x, 0) == 1` even for NaN; `Sin(±0) == ±0`; `Atan2(-0.0, -1.0)` is negative; `Hypot(Infinity, NaN)` is `Infinity`; `Tanh(Infinity) == 1`; and so on.
- **Where the result is NaN, and its sign.**
- **Ranges kept away from the exact bound by a margin** of many units in the last place:
  - `Sin`, `Cos` and `Tanh` stay in `[-1, 1]`;
  - `Atan` stays in `[-1.5708, 1.5708]`;
  - `Atan2` stays in `[-3.1416, 3.1416]` (so `r <= Math.PI` is not provable: another platform may return the double above pi);
  - `Exp(x) >= 1` only from `x >= 1e-6`;
  - `Log(x) > 0` only from `x >= 1 + 1e-6`;
  - `Exp` is finite up to `x <= 709` (88 for `float`).

Write the contract with those facts, or with a margin of your own.

The functions are not allowed inside `Spec.ForAll`, `Spec.Exists`, `Spec.Sum` or a LINQ lambda (`VER101`). Compute the value in a local first.

## `System.Half`

`Half` is IEEE 754 binary16: 11 significant bits, largest finite value 65504, smallest subnormal 2^-24, with NaN, the infinities and `-0`.

- **Arithmetic.** `+ - * /` round once to the nearest `Half` (ties to even). So `(Half)2048f + (Half)1f` is `2048` (the spacing is 2 there) and `h++` stops counting at 2048. A result of 65520 or more in size is an infinity. `%` is exact (fmod) and known by its sign and size, as for `double`. `++`, `--`, `+=`, unary `-` and `+` are modelled.
- **Comparisons** are IEEE comparisons. `Equals(Half)` says NaN equals NaN and `CompareTo(Half)` puts NaN below every number, as for `double`.
- **Conversions to `Half`.** From `double`, `float` and every integer type (and `char`) a `Half` is rounded once to nearest, overflowing to infinity at 65520 (a `double` is not rounded through `float`).
- **Conversions from `Half`.** To `double` and `float` it is exact. To an integer type it truncates toward zero. `checked((int)h)` (and the other checked conversions) throws `OverflowException` for NaN, the infinities and values out of range, which is checked. Unchecked, the result of those is unspecified.
- **`decimal`.** `(decimal)h` is `(decimal)(float)h` on every runtime (and throws for NaN and the infinities). `(Half)m` of a `decimal` differs between runtimes (.NET 8 to 10 go through `float`, .NET 11 rounds `m` itself), so only what is true of both is known: never NaN, the sign of `m`, and between the roundings of `m` minus and plus `|m| / 2^22`. A decimal with few digits, such as `1.5m`, converts exactly.
- **Wide and native integers.** The conversions with `Int128`, `UInt128`, `nint` and `nuint` are modelled: to `Half` rounded once (infinity from 65520 up). `(Int128)h` and `(UInt128)h` are `(Int128)(double)h` (unchecked, NaN is 0 and the infinities saturate; checked, NaN, the infinities and, for `UInt128`, every negative value but `-0` throw, even `-0.5`). `(nint)h` and `(nuint)h` truncate as for `long` and `ulong` at both widths (checked, `(nuint)(-0.5)` is 0 and does not throw).
- **Literals.** C# has no `Half` literal. Write `(Half)1.5f` or `(Half)0.1`.
- **Static members** (`Half.IsNaN`, `Half.MaxValue`, `Half.Abs`, ...) are not modelled yet (`VER006`). Test NaN with `h != h`.
- A `Half` parameter, field or record member is fine. A record compares its `Half` fields with `Equals`.
