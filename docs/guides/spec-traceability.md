# Spec traceability: clauses, the contract lock, holes and the one-answer check

Use these when a person signs off a written spec and the code is written, or generated, from it. They answer four questions:

| Question | Feature |
| --- | --- |
| Is every spec sentence covered by a proved contract, and nothing invented? | [Clause IDs and coverage](#clause-ids-and-coverage) |
| Did someone weaken a contract to make the proof pass? | [The contract lock](#the-contract-lock) |
| Which bodies are still to be written? | [Holes](#holes-bodies-not-written-yet) |
| Does the contract pin down the answer, or would any body pass? | [The one-answer check](#the-one-answer-check) |

None of them changes a proof. A project that uses none of them sees no difference.

## Clause IDs and coverage

Give each spec sentence ("clause") an ID such as `C1`, and tag the code that came from it.

```csharp
[TypeAlias<decimal>("Prices are never negative.", Clause = "C1")]
public readonly partial record struct Price
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1_000_000m;
}

[Clause("C2")]
public readonly record struct Booking(int Start, int End);

[Verifiable]
public static class Bookings
{
    public static bool EndsAfterStart(Booking b)
    {
        Spec.Requires(b.Start >= 0 && b.End <= 10_000, "Times stay in range.", clause: Spec.Technical);
        Spec.Ensures<bool>(r => r == (b.End > b.Start), "A booking ends after it starts.", clause: "C3");
        return b.End > b.Start;
    }
}
```

### Where a clause ID goes

| Place | How |
| --- | --- |
| A contract | The optional last argument `clause`, named or positional. All of `Requires`, `RequiresWhen`, `Ensures`, `EnsuresWhen`, `LoopInvariant` and `Decreases` take it. |
| A type rule | The `Clause` property of `[TypeAlias<T>]`, `[Refined<T>]` or `[Invariant]`. |
| A dated rule or migration | The `Clause` property of `[ValueTable]`, `[ValueTable<T>]`, `[EffectiveFrom]` or `[Migration]`. |
| A record's fields | `[Clause("L1")]` on the type, a property, a field or a record's primary-constructor parameter. It may be repeated. |

The ID must be a constant string: a literal or a `const` field.

**`[Clause]` is for definition clauses.** A sentence such as "Every loan has a book and a member" maps to a record's fields, not to a contract. Without `[Clause]` it would stay uncovered (`VER402`). `[Clause]` counts as coverage, appears in the `clauses` report and in the export with kind `definition`, and is part of the contract lock (changing or removing it is `VER405`).

### Technical contracts

Some contracts exist for the proof, not for a spec sentence: a range guard that keeps arithmetic from overflowing, a helper's precondition. Mark one with the constant `Spec.Technical` (`clause: Spec.Technical`, or `Clause = Spec.Technical` on an attribute).

- It stays out of the `VER403` gate.
- It is proved and checked exactly like any other contract.
- It is never a clause ID: it is not matched against the manifest (no `VER401`) and never covers a clause.
- `Spec.LoopInvariant` and `Spec.Decreases` never need a clause at all. They are proof structure, and `VER403` skips them. A clause on them is still allowed and still counts.
- `Spec.Hole(Spec.Technical)` and `[Clause(Spec.Technical)]` are `VER404` errors. A hole is spec work still to do, and a field link has nothing technical about it.

### The manifest

The manifest lists the clauses. It is a file named `verifiable.clauses.json` (the name is matched ignoring case):

```json
{ "clauses": [ { "id": "C1", "text": "Prices are never negative." } ] }
```

- The NuGet package adds `verifiable.clauses.json` from the project folder to `AdditionalFiles` on its own. For a file in another folder, list it yourself: `<AdditionalFiles Include="spec/verifiable.clauses.json" />`.
- IDs must not be empty, must not contain whitespace, and must be unique. They are compared exactly (case-sensitive).
- `text` is optional.

### What the build reports

| Diagnostic | Severity | When |
| --- | --- | --- |
| `VER401` | error | Code names a clause that is not in the manifest. |
| `VER402` | error | A clause in the manifest has no proved construct. |
| `VER403` | warning | A contract, type alias, refinement or invariant in `[Verifiable]` scope has no clause. Loop invariants, termination measures and `Spec.Technical` contracts are not counted. |
| `VER404` | error | An unusable ID (empty, whitespace, not a constant), or a malformed manifest (reported at the file). |

Without a manifest only `VER404` can appear.

**Only proved contracts count as coverage.**

- The contract must be in `[Verifiable]` scope: not on an `[Unverifiable]` or `[VerifiableCandidate]` member, and not in unmarked code. A clause named only by an unproved contract is `VER402`.
- `[TypeAlias]` and `[Refined]` types always count (their generator makes them `[Verifiable]`).
- `[Clause]` always counts: it is a link to a spec sentence, with nothing to prove.
- `[Invariant]` follows the scope of the type it sits on.
- A `[ValueTable]` row counts (the generator proves the table has no gap or overlap).
- An `[EffectiveFrom]` version or a `[Migration]` counts only when its method is in `[Verifiable]` scope.
- A [hole](#holes-bodies-not-written-yet) is a mention, not coverage.

`[ValueTable]`, `[EffectiveFrom]` and `[Migration]` never raise `VER403` when they carry no clause. With a clause, they are checked like `[TypeAlias]`: `VER401` for an unknown ID, `VER404` for an empty one, and `Clause = Spec.Technical` leaves them out of the gate.

**Limits.**

- `VER402` counts constructs in the current project only. A clause covered in another project must be listed only in that project's manifest.
- The Verifiable generators' own output is not counted. Hand-written `*.g.cs` and `<auto-generated>` files are counted like any other.

### The JSON report

Analyzers cannot write files, so the report comes from the CLI:

```bash
verifiable-query clauses <project-or-dir> [--manifest verifiable.clauses.json] [--out clauses.json]
```

It prints:

| Property | Content |
| --- | --- |
| `clauses` | Each clause with its `id`, `text` and `constructs` (`kind`, `symbol`, `because`, `file`, `line`). |
| `unknownClauses` | IDs used in code but not in the manifest. |
| `uncoveredClauses` | Clauses with no proved construct. |
| `unfilledClauses` | Clauses named by a hole. |
| `constructsWithoutClause` | Constructs with no clause. |
| `technical` | The `Spec.Technical` contracts. |
| `unchecked` | Contracts that name a clause but are never proved, so they do not count. |
| `invalidClauses` | Unusable IDs. |

- Construct kinds include `definition` (`[Clause]`), `hole`, `valueTable`, `effectiveFrom` and `migration`.
- Output is sorted by ID, then symbol, then line.
- Without `--manifest` it uses `verifiable.clauses.json` in the project folder if there is one.
- Exit code `0` when every clause is covered and none is unknown or invalid, `1` otherwise, `3` for a load error or a malformed manifest.

## The contract lock

Contracts sit at the top of the method body. Whoever fills in the body edits the same method that holds the spec. The contract lock stops them weakening a contract until the proof passes.

The spec pipeline records a hash of each member's contract in `verifiable.lock.json`. The build fails if a locked contract later changes.

```json
{
  "version": 3,
  "locked": [
    { "symbol": "M:Bookings.Schedule.Book(Bookings.Schedule,Bookings.Booking)", "hash": "sha256:9f2c...", "clause": "C3" }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `version` | `3`. |
| `symbol` | The member's documentation comment ID. |
| `hash` | `sha256:` and 64 lowercase hex digits. |
| `clause` | Optional. Only used in messages. |

- Keep the entries sorted by symbol.
- The NuGet package adds `verifiable.lock.json` from the project folder to `AdditionalFiles` automatically. The file is matched by name.
- Without a lock file nothing is checked.
- A project has one lock. If two or more `AdditionalFiles` have that name, each is a `VER407` and none is used, so a second (for example empty) lock cannot stand in for the real one. Merge them into one file.

### Writing and checking the lock

```bash
verifiable-query lock <project-or-dir> [--out verifiable.lock.json] [--symbols <pattern>]
verifiable-query lock <project-or-dir> --check [--out verifiable.lock.json] [--symbols <pattern>]
```

- Without `--check` it writes the lock for every member that has a contract. The output is sorted and deterministic, with the same hashes the analyzer computes.
- `--symbols` (a documentation ID or display name, `*` as wildcard, repeatable) refreshes only the matching entries and keeps the rest.
- `--check` compares without writing. It lists `changed`, `missing` and `unlocked` members. Its status is `refuted` (exit `1`) on any change or missing member. `unlocked` lists contracts not in the lock and is informational.
- Exit `3` for a load error, a missing lock with `--check`, or a malformed lock.

The JSON is described in the [CLI reference](../reference/cli.md#lock).

### What the build reports

| Diagnostic | When |
| --- | --- |
| `VER405` | A locked contract changed. The message names the member and clause, shows the expected and actual hash, and points at the contract block. |
| `VER406` | A locked member no longer exists. It points at the lock entry. |
| `VER407` | The lock file is malformed (bad JSON, duplicate symbol, bad hash, bad version), is a format 1 or 2 lock, or is one of several lock files. |

Changing a parameter type or adding a parameter changes the documentation ID. When exactly one other overload of that name exists, the build reports a changed contract (`VER405`). Otherwise the member counts as missing (`VER406`).

### What is hashed

The syntax is stripped of comments and whitespace and re-spaced. Reformatting or editing comments never breaks the lock. Any token change does.

Which calls are `Spec.*` calls, and which attributes are `[TypeAlias]`, `[Refined]`, `[Invariant]` or `[Clause]`, is decided by what they bind to, as the prover decides it. So `Requires(...)` under `using static Verifiable.Contracts.Spec;`, `S.Requires(...)` under `using S = Verifiable.Contracts.Spec;`, and an attribute used through a using alias are all part of the contract.

| Locked member | What its hash covers |
| --- | --- |
| A method, constructor or operator | Return type; type parameters and constraints; the full parameter list (names, types, defaults); every `Spec.*` call in the leading contract block, in order (condition, `because`, `clause`); `[TypeAlias]`, `[Refined]` and `[Invariant]` attributes (`Clause = Spec.Technical` included). A method marked `[Invariant]` also contributes its body, because there the body is the predicate. |
| A property or indexer | Its type (and an indexer's parameter list) and the leading contract block of each accessor. |
| A partial method, property or indexer | Both parts. The contract block comes from the part with the body. Attributes and parameter lists come from both, so an `[Invariant]` on the defining part locks the body of the implementing part. |
| A type | Its `[TypeAlias]`, `[Refined]` and `[Invariant]` attributes (predicate, reason, `Clause`); the `IsValid` method of an alias or refinement; members marked `[Invariant]`, across all parts of a partial type; `[Clause]` attributes on the type, on its record parameters and on its fields. On a property, `[Clause]` is part of the property's hash. |

A contract also means what the code it names means. So the hash covers that too:

- **Attributes that change whether and how the member is checked.** Every `Verifiable.Contracts` attribute on it (`[PureAxiom]`, `[Unverifiable]`, `[AnyValidResult]`, `[CheckedArithmetic]`, `[UncheckedArithmetic]`, `[Verifiable]`, ...). Also `[Verifiable]`, `[Unverifiable]`, `[VerifiableCandidate]`, `[CheckedArithmetic]`, `[UncheckedArithmetic]` and `[GeneratedCode]` on it, on its containing types and on the assembly.
- **Every method, operator, property or constructor of the project that the contract refers to**, followed transitively (with a cycle and depth guard): its signature, its own contract block and attributes, and the body the prover expands into the contract. That body is an expression body, a body that is the contract block and one `return`, or a getter that is one expression (for an indexer, also a getter that is its contract block and one `return`). A helper with a longer body is used through its contract only, so that body stays free.
- **Values.** The value of each `const` field and enum member reached; the members and values of each enum used (as a value or a parameter type); the initializer of each `static readonly` field (a `Regex` pattern); the `[ValueTable]` rows behind a generated `For` lookup.
- **The rules of every type of the project the contract uses.** The prover assumes them of the parameters and the receiver and checks them of the result. This covers the parameter, return and receiver types (of the member and of each helper), types named in the contract, and the element types of arrays, tuples, `Nullable<T>`, collections and other generic types. A type's rules are what its own entry hashes, plus the helpers they call. The walk goes on through its base type and the types of its fields and properties, with a cycle guard.

Consequences:

- Making a helper `=> true`, raising a limit constant, weakening the `IsValid` of a parameter's type, or adding `[PureAxiom]` or `[GeneratedCode]` to the locked method is `VER405`.
- A type with no rules adds nothing. A plain record can gain a field freely. Giving it an `[Invariant]` changes the hash of every contract that uses it.
- A type with a contract of its own (an alias, a refinement, an invariant) is also locked as its own entry. Editing its rules reports that entry and each locked member that uses it.
- The method body after the contract block stays free, including `Spec.LoopInvariant` and `Spec.Decreases`.

Not followed:

- Members that exist only in generated files, and attributes applied there (the CLI and the build may run different generators).
- Members of other assemblies.

### Older locks

Each format's hashes cover more than the one before, so hashes of different formats cannot be compared.

| Format | Added to the hash |
| --- | --- |
| 2 | Helpers, constants and checking attributes. |
| 3 | The rules of the types a contract uses, `[GeneratedCode]`, indexers, both parts of a partial member, and `Spec` calls and constraint attributes written through `using static` or a using alias. |

A format 1 or 2 lock gives one `VER407` (and exit `3` from `lock --check` or `lock --symbols`) instead of a `VER405` for every entry. Check that the locked contracts and the helpers they use are still the approved ones. Then rewrite the whole file with `verifiable-query lock <project>`.

### Limits

- The lock is only as strong as who can write it. Keep `verifiable.lock.json` out of the body author's reach, for example with a CODEOWNERS rule.
- The CLI lists members in every source file except the Verifiable generators' own output. A hand-written `*.g.cs` or `<auto-generated>` file is not skipped.

## Holes: bodies not written yet

A hole marks a body that is still to be written. `throw new NotImplementedException()` breaks the no-throw rule, and an empty body gives a misleading proof failure. A hole does neither.

```csharp
[Verifiable]
public static class Pricing
{
    public static int Discounted(int price, int percent)
    {
        Spec.Requires(price >= 0 && price <= 1_000_000, "Prices are bounded.");
        Spec.Requires(percent >= 0 && percent <= 100, "A discount is 0 to 100 percent.");
        Spec.Ensures<int>(r => r >= 0 && r <= price, "A discount never raises the price.", clause: "C3");

        return Spec.Hole<int>("C3");   // VER408 until the body is written
    }
}
```

A `void` method uses the statement form, `Spec.Hole("C3");`. The `clause` argument is optional, must be a constant, and is checked like any other clause ID (`VER401`, `VER404`).

- **It compiles, and fails the build.** Every hole is a `VER408` error, in Debug and Release alike. At run time `Spec.Hole` throws `InvalidOperationException("Unfilled Spec.Hole for clause C3")`. The analyzer does not report `VER005` for it.
- **It is never proved.** A method that contains a hole is skipped by the prover. None of its contracts is checked and nothing is reported as proved. `verifiable-query ask` on it is an error (exit `3`), not a proof. Callers of the method still use its contract as usual.
- **A hole is a mention, not coverage.** It does not satisfy `VER402`. In the `clauses` report it appears as a construct of kind `hole`, and its clause is listed in `unfilledClauses`.

### The work list

```bash
verifiable-query holes <project-or-dir> [--manifest <path>] [--out <file>]
```

It lists every hole in file and line order. Status `refuted` (exit `1`) if there is any hole, `proved` (`0`) if none, `3` for a load error. Each record:

```json
{"rule":"VER408","symbol":"M:Bookings.Schedule.Book(Bookings.Schedule,Bookings.Booking)","signature":"public static Result<Schedule, BookingError> Book(Schedule s, Booking b)","file":"Bookings.cs","line":12,"clause":"C3","clauseText":"A booking never overlaps an existing one.","contracts":[{"kind":"Ensures","text":"Spec.Ensures<...>(r => ..., \"No double booking.\", clause: \"C3\")","because":"No double booking.","clause":"C3"}]}
```

- `symbol` is the documentation ID.
- `clause` and `clauseText` are `null` when the hole has no clause or there is no manifest.
- `contracts` are the `Spec.*` calls in the method's leading contract block, in order.
- With `VERIFIABLE_AGENT=1`, each `VER408` build message ends with the same record on one line inside `<verifiable-hole>...</verifiable-hole>`.

To fill a hole, an agent can fetch everything it needs with [`verifiable-query pack`](../agents.md#context-packs-pack).

## The one-answer check

A weak contract lets a body pick any answer, and the proof still passes. The one-answer check asks Z3, for each method with a `Spec.Ensures`: is there an input where two different results both meet the contract?

- If not, the contract is **fixed**. Any body that passes is correct.
- If so, it is **open**. The gap goes back to the spec author as a question.

```csharp
[Verifiable]
public static class Slots
{
    // Fixed: only one result meets the contract.
    public static int Next(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "Slots are 0 to 999.");
        Spec.Ensures<int>(r => r == n + 1, "The next slot follows this one.");
        return n + 1;
    }

    // Open on purpose: any later slot will do.
    [AnyValidResult("Any free slot is fine; the caller does not care which.")]
    public static int PickSlot(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "Slots are 0 to 999.");
        Spec.Ensures<int>(r => r > n, "The picked slot is later.");
        return n + 1;
    }
}
```

### From the CLI

```bash
verifiable-query one-answer <project-or-dir> [--out report.json] [--symbol pattern] [--timeout ms]
```

Each method gets a `status`:

| `status` | Meaning |
| --- | --- |
| `fixed` | One answer for every input. |
| `open` | Not fixed. `input` gives the parameter values and `results` the two different results that both meet the contract. |
| `openAllowed` | Open, but the method is marked `[AnyValidResult("why")]`. `reason` is the text. `input` and `results` are still shown. |
| `inconclusive` | Z3 timed out, the result type cannot be compared, or the result holds a collection whose difference may not be real. `reason` says which. `input` and `results` are shown when a difference was found. |
| `noContract` | No `Spec.Ensures` on the result, so there is nothing to check. Void methods are skipped. |

- `clauses` lists the clause IDs on the method's `Spec.Ensures`.
- `--symbol` takes a substring of `Type.Method` or a `*` glob.
- Exit `0` when no method is open and unmarked, `1` when one is, `3` for a load or compile error. An `inconclusive` method does not change the exit code.

### In the build

The check can be slow, so it is off by default.

```xml
<PropertyGroup>
  <VerifiableRequireOneAnswer>true</VerifiableRequireOneAnswer>
</PropertyGroup>
```

With it on, the build runs the check for each `[Verifiable]` method with a `Spec.Ensures`:

| Result | Diagnostic |
| --- | --- |
| An unmarked open method | `VER410` (error, with the counterexample) |
| An undecided method | `VER411` (warning) |
| A fixed or marked method | Nothing |

You can also pass it for one build, for example in CI: `dotnet build -p:VerifiableRequireOneAnswer=true`.

### How results are compared

| Result type | Compared by |
| --- | --- |
| Integers, booleans, decimals, strings, records, tuples | Structure. |
| `ImmutableArray`, `ImmutableList`, `ImmutableStack`, `ImmutableQueue` | Length and items in order. Two default arrays are the same. Can be `fixed` or `open`. |
| `ImmutableDictionary` | Keys and values. Can be `fixed`. A difference is reported as `inconclusive`. |
| `ImmutableHashSet` | Members. Can be `fixed`. A difference is reported as `inconclusive`. |
| A collection inside a record or another collection | By reference: `inconclusive`. |
| `Result<T, TError>` | The same answer when both succeed with equal values or both fail with equal errors. |

Why dictionaries and sets are never `open`: the model keeps a set's `Count` apart from its members. A second "result" the solver finds may be one no real dictionary or set could be. `fixed` is still sound for them, so only the `open` verdict is withheld.

Only the return value is checked, not `out` parameters or state.
