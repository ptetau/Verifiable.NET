# The codescore metrics

Each metric is for one function. The metrics follow the BAML `codequality` command, which uses
SonarSource, McCabe and PMD. The scorer in `build/quality/codescore/` reads C# with Roslyn, the
parser of the compiler, so it reads the code as the build does. The metrics show code to read
again. They are not a score to make lower: a split of one method into many small methods lowers
each number, and does not make the code easier to read.

## What a function is

A method, constructor, destructor, operator, accessor with a body, expression-bodied property or
indexer, local function, a field or property initializer that holds a lambda, and the top-level
statements of a file. A local function has its own row, and its code does not count in the
method around it. A lambda counts in the function that holds it.

## Per function

| Metric | What it counts |
|---|---|
| `cognitive` | The effort to read the function (SonarSource, Campbell 2017). See the rules below. |
| `cyclomatic` | 1, plus 1 for each `if`, loop, `catch`, ternary, `&&`, `\|\|`, `??`, `?.`, `and` or `or` pattern, `case` label and `switch` expression arm after the first of its `switch`, and `when` guard. |
| `npath` | The number of paths through the function, without loops (Nejmeh 1988, PMD rules). See the rules below. The count has no upper limit. |
| `nesting` | The deepest stack of `if`, loop, `catch`, `switch`, ternary and lambda. |
| `exits` | 1 for the normal end, plus each `return` and `throw`. A `return` in a lambda does not count. |
| `lines` | The lines with code, from the first line of the function to its last. Blank and comment lines do not count. |
| `params` | The parameter count. A `params` array is one parameter. |
| `fan_out` | The number of different calls that the function makes. `nameof` and a call to the function itself do not count. |
| `fan_in` | Only in the map. The number of different scored functions that call this function. An estimate: see below. |

## Cognitive complexity

- **Structures:** `+1 + N` for each `if`, loop, `catch`, `switch` and ternary. N is the nesting
  level of the structure. All of the structure is one level deeper, its condition too.
- **Branches:** `+1` for each `else` and each `else if`. The nesting level does not increase these.
- **Boolean operators:** `+1` for each run of the same operator. `a && b && c` gives 1 and
  `a && b || c` gives 2. An operator continues a run when its left operand, read through
  parentheses, is the same operator. The `and` and `or` of a pattern count in the same way.
- **Recursion:** `+1` for each direct call of the function to itself: `F(…)`, `this.F(…)` or
  `Type.F(…)`, where the argument count fits and no other overload in the file fits.
- **Free:** `break`, `continue`, `goto`, `finally`, `using`, `lock`, `??` and `?.`. A `switch`
  gives `+1 + N` one time, for all of its arms.
- **Nesting only:** a lambda increases N for the code in it, and gives no point.

These are the rules of Sonar rule S3776, with two differences on purpose: a local function is its
own row here (Sonar counts it in the method around it), and a `foreach` that deconstructs its
item (`foreach (var (a, b) in …)`) counts here (Sonar 10 does not count it).

## NPath

- Statements in a sequence multiply. A simple statement gives 1. Each ternary in it multiplies by
  2 plus its boolean operators, each `switch` expression by its arm count (plus 1 with no discard
  arm), and each block lambda by the paths of its body.
- `if`: the paths of the `then` block, plus the paths of the `else` block (1 when there is no
  `else`), plus the boolean operators in the condition.
- Loop: the paths of the body, plus 1, plus the boolean operators in the condition.
- `try`: the paths of the body plus the paths of each `catch`, then multiplied by the paths of the
  `finally` block.
- `switch`: the sum of the paths of each section, plus 1 when there is no `default`.
- `using`, `lock`, `checked`, `unsafe`, `fixed` and a labeled statement: the paths of the body.

## Fan-in

The scorer does not compile the code, so it links a call to a method by name. `F()` and
`this.F()` link to the methods `F` of the same type whose parameter count fits. `X.F()` links to
the methods `F` of a type `X`. A call on any other object, for example `items.Get()`, links to no
method. Read fan-in as an estimate that is low for instance methods. The gate does not use it.

## Reference examples

`canaries/codescore/fixtures/Examples.cs` holds one example for each rule, and `expected.json`
holds the value of each metric for each example, worked out by hand (250 values).
`codescore.sh --conform` checks them. These are the main examples:

| Example | cognitive | cyclomatic | npath | nesting | exits |
|---|---|---|---|---|---|
| `CostNested`: 3 nested `if`, 2 `else` | 8 | 4 | 4 | 3 | 5 |
| `CostGuarded`: the same logic, with 3 guard clauses | 3 | 4 | 8 | 1 | 5 |
| `MixedOperators`: `a && b \|\| c && d` | 3 | 4 | 1 | 0 | 2 |
| `ElseIfChain`: `if`, 2 `else if`, `else` | 4 | 4 | 4 | 1 | 5 |
| `Factorial`: calls itself | 2 | 2 | 2 | 1 | 3 |

`CostNested` and `CostGuarded` have the same cyclomatic value. Cognitive complexity and nesting
show that the guard clauses are easier to read. NPath is higher for the guard clauses, because
3 `if` statements in a row multiply.
