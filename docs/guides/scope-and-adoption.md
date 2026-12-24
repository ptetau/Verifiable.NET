# Scope and adoption

This page covers where verification applies, what verified code may not do, and how to bring an existing codebase in step by step.

- [Choosing the scope](#choosing-the-scope)
- [What verified code may not do](#what-verified-code-may-not-do)
- [The functional core and the shell](#the-functional-core-and-the-shell)
- [Trusting a method on purpose: `[PureAxiom]`](#trusting-a-method-on-purpose-pureaxiom)
- [Code the runtime runs with no call](#code-the-runtime-runs-with-no-call)
- [Compiler-written members](#compiler-written-members)
- [Generated code](#generated-code)
- [Adopting step by step: `[VerifiableCandidate]`](#adopting-step-by-step-verifiablecandidate)

## Choosing the scope

| Level | How | Use for |
| --- | --- | --- |
| Assembly | `[assembly: Verifiable]` in one file | A shared domain library. Covers every type and method, and top-level statements. |
| Type | `[Verifiable]` on a class, struct or record | One verified engine inside a larger project. |
| Method | `[Verifiable]` on a method | One critical calculation inside a legacy service. |
| Opt-out | `[Unverifiable]` on a type or method | A shell or adapter helper inside an otherwise verified class or assembly. |

The nearest attribute wins. A method's `[Unverifiable]` overrides a class's `[Verifiable]`, and a class's `[Verifiable]` overrides `[assembly: VerifiableCandidate]`.

```csharp
[Verifiable]
public static class Mixed
{
    public static int Next(int x)
    {
        Spec.Requires(x > -100 && x < 100, "Small inputs.");
        Spec.Ensures<int>(r => r == x + 1, "The successor.");
        return x + 1;
    }

    [Unverifiable]
    public static void Log(string message)
    {
        Console.WriteLine(message + DateTime.Now);   // allowed: this method is outside verification
    }
}
```

Verified code cannot call `Log`: a call into unverified code is `VER006`.

Do not use `<VerifiableScope>` to narrow what a build proves. It lets every method it does not name build unproved, so it is reported as `VER107`. To prove a few methods while you work, use `verifiable-query check --target` (see the [CLI reference](../reference/cli.md#check)).

## What verified code may not do

The gatekeeper rules keep verified code deterministic, so a proof means what it says. Each is an error in `[Verifiable]` code and a warning in `[VerifiableCandidate]` code.

| Rule | Not allowed | Do this instead |
| --- | --- | --- |
| `VER001` | Mutable state: a class that is not a record, a struct that is not `readonly`, settable properties, `ref` locals, `ref`/`out` parameters, unsafe code, field-like events | `readonly record struct`, or a `sealed record` with `init`-only members and `with`. |
| `VER002` | Mutable collections: `List<T>`, `Dictionary<K, V>`, arrays, `Span<T>`, `StringBuilder`, ... | `ImmutableList<T>`, `ImmutableArray<T>`, `ImmutableDictionary<K, V>`, `ImmutableHashSet<T>`. |
| `VER003` | `default(T)` or `new T()` of a constrained type | `T.From(...)`, `T.TryFrom(...)` or an `[InboundPort]`. |
| `VER004` | Clocks, random numbers, `Guid.NewGuid()`, `Environment.*`, mutable static state, thread-shared state | Pass the value in as a parameter. |
| `VER005` | `throw`, `try`/`catch`, `async`/`await`, `lock`, `goto`, local functions, loops with no annotation | `Result<T, TError>`, a `static` method, `Spec.LoopInvariant` + `Spec.Decreases`. |
| `VER006` | Calls to unverified code, reflection, `dynamic`, delegates, framework members with no model | Mark the callee `[Verifiable]`, or move the call to the shell. |

The full text of each rule is in the [diagnostics reference](../reference/diagnostics.md).

## The functional core and the shell

Verified code is a pure core. Everything that touches the world lives in a shell around it:

```text
shell (unverified)                    core ([Verifiable])
------------------                    -------------------
read the clock, the request, the DB   →  pure function with contracts
                                      ←  new state + effects + Result
write the DB, send the mail
```

- Pass clocks and IDs in explicitly (`UnixTimestamp now`, `CommandId commandId`).
- Return `Result<T, TError>` or a transition value instead of throwing.
- Return [effects](inbound-ports.md#effects-for-the-outer-shell-effects) as values for the shell to run.
- Validate what comes in with an [`[InboundPort]`](inbound-ports.md).
- Track work that must be finished with [`[MustConsume]`](obligations.md).

## Trusting a method on purpose: `[PureAxiom]`

`[PureAxiom]` marks a method whose contracts are assumed without analysing its body. Verified code may call it and relies on its `Spec.Requires` and `Spec.Ensures`.

```csharp
public static class Native
{
    [PureAxiom]
    public static int Clamp100(int x)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "The result is clamped to 0..100.");
        return Math.Clamp(x, 0, 100);
    }
}

[Verifiable]
public static class Scores
{
    public static int Doubled(int x)
    {
        Spec.Ensures<int>(r => r <= 200, "Twice a clamped score is at most 200.");
        return Native.Clamp100(x) * 2;
    }
}
```

Use it sparingly. Nothing checks that the body meets the contract, so a wrong `[PureAxiom]` makes every proof that uses it worthless. `verifiable-query attest` lists every `[PureAxiom]` in the project so reviewers can see them all.

- A variable passed as an `out` or `ref` argument to a `[PureAxiom]` method holds an unknown value of its type after the call.
- `[PureAxiom]` members export their `Spec.Requires` and `Spec.Ensures` to other assemblies, never their body.
- Adding `[PureAxiom]` to a locked method changes its lock hash (`VER405`).

## Code the runtime runs with no call

A module initializer runs before any other code of its assembly, and a finalizer runs when an object is collected. No call site can check either one. In a project with `[Verifiable]` code these are errors (`VER006`):

- a module initializer that is not proved;
- a finalizer that is not proved, its own or inherited, on a `[Verifiable]` class.

A library with no `[Verifiable]` code gets the module initializer error too when its build is recorded as checked and a source generator added the initializer: other assemblies would believe the record.

The fix is to make the method `[Verifiable]`. `[PureAxiom]` trusts one you have checked by hand. `[Unverifiable]` is not enough: it only says that nothing checked it. The finalizer of any other type is [outside what a proof claims](../trusted-core.md).

A source generator or a package can add a module initializer to your project that you cannot edit. Trust it by name, as `Namespace.Type.Method`, and say why. A name that matches no module initializer is an error, so the mark cannot outlive what it trusts. A test package that registers your tests at startup:

```csharp
[assembly: TrustedModuleInitializer("MyTests.TestRegistration.Register", "Written by the test package: it only adds tests to the runner's list.")]

[Verifiable]
public static class Totals
{
    public static int One()
    {
        Spec.Ensures<int>(r => r == 1, "One.");
        return 1;
    }
}

internal static class TestRegistration
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    public static void Register() { }
}
```

A logging package that sets up its sink at startup:

```csharp
[assembly: TrustedModuleInitializer("MyApp.LoggingBootstrap.Start", "Written by the logging package: it catches its own setup errors.")]

[Verifiable]
public static class Fees
{
    public static int Flat()
    {
        Spec.Ensures<int>(r => r == 5, "The flat fee.");
        return 5;
    }
}

internal static class LoggingBootstrap
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    public static void Start() { }
}
```

## Compiler-written members

Only members the compiler writes itself are left out of verification: a record's own `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `Deconstruct`, `==` / `!=` and copy constructor.

A method you write is checked whatever its name. A hand-written `Equals`, `ToString` or `Deconstruct` on a `[Verifiable]` record must pass the gatekeeper and prove its contracts like any other.

## Generated code

Looking generated does not take code out of verification. A file named `*.g.cs` or headed `// <auto-generated/>` is checked like any other.

Only two things are left out:

1. **The Verifiable generators' own output.** These are the files Roslyn puts under `Verifiable.Generators/Verifiable.Generators.<Generator>/` (such as `*.Refined.g.cs` or `*.ValueTable.g.cs`) that start with the generators' marker line, which holds a hash of the file's text. They are not analysed; callers rely on their contracts. A hand-written file at such a path, or generated code copied there and edited, has no matching marker and is analysed.
2. **Code a tool marked `[GeneratedCode]`.** `[assembly: Verifiable]` does not cover it (the Regex and System.Text.Json generators' output, a test SDK's entry point). That code stays unverified, so verified code cannot call it (`VER006`). Put `[Verifiable]` on such a type to verify it.

A `[GeneratedRegex]` member's generated body is modelled as the regex.

## Adopting step by step: `[VerifiableCandidate]`

Flipping `[Verifiable]` onto an older service raises too many errors at once. Do it in three steps.

**1. Mark the code `[VerifiableCandidate]`** (assembly, class or method). Every `VER001`–`VER006` rule is reported as a **warning**, so the build still passes.

```csharp
[VerifiableCandidate]
public static class OrderService
{
    public static DateTime Stamp() => DateTime.UtcNow;   // VER004, as a warning
}
```

**2. Fix the warnings.** The code fixes in the package help:

| Rule | Code fix |
| --- | --- |
| `VER001`, `VER002` | Freeze mutable classes and collections into `readonly record struct` and `Immutable*` collections. |
| `VER004` | Hoist an eager clock or GUID read in a private method into a parameter, when all callers can be updated safely in the same document. For public APIs, optional parameters, or reads inside a loop or lambda, move the read to the calling shell by hand. |
| `VER005` | Convert `throw` statements into `Result<T, TError>` returns. |
| `VER006` | Split I/O at the edges from pure logic in the middle (the "sandwich" split). |
| `VER301` | Split a long contract into several calls. |
| `VER101` (no `Spec.Decreases`) | Add a termination measure to a loop or recursive method, or a placeholder to fill in. |
| `VER102` (`Overflow`) | Add `Spec.Requires` bounds that make a sum, difference or product of parameters fit. |

A caution for `VER004`: if a loop creates one GUID per item, keep that allocation per item. Passing one GUID for the whole batch changes the result. Supply one value per item when the original operation ran once per item.

`verifiable-query fix` runs the same fixes from the command line. See the [CLI reference](../reference/cli.md#fix).

**3. Promote `[VerifiableCandidate]` to `[Verifiable]`** when the warnings reach zero. Then add `[TypeAlias<T>]` types and `Spec.*` contracts, and let Z3 prove the core logic.

A contract on `[VerifiableCandidate]` or unmarked code is not proved. It does not count as [clause coverage](spec-traceability.md#clause-ids-and-coverage) either.
