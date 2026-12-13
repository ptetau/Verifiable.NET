# Getting started

This page takes you from an empty project to a passing proof, then to a failing one and its fix. It takes about five minutes.

## 1. Install

You need the .NET SDK. The project can target .NET 8, 9, 10 or 11.

The packages are not on NuGet.org yet. Download the `.nupkg` files from the [latest GitHub release](https://github.com/ptetau/Verifiable.NET/releases) into a folder such as `~/packages`, then:

```bash
dotnet nuget add source ~/packages --name verifiable-local
dotnet new classlib -n Bank
cd Bank
dotnet add package Verifiable.NET
```

`Verifiable.NET` is one package. It brings:

| Part | What it does |
| --- | --- |
| Contracts library | `Spec.*`, `[Verifiable]`, `[TypeAlias<T>]`, `Result<T, TError>` and the other attributes. |
| Analyzers | The rules `VER001`–`VER008` and the Z3 proofs `VER101`–`VER107`. |
| Source generators | Constrained types, `[InboundPort]` gates, `[MapTo]` projections and more. |
| Code fixes | IDE fixes for the migration rules. |
| `Verifiable.Z3` | The Z3 solver for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`. |

Nothing else needs installing. On Linux the bundled Z3 needs glibc 2.38 or newer (Ubuntu 24.04, Debian 13, Fedora 39). If your build machines run an older distribution, or already have Z3, see [Bring your own Z3](guides/ci.md#bring-your-own-z3).

## 2. Write a method with a contract

Replace `Class1.cs` with this:

```csharp
using Verifiable.Contracts;

[Verifiable]
public static class Account
{
    public static int Withdraw(int balance, int amount)
    {
        Spec.Requires(amount > 0, "A withdrawal moves a positive amount.");
        Spec.Ensures<int>(result => result >= 0, "A balance never goes negative.");

        return balance - amount;
    }
}
```

Three things to notice:

- `[Verifiable]` turns verification on for the class. `[assembly: Verifiable]` turns it on for the whole project.
- `Spec.Requires` says what callers must guarantee. `Spec.Ensures` says what the method guarantees back.
- The second argument is the reason for the rule, in plain English. It appears in every failure message.

## 3. Build, and read the failure

```bash
dotnet build
```

The build fails. That is correct: the method has two bugs. The first console line of each error is a one-line summary:

```text
Class1.cs(11,16): error VER102: Postcondition of Account.Withdraw fails: A balance never goes negative.; balance = 0, amount = 1, result = -1
```

The full message looks like this (shortened):

```text
-- PROOF FAILED --------------------------------------------- Class1.cs

Z3 found inputs that break a postcondition in `Account.Withdraw`.

   |
11 |         return balance - amount;
   |                ^^^^^^^^^^^^^^^^

The postcondition that failed is declared here (Class1.cs:9):

  |
9 |         Spec.Ensures<int>(result => result >= 0, "A balance never goes negative.");
  |         ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^

Why this rule exists:
    A balance never goes negative.

Counterexample:
    balance = 0
    amount = 1
    result = -1

Fix: Strengthen Spec.Requires(...) preconditions or correct the return value
to satisfy Spec.Ensures(...).
```

The solver found real inputs that break the promise: withdrawing 1 from a balance of 0.

There is a second `VER102`, an `Overflow`. With `balance = -2` and `amount = 2147483647` the subtraction overflows `int`. Overflow is checked by default.

`dotnet build` may print only the first line of each message. To see the full text, run `verifiable-query check --project .` (see [step 5](#5-install-the-command-line-tool-optional)).

## 4. Fix it

Both failures have the same cause: nothing stops a withdrawal larger than the balance. Say so in the precondition:

```csharp
using Verifiable.Contracts;

[Verifiable]
public static class Account
{
    public static int Withdraw(int balance, int amount)
    {
        Spec.Requires(amount > 0 && amount <= balance, "A withdrawal is positive and no larger than the balance.");
        Spec.Ensures<int>(result => result >= 0, "A balance never goes negative.");

        return balance - amount;
    }
}
```

Build again. It passes. The claim now holds for every `int` input that meets the precondition, not for a few test cases.

The contract calls cost nothing at run time. The compiler removes them from the compiled code.

## 5. Install the command-line tool (optional)

```bash
dotnet tool install -g Verifiable.Query
verifiable-query check --project .
```

`verifiable-query check` runs the same checks as the build and prints every message in full. The tool can also answer questions without a source change:

```bash
verifiable-query ask --project . --target Account.Withdraw --assert "result < balance"
```

See the [CLI reference](reference/cli.md).

## What the build checks by default

`[Verifiable]` code is sound by default: nothing passes as proved unless it was.

| Check | What happens | Read more |
| --- | --- | --- |
| Your contracts | A `Spec.Requires`, `Spec.Ensures` or `[Invariant]` that can fail is `VER102`, with a counterexample. | [Contracts](guides/contracts.md) |
| Overflow | `int`, `uint`, `long`, `ulong`, `Int128`, `UInt128` and `decimal` arithmetic must not overflow (`VER102`). | [Numbers](guides/numbers.md) |
| Other run-time failures | Division by zero, an index out of range, a null dereference, a missing `switch` case. Each is `VER102`. | [Contracts](guides/contracts.md#what-is-checked-without-a-contract) |
| Termination | Every `while`, `do` and `for` loop and every recursive method needs `Spec.Decreases` (`VER101`). | [Loops and recursion](guides/loops-and-recursion.md) |
| Impossible contracts | Contracts that no input can meet are `VER105`. | [Diagnostics](reference/diagnostics.md#ver105) |
| Purity | No mutable state, clocks, I/O, `throw` or unverified calls in verified code (`VER001`–`VER006`). | [Scope and adoption](guides/scope-and-adoption.md) |
| A missing Z3 | `VER104` fails the build, because nothing was proved. | [CI and builds](guides/ci.md) |
| Suppressions | Lowering any Verifiable error with `#pragma`, `<NoWarn>`, `[SuppressMessage]` or `.editorconfig` is itself an error (`VER107`). | [CI and builds](guides/ci.md#weakened-checks-ver107) |
| Generated-looking files | A hand-written `*.g.cs` or `// <auto-generated/>` file is analysed like any other. | [Scope and adoption](guides/scope-and-adoption.md#generated-code) |
| Other assemblies | A call into another assembly is refused (`VER006`) when that assembly could not export what the call needs. | [Cross-assembly contracts](guides/cross-assembly.md) |

## Next steps

- [Contracts](guides/contracts.md): the day-to-day reference for `Spec.*`.
- [Domain types](guides/domain-types.md): make invalid values unrepresentable with `[TypeAlias<T>]` and `[Invariant]`.
- [Loops and recursion](guides/loops-and-recursion.md): invariants and termination.
- [Troubleshooting](troubleshooting.md): what to do when a proof fails or the solver gives up.
- [Samples](../samples/README.md): three complete applications.
