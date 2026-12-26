# 0011: Startup code and finalizers

## Decision

Startup code, owner's answer of 23 December 2026, recorded on [#330](https://github.com/ptetau/Verifiable.NET/issues/330): code that runs when an assembly loads, and is not proved, is an error in a project with verified code. The author can opt out by naming it as trusted in the source.

Finalizers, owner, 23 December 2026:

> Verified types only

So a `[Verifiable]` class with an unproved finalizer is an error. A finalizer on any other class is outside what a proof promises.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

The runtime runs this code by itself. No call to it appears in the program, so no proof about calls can cover it.

- **Startup code** (a module initializer) runs before everything else in the assembly. It can throw, or change what the proved code reads.
- **A finalizer** runs on its own thread. If it throws, the process stops. It cannot make a proved method return a wrong answer.

That difference is why the two rules differ.

## Example

A test package adds its own module initializer. The project names it:

```csharp
[assembly: TrustedModuleInitializer("MyTests.TestRegistration.Register", "Written by the test package: it only adds tests to the runner's list.")]
```

The mark is visible in the source, has a reason, and is listed in the release report (`verifiable-query attest`).

## What it rules out

- Ignoring unproved startup code with no mark in the source.
- Errors about finalizers on classes that nobody asked to verify.

## What we turned down

- **An error for every unproved finalizer in the project.** It catches more, but people would have to mark ordinary code, and finalizers in packages would still get through.

## What it costs

A class outside the verified code can still stop the program from its finalizer. The documents say so.

## Status

Built (`VER006`). See [Code the runtime runs with no call](../guides/scope-and-adoption.md#code-the-runtime-runs-with-no-call).
