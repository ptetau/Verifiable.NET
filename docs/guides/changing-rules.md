# Rules that change over time

Prices, limits and plan tiers change. Old data must still fit new rules. This page covers the tools for that:

| Need | Tool |
| --- | --- |
| A value that changes on known dates | [`[ValueTable]`](#value-tables-valuetable) |
| A rule whose logic changes on known dates | [`[EffectiveFrom]`](#versions-of-a-rule-effectivefrom) |
| Moving data from an old type to a new one | [`[Migration]`](#proved-migrations-migration) |
| Counting stored records that fail the current rules | [`verifiable-query data`](#check-stored-data-against-the-rules-data) |
| Seeing what a contract change widens, narrows or breaks | [`verifiable-query impact`](#see-what-a-change-breaks-impact) |

## Value tables: `[ValueTable]`

Keep dated values in a table. Most changes then become table edits.

```csharp
[ValueTable<decimal>("2026-01-01", 100, To = "2026-06-30")]
[ValueTable<decimal>("2026-07-01", 120)]
public static partial class NightlyRate { }

[Verifiable]
public static class Quotes
{
    public static decimal PriceFor(DateOnly night)
    {
        Spec.Requires(night >= new DateOnly(2026, 7, 1), "Quotes are for July 2026 onwards.");
        Spec.Ensures<decimal>(r => r == 120m, "From July 2026 a night costs 120.");
        return NightlyRate.For(night);
    }
}
```

- Rows go on a `static partial class`. Each row applies from its date (inclusive) until the next row starts, or until its `To`.
- The generator adds a `[Verifiable]` `For(DateOnly date)` lookup, plus `FirstDayNumber` (and `LastDayNumber` when the last row has a `To`).
- The lookup's contracts give the value for each range, so callers prove against the table. A date before the first row does not meet its precondition.
- `[ValueTable("2026-01-01", 3)]` takes the value's type from the literal (`int`, `long`, `double`, `bool`, `string`). `[ValueTable<decimal>(...)]` sets the type. Use it for `decimal`, since attributes cannot hold decimal literals.

| Diagnostic | Meaning |
| --- | --- |
| `VER204` | A gap between rows. The message names the dates and points at the row. |
| `VER205` | An overlap, or a repeated start date. |
| `VER206` | A table that cannot be read. |

## Versions of a rule: `[EffectiveFrom]`

When the logic changes, not just a value, keep each version as its own method:

```csharp
[Verifiable]
public static partial class Fees
{
    [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
    public static int CleaningV1(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 30, "Stays are 1 to 30 nights.");
        Spec.Ensures<int>(r => r == 50, "Cleaning is a flat 50.");
        return 50;
    }

    [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
    public static int CleaningV2(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 30, "Stays are 1 to 30 nights.");
        Spec.Ensures<int>(r => r == 50 + 5 * nights, "Cleaning is 50 plus 5 a night.");
        return 50 + 5 * nights;
    }

    public static int CleaningInAugust(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 30, "Stays are 1 to 30 nights.");
        Spec.Ensures<int>(r => r == 50 + 5 * nights, "August uses the July rule.");
        return Cleaning(new DateOnly(2026, 8, 1), nights);
    }
}
```

- Each version is an ordinary method, proved on its own.
- The generator writes a dispatcher `Cleaning(DateOnly asOf, ...)` that calls the version in force.
- The dispatcher's contract is what callers prove against:
  - It requires a date on or after the first version. Before that no version applies, so such a call is rejected.
  - It repeats each version's leading `Spec.Requires` / `Spec.RequiresWhen` and its postconditions, guarded by that version's dates. A call on 2026-08-01 must meet the 2026-07-01 version's preconditions and may use its postconditions.
  - The versions' parameters are renamed to the dispatcher's, which are the first version's names.
- `VER207` is reported for: repeated dates, differing signatures, `ref` / `out` / `in` parameters, a class that is not partial, a generic version, or a version contract that reads a local variable (it cannot be repeated on the dispatcher).

## What is trusted

The bodies of `For` and of the dispatcher are generated and not analysed. They are trusted to meet the contracts the generator writes for them: the dispatcher calls exactly the version whose dates hold, so its contract holds when the versions are proved. See [The Trusted Core](../trusted-core.md).

Their contracts are exported to other assemblies like any other. A caller in another assembly is held to the same date preconditions and may rely on the same postconditions.

For clause IDs on tables, versions and migrations, see [Spec traceability](spec-traceability.md#what-the-build-reports).

## Proved migrations: `[Migration]`

`[MapTo]` handles one-to-one projections. Splitting a type, or merging two, needs a mapping that cannot silently drop a case.

```csharp
[Verifiable]
public sealed partial record OldStay
{
    public OldStay(int nights, int guests, string notes)
    {
        Nights = nights;
        Guests = guests;
        Notes = notes;
        VerifiableEntry.Built(this);
    }

    public int Nights { get; }
    public int Guests { get; }
    public string Notes { get; }

    [Invariant("Old stays were 1 to 30 nights with 1 to 8 guests.")]
    public bool IsValid => Nights >= 1 && Nights <= 30 && Guests >= 1 && Guests <= 8;
}

public sealed record OldGuest(string Name, int Age);

[Verifiable]
public sealed partial record NewStay
{
    public NewStay(int nights, int guests)
    {
        Nights = nights;
        Guests = guests;
        VerifiableEntry.Built(this);
    }

    public int Nights { get; }
    public int Guests { get; }

    [Invariant("Stays are now 1 to 14 nights.")]
    public bool IsValid => Nights >= 1 && Nights <= 14 && Guests >= 1;
}

[Verifiable]
public static class Migrations
{
    [Migration(Drops = new[] { "stay.Notes", "guest.Name" })]
    public static NewStay Merge(OldStay stay, OldGuest guest) =>
        new NewStay(stay.Nights > 14 ? 14 : stay.Nights, guest.Age >= 18 ? stay.Guests : 1);
}
```

The prover assumes every invariant of the old values and checks every invariant of the new one. A mapping that breaks a new invariant fails as `VER102` (obligation `TypeInvariant`) with an old value as the counterexample.

| Diagnostic | Rule |
| --- | --- |
| `VER112` | A migration must be static, in `[Verifiable]` code, and return the new type for every input: not nullable, not `Result`. |
| `VER112` | A migration may assume only the old types' rules. A `Spec.Requires`, a `Spec.RequiresWhen` or `[NonDefault]` on a parameter is not allowed: old values outside the precondition would have no proved mapping. Handle them in the body instead (`old.Nights > 14 ? 14 : old.Nights`). `Spec.Ensures` is fine. |
| `VER113` | Every stored field of an old type (record parameters and auto-properties) must be read or named in `Drops`. |
| `VER114` | A `Drops` entry that does not exist, or that the mapping reads. |

`Drops` entries are `"Field"`, or `"parameter.Field"` in a merge.

**What counts as reading a field:**

- `old.Field` in the body, outside contracts. A field mentioned only in a `Spec.*` contract or `nameof` is not read.
- Passing the whole old value to a helper counts the fields that helper reads. This is followed through helpers that are non-virtual methods with a body in the same project and take the same type.
- Any other use of the whole value (a local copy, `with`, a parameter of another type, a method in another assembly) counts as reading none of it. Those fields must be listed in `Drops`.

## Check stored data against the rules: `data`

Before a narrowing change ships, find out how many stored records fail, and which rule they fail.

```bash
verifiable-query data --project App.csproj --type Booking --rows bookings.csv --format json
verifiable-query data --project App.csproj --type Booking --sql "select * from bookings" --connection "Data Source=app.db" --format json
verifiable-query data --project App.csproj --type Nights --rows nights.json --format json
```

- The project is compiled in memory and its real `IsValid` and `[Invariant]` code runs. The check is exactly what the code enforces.
- Rows come from CSV (a header row; quoted fields), a JSON array (of objects, or of plain values for a constrained type), or a SQLite query.
- A record is built from the columns that match its constructor's parameters (case-insensitive). Other columns are assigned to matching settable or `init` properties after construction. A column that matches neither is an input error (exit `3`) that names it.
- An enum value that is not a declared member (or, for `[Flags]`, a combination of declared flags) fails the row as a `conversion`.
- Constrained-type columns are checked with their own `IsValid`. A row's invariants are checked only once its fields are valid.
- The result gives `rows`, `failedRows`, and per rule: `kind` (`isValid`, `invariant`, `conversion`), `clause`, `reason`, `failures` and up to five sample rows.
- Exit `1` when any row fails.

## See what a change breaks: `impact`

After a spec change, people need to know what broke and why. `impact` compares two [contract exports](../reference/contract-export.md).

```bash
verifiable-query export App.csproj --out before.export.json            # before the change
verifiable-query impact --old before.export.json --project App.csproj --format json
verifiable-query impact --old before.export.json --new after.export.json --format json
```

Contracts are paired by symbol and kind, and by clause where that is unambiguous. Each change is one of:

| Change | Meaning |
| --- | --- |
| `added`, `removed` | The contract is new, or gone. |
| `widened` | The old rule implies the new one. It accepts more. Code that relied on the old limit may break. |
| `narrowed` | The new rule implies the old one. It accepts less. Old data may break. |
| `equivalent` | Both. |
| `changed` | Neither. |
| `unknown` | Not compared; a `note` says why. Integer division, calls other than single-expression helpers, quantifiers and non-numeric values are not compared yet. They are reported, never guessed. |

Z3 decides `widened`, `narrowed`, `equivalent` and `changed`.

**Impact compares meaning, not just text.** The export lists what each contract depends on: the values of source constants it names, the bodies of the helpers it calls, and the rows of the value tables it looks up.

- Constants and single-expression helpers are read by their values. `MaxNights` going from 30 to 14 is `narrowed`, although the contract text is unchanged.
- For a multi-statement helper or a value table, a contract whose text is unchanged but whose dependency changed is reported as `changed` (or `unknown`) with a `note` naming the dependency. It is never skipped.
- The name of the result parameter does not matter. `r => r >= 0` and `price => price >= 0` are `equivalent`, and with the same text otherwise, not reported at all.

**Broken proofs.** Given the new sources (`--project` or `--file`), `brokenProofs` lists every proof that now fails. Each lists the changed contracts it `dependsOn`: its own, its callees', and the rules of the types it uses. File paths are relative to the project. Exit `1` when any proof broke.
