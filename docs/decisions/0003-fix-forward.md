# 0003: Every error shows the way forward

## Decision

Owner, 26 December 2026, when choosing a hard rule with no off switch:

> as always our errors and tooling helps the agent fix forward

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

When the tool refuses code, it also says what to write instead. Where a machine can write it, a quick fix does, both in the editor and through `verifiable-query fix`.

## Why

Verifiable.NET refuses a lot of code on purpose. Refusing is only acceptable if the next step is clear. Many users of the tool are AI agents that work in a loop: build, read the error, change the code, build again. An error with no way forward stops that loop, or pushes the agent to look for a way around the rule.

The strict rules and the help belong together. We can leave out an off switch because the error shows the way in.

## Example

A weak message says only that a call is refused. A good one says:

- what is wrong, in plain words, at the exact place;
- why the rule exists;
- the code to write, with the names from the user's own code.

`VER010` is a working example. It names each reason a type's rule can be skipped, and its quick fix rewrites a short record into the checked form.

## What it rules out

- A new error that only says "not allowed" or "not supported".
- Advice to suppress, weaken or switch off a check.
- A quick fix that changes what the code does without saying so. If it is not sure, it is not offered.

## What we turned down

- **Off switches as the way out.** They are the easy answer to a hard error, and they remove the promise.

## What it costs

A new rule is not finished when it refuses the right code. The message and, where possible, the quick fix are part of the work.

## Status

Partly built. All errors use one layout with a reason and a `Fix:` line, and a number of them have quick fixes. Not every error has one, and no test yet fails for an error with no way forward. The boundary rule ([0002](0002-hard-boundary.md)) must come with such a test.
