# 0014: Sample builds may get up to 10% slower

## Decision

Owner's answer of 23 December 2026, recorded on [#365](https://github.com/ptetau/Verifiable.NET/issues/365): sample builds may get up to 10% slower in total. Measure before and after each stage.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

Stronger checks cost time. Without a number, every small slowdown is argued about, and nobody notices the sum. People run this tool on every build, so a slow one gets switched off.

## Example

A new analyzer makes the ledger sample build 3% slower. That is allowed, and the pull request says so. If the total since the start of the work would pass 10%, stop and ask.

## What it rules out

- Counting 10% for each change. It is the total.
- Making the build faster by checking less.

## What we turned down

Nothing on record. The number is the owner's.

## What it costs

Each stage must be measured.

## Status

Applies to all work on the analyzers and the prover.
