# Work that must not be dropped: `[MustConsume]`

Some values stand for work that must happen exactly once: a command that must reach the database, a transaction that must be committed. `[MustConsume]` makes the compiler track them. Dropping one, or using it twice, is `VER007`.

This check does not need `[Verifiable]` or Z3. It works in any code, including the shell.

## Example

```csharp
[MustConsume]
public readonly record struct PendingCommit(int Id);

public static class Store
{
    [ConsumesObligation]
    public static void Commit(PendingCommit pending) { /* write to the database */ }

    public static void Save(bool ok)
    {
        var pending = new PendingCommit(1);
        if (ok)
        {
            Commit(pending);
        }
        // VER007: on the path where ok is false, `pending` is never consumed.
    }
}
```

Every path must end the token's life in one of three ways:

| Way | Example |
| --- | --- |
| Pass it to a `[ConsumesObligation]` method | `Commit(pending);` |
| Return it to the caller | `return pending;` |
| Discard it on purpose, with a reason | `Obligation.Discard(pending, "The user cancelled.");` |

The fixed method:

```csharp
[MustConsume]
public readonly record struct PendingCommit(int Id);

public static class Store
{
    [ConsumesObligation]
    public static void Commit(PendingCommit pending) { /* write to the database */ }

    public static void Save(bool ok)
    {
        var pending = new PendingCommit(1);
        if (ok)
        {
            Commit(pending);
        }
        else
        {
            Obligation.Discard(pending, "The user cancelled.");
        }
    }
}
```

## What is reported

`VER007` is reported for every path that drops, overwrites, double-consumes or discards (`_ = ...`) a `[MustConsume]` value. The banner says which:

| Banner | Meaning |
| --- | --- |
| `UNCONSUMED OBLIGATION` | A token is still live where a path leaves the method. |
| `DROPPED OBLIGATION` | A token was made and never bound, or thrown away. |
| `OBLIGATION ALREADY CONSUMED` | A token was consumed or moved a second time. |
| `OBLIGATION OVERWRITTEN` | A variable holding a live token was assigned a new one. |
| `UNTRACKED OBLIGATION` | A token was put somewhere the analyzer cannot follow. |
| `BORROWED OBLIGATION` | A borrowed token (an `in` parameter) was consumed, moved or returned. |

The check follows:

- `try` / `catch` / `finally`. A `finally` runs on every way out of the `try`, and a `catch` can start after any call in the `try`.
- Loops.
- A second consumption after only some branches consumed the token (`may be consumed more than once`).

## The rules

To keep every token followable, `VER007` only accepts tokens in local variables and parameters.

**Passing a token**

- Pass a token only to a `[ConsumesObligation]` method. Mark your own helper `[ConsumesObligation]` if it takes the token over. A call to any other method that takes the token by value is rejected.
- An `in` (or `ref readonly`) parameter **borrows** the token. The caller still owns it and must consume it afterwards. The method may read it but must not consume, move or return it.
- On a `[ConsumesObligation]` method, an `in` parameter is consumed like a by-value one.
- Lending a fresh token (`Peek(Create())`) drops it.
- A token that a method hands back through an `out` parameter is tracked by the caller.

**Storing a token**

- Do not store a token in an array, tuple, `Nullable<T>`, collection, field or property. Deconstruct a tuple straight into locals, or return it.
- The same goes for any type built from a token: a generic type with a token in its type arguments (`Result<Token, E>`, `Box<Token>`, `List<Token>`, `IEnumerable<Token>`), an array, a nested tuple or a `Task<Token>`. Such a value may be returned (which hands the token inside to the caller), awaited (`var t = await CreateAsync();`) or deconstructed. It may not be kept in a variable or parameter, passed to a method that is not `[ConsumesObligation]`, used as a receiver (`MakeResult().Value`) or dropped (`_ = MakeResult();`).
- A delegate type such as `Func<Token>` makes tokens rather than holding one, so it is not a wrapper.
- A field or auto-property initializer (`static readonly T Shared = new(1);`) is rejected.
- Reading a token out of a field or property of another object (`Commit(holder.Tok)`) is rejected, because each read would hand out the same obligation again. Pass the token itself.
- Reading a plain field of a token (`token.Id`) is fine.
- A property that returns a token is rejected even when only a field of it is read (`Fresh.Id`), because a property may make a new token on every read.

**Converting a token**

- Do not convert a token to `object`, an interface or another type (`object o = token;`, passing it to an `object` or interface parameter, `Keep<object>(token)`). Boxing makes a copy the analyzer cannot follow.
- Unboxing (`(Token)obj`) makes a fresh token, which must be consumed like any other.

**Making a token**

- A token made only to read it (`Create().Id`, `(c ? Create(1) : Create(2)).Id`, `(await CreateAsync()).Id`, `default(Token).Id`) is dropped on the spot.
- `default(Token)` and `new Token(...)` each make a fresh token, which must be consumed like any other.
- `VER007` does not limit where tokens may be made. That is a design choice for the token's author: a non-public constructor limits `new`, though not `default`.

**`using`**

- `using` on a token is a call to its `Dispose` on every way out of the scope.
- If `Dispose` is `[ConsumesObligation]`, the `using` consumes the token. Consuming it again inside the scope is a double consume.
- If `Dispose` is not a sink, the `using` does not consume it and the token must still be consumed.

**Async**

- An async `[ConsumesObligation]` method must have its `Task` awaited or returned. `_ = CommitAsync(token)` is rejected.
- Passing the task to `Task.WhenAll` counts only if the `WhenAll` task is itself awaited or returned (or to `Task.WaitAll`, which blocks).
- `Task.WhenAny` and `Task.WaitAny` wait for just one task, so they do not count.

**Local functions and lambdas**

- A local function that consumes a captured token consumes it at each call. One that consumes it and assigns a new token to the variable leaves the caller holding the new one.
- A recursive local function (directly or through other local functions) must not use a captured token.
- A lambda or anonymous method must not capture a token at all, even to read it. Either may run any number of times (`Func<Token> clone = () => token;` hands out a copy on every call). Pass the token as an argument instead.

**Exceptions**

- A `catch` that carries on normally after an exception is a way out like any other. A token made inside the `try` that is still live where the exception could be thrown is reported, even though the `catch` cannot name it.
- An exception that leaves the method is not checked.

## How much of this is proved

The per-statement rules and the merge of paths are part of the proved kernel. Finding the statements and paths in your code is trusted, not proved. See [The Trusted Core](../trusted-core.md).
