# 0013: Recursive data is to be supported

## Decision

Owner's answer of 23 December 2026, recorded on [#328](https://github.com/ptetau/Verifiable.NET/issues/328): support records that hold values of their own type, such as lists and trees. A clear refusal is not enough.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

Trees and linked lists are normal in functional C#. That is the style this tool is for ([0001](0001-a-chosen-subset.md)).

## Example

```csharp
[Verifiable]
public sealed record Node(int Value, Node? Next);

[Verifiable]
public static class Nodes
{
    public static int Second(Node n)
    {
        Spec.Requires(n.Next is not null, "There is a second node.");
        return n.Next!.Value;
    }
}
```

This is correct code. Today it fails with a solver error (`VER103`) that reads like a crash. The same happens when a recursive type has an `[Invariant]`. Simple uses, such as reading `n.Value`, are proved.

## What it rules out

- Closing the work with a better error message only.

A rule about recursive data must hold at every depth. A check that looks a fixed number of levels down is not enough, because a proof assumes the rule all the way.

## What we turned down

- **A clean refusal as the final answer.** It is a fair step on the way, not the goal.

## What it costs

The checks that stop at a fixed depth today need a real argument for any depth.

## Status

Not built. What cannot be proved fails the build, so no false proof is known. The work comes after [#364](https://github.com/ptetau/Verifiable.NET/issues/364).
