# 0018: Some common business rules always prove

## Decision

Owner, 28 December 2026. Asked "Promise that the nine common business rules always prove?", with the options "Yes, promise them" and "No, list them as known limits", the owner picked:

> Yes, promise them

The first option said: "Each rule becomes a test, and a version that fails one isn't released. Needs work on the prover first; six of nine fail in some form today." The nine rules are in the owner's proposal document: https://claude.ai/artifact/UkySAjW5bLUtrwiUZGGfaZ

1. A total equals the sum of its lines.
2. Every item kept by a filter meets its condition.
3. A line is price times quantity.
4. Every item in one list has a match in another.
5. A count equals the number of lines that match.
6. An entry built from two known lines adds up to zero.
7. Every account's balance equals the sum of its own lines.
8. A rule about a list inside a list.
9. A method that calls several proved methods with detailed rules.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

Accepted code can still fail to prove. A user then rewrites correct code with no way to know when it will pass. A published list says what they can rely on.

## What it rules out

- Releasing a version in which one of these does not prove.

## Status

Partly built. Rules 5 and 6 have a test each (`promised-*.cs` in the soundness corpus). Rules 1 to 3 prove in small programs but have no such test yet. The rest fail in some form. The work starts with [#469](https://github.com/ptetau/Verifiable.NET/issues/469).
