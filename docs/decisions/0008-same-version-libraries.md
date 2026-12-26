# 0008: Another assembly counts as verified only with the exact same version

## Decision

Owner, 21 December 2026:

> my thoughts are that if it's verified in another assembly we can consider it verified. but the verifiable version must be the same version

On 23 December 2026 the owner confirmed what "same version" means: the exact package version, pre-release label included.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

A library carries a record that says "this code was proved". The record is only as good as the tool that wrote it. An older version may have had a bug, or may have checked less. If two versions trust each other, a hole that was fixed in one comes back through the other.

## Example

`Billing.dll` was verified with version 1.4.0. A project on 1.4.1 uses it. Each use of its code is an error that names both versions, and says to rebuild the library.

## What it rules out

- Trust between "compatible" versions, or by a version range.
- A setting that accepts a record from another version.

## What we turned down

- **Comparing only the version of the trusted core.** Fewer rebuilds, but somebody has to judge each time whether a change matters.

## What it costs

All verified libraries in a solution move to a new version together.

## Status

Built. The checked-build format number stays as a second guard, because two local builds can share a version text. See [Same Verifiable version](../guides/cross-assembly.md#same-verifiable-version).
