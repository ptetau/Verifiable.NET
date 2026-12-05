# Contract export format

`verifiable-query export` writes every contract, type rule and invariant of a project as one stable JSON document. Tools outside C# (SQL `CHECK` generation, UI messages, change-impact comparison) read that document. They do not need to parse C#.

```bash
verifiable-query export <project-or-dir> [--out contracts.json] [--limit n] [--offset n | --cursor c]
verifiable-query export --project App.csproj | --file File.cs [...]
```

- It reads the sources and does not run the prover.
- It prints at most `--limit` entries (default 50, at most 1000), with `page.nextCursor` for the next page.
- `--out` writes **every** entry, unpaged, to a file.
- Exit code `0`, or `3` for a load error.
- The same source gives the same bytes every time: UTF-8 without a byte order mark, LF line breaks, fixed property order, two-space indent, no timestamps. File paths are relative to the project folder (the current folder for `--file`), with `/`.
- Only the Verifiable generators' own output is skipped. A hand-written `*.g.cs` file is exported like any other.

The format is **`verifiable-query/export@1`**, described by [`export.v1.schema.json`](../schemas/export.v1.schema.json). A change that breaks readers gets a new version (`export@2`). Adding an optional property does not.

## The document

```json
{
  "schema": "verifiable-query/export@1", "command": "export", "status": "proved", "exitCode": 0, "file": null,
  "contracts": [
    {
      "symbol": "Rates.Price(Stay)", "kind": "requires", "clause": "C2", "reason": "Stays are short.",
      "text": "Spec.Requires(s.Nights >= 1 && s.Nights <= 30, \"Stays are short.\", clause: \"C2\")",
      "result": null, "guard": null,
      "expr": { "op": "and", "type": "bool", "left": { "op": "ge", "...": "..." }, "right": { "op": "le", "...": "..." } },
      "file": "Rates.cs", "line": 21
    }
  ],
  "page": { "offset": 0, "limit": 50, "returned": 1, "total": 1, "nextCursor": null }
}
```

## Entries

`contracts` is sorted by `symbol`, then `file`, `line` and `kind`.

| Property | Content |
| --- | --- |
| `symbol` | `Type.Member(param types)` for a method contract, `Type` for a type rule, `Type.Member` for an invariant. |
| `kind` | See the table below. |
| `clause` | The clause ID, or `null`. |
| `reason` | The `because` or description text, or `null`. |
| `text` | The contract as written, on one line. |
| `result` | The name an `Ensures` lambda gives the return value, or `null`. |
| `guard` | See below, or `null`. |
| `expr` | The expression tree. |
| `file`, `line` | Where it is (1-based line). |
| `dependencies` | Optional. See [Dependencies](#dependencies). |

| `kind` | `expr` is | `guard` is |
| --- | --- | --- |
| `requires`, `ensures` | The condition. For `Ensures<T>(r => ...)` it is the lambda body, with `r` as `result`. | The condition of `RequiresWhen` / `EnsuresWhen`, else `null`. |
| `loopInvariant` | The invariant condition. | `null` |
| `decreases` | The measure (an integer expression). | `null` |
| `invariant` | The body of the `[Invariant]` method or property. | `null` |
| `typeAlias`, `refined` | The body of the type's `IsValid(T value)`. | `null` |
| `definition` | `null`. It is a `[Clause]` link on a type, property, field or record parameter, with no predicate. | `null` |

## Dependencies

A contract whose meaning depends on more than its text has a `dependencies` array (left out when empty):

| Entry | For |
| --- | --- |
| `{kind: "constant", name, type, value}` | A source constant the contract names. |
| `{kind: "helper", name, params, text, body, dependencies}` | A helper it calls. `body` is the expression tree when the helper is a single expression, else `null`. |
| `{kind: "valueTable", name, text}` | A `[ValueTable]` lookup. `text` is the rows. |

`verifiable-query impact` uses them to compare what contracts mean, not only what they say.

## Expression nodes

Every node is an object `{"op": ..., "type": ...}`. `type` is the C# type of its value.

| `op` | Properties | Meaning |
| --- | --- | --- |
| `and`, `or`, `eq`, `ne`, `lt`, `le`, `gt`, `ge`, `add`, `sub`, `mul`, `div`, `mod`, `bitAnd`, `bitOr`, `xor`, `coalesce`, `implies` | `left`, `right` | Binary operators. `implies` is `Spec.Implies`. |
| `not`, `neg` | `operand` | `!x`, `-x` |
| `isNull`, `notNull` | `operand` | `x is null`, `x is not null` |
| `cast` | `operand` | `(T)x`. `type` is the target type. |
| `cond` | `test`, `then`, `else` | `a ? b : c` |
| `forall`, `exists`, `sum` | `variable`, `from`, `to`, `body` | `Spec.ForAll(from, to, variable => body)`, `Spec.Exists`, `Spec.Sum`. `from` is inclusive, `to` exclusive. |
| `lambda` | `variable`, `body` | `x => body`, such as the predicate of `items.Count(x => ...)`. |
| `member` | `name`, `target` | `target.Name` |
| `index` | `target`, `index` | `xs[i]` |
| `call` | `method` (`Type.Name`), `target` (instance calls, else `null`), `args` | A method call. |
| `const` | `value` | A literal, as text (`"0"`, `"true"`, `"null"`). |
| `param`, `local`, `result`, `name` | `name` | A parameter, a local, the return value, or any other name. |
| `static` | `name` | `Type.Member`, such as `int.MaxValue`. |
| `csharp` | `text` | A form with no node yet, kept as source text on one line. Nothing is ever dropped. |

Patterns become ordinary predicates. `value is { Length: >= 1 and <= 100 }` is `and(notNull(value), and(ge(Length, 1), le(Length, 100)))`.

## The same trees in the cross-assembly metadata

The `[assembly: VerifiableContractMetadata(...)]` attributes that a library carries (see [Cross-assembly contracts](../guides/cross-assembly.md)) have a property `ExprTree` with the same expression tree, as compact JSON, for each exported contract. Both come from one builder, so they cannot drift.

- The attribute keeps its C# `Expression`, which the prover reads. `ExprTree` is for other tools.
- In the metadata the `When` forms are one `implies` node. The export keeps `guard` separate.
- `Body` entries (a helper's definition) appear only in the metadata.
- `[MapTo]` metadata has no `ExprTree`.
