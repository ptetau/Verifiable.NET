# Collections, LINQ and spans

Verified code uses immutable collections. The prover models them exactly: their sizes, their items and what each operation can throw.

- [Which collections to use](#which-collections-to-use)
- [Sequences: `ImmutableArray<T>` and `ImmutableList<T>`](#sequences-immutablearrayt-and-immutablelistt)
- [LINQ](#linq)
- [Dictionaries and sets](#dictionaries-and-sets)
- [Stacks, queues and sorted collections](#stacks-queues-and-sorted-collections)
- [Equality and identity](#equality-and-identity)
- [Spans and memory](#spans-and-memory)
- [`^k` and ranges](#k-and-ranges)

The complete member list, with what each can throw, is in [Framework members](../framework-members.md).

## Which collections to use

| Type | Status |
| --- | --- |
| `ImmutableArray<T>`, `ImmutableList<T>` | Modelled as sequences. |
| `ImmutableDictionary<K, V>`, `ImmutableHashSet<T>` | Modelled as a map and a set, with the key type's default comparer. One handed in must be stated to use it: see [Comparers](#comparers). |
| `ImmutableStack<T>`, `ImmutableQueue<T>` | Modelled. |
| `ImmutableSortedSet<T>`, `ImmutableSortedDictionary<K, V>` | Modelled for keys of an integer type, `char`, `bool` or an enum only. |
| `ReadOnlySpan<T>`, `ReadOnlyMemory<T>` | Modelled as immutable sequences. |
| `List<T>`, `Dictionary<K, V>`, `T[]`, `HashSet<T>`, `IList<T>`, `ICollection<T>`, `IDictionary<K, V>`, `ISet<T>`, the `System.Collections.Concurrent` collections, `Span<T>`, `Memory<T>`, `StringBuilder` | `VER002`. |
| `IReadOnlyList<T>`, `IImmutableList<T>` | Pass the gatekeeper, but the prover does not read one it only knows through the interface (`VER101`). See below. |

**Interfaces.** An `IReadOnlyList<T>` or `IImmutableList<T>` that is a parameter, field or call result may be any implementation: a mutable list, or a hand-written one whose reads differ. So reading it (`Count`, an index, a query, `foreach`, `Add`) is `VER101`. Take an `ImmutableList<T>` or `ImmutableArray<T>` instead. An `ImmutableList<T>` assigned to an `IReadOnlyList<T>` local keeps its model.

## Sequences: `ImmutableArray<T>` and `ImmutableList<T>`

```csharp
[Verifiable]
public static class Queueing
{
    public static ImmutableList<int> Append(ImmutableList<int> items, int item)
    {
        Spec.Requires(items.Count < 1000, "The list has room.");
        Spec.Ensures<ImmutableList<int>>(r => r.Count == items.Count + 1 && r[items.Count] == item,
            "The new item is last.");
        return items.Add(item);
    }
}
```

**`ImmutableArray<T>` can be default.** `IsDefault` is modelled separately from `Empty`. Reads, `Add` / `SetItem` / `RemoveAt` / `Insert` and LINQ queries need the array proved not default. Use `Spec.Requires(!xs.IsDefault, ...)` or [`[NonDefault]`](domain-types.md#arrays-that-are-never-default-nondefault).

**A nullable list must be checked first.** A source that may be null (`ImmutableList<int>? xs`) must be tested for null before a member access, a query or a `foreach`. `xs!` does not count.

**Creating sequences**

| Call | Status |
| --- | --- |
| `ImmutableList.Create(a, b)`, `ImmutableArray.Create(a, b)`, `Create(new[] { a, b })`, `Create([a, b])` | Modelled when the items are written out at the call. |
| Any other overload or argument: an array that may be null (which throws), a span, `Create(array, start, length)` | `VER101`. |
| `ImmutableArray.CreateRange`, `ImmutableList.CreateRange`, `ToImmutableArray()`, `ToImmutableList()` | Modelled when the source is an `ImmutableArray<T>` or `ImmutableList<T>` (`VER006` for any other `IEnumerable<T>`). |
| A collection expression `[a, b]` | Modelled. |
| A spread in one, `[.. xs, a, .. ys]` | Modelled when each spread is an `ImmutableArray<T>` or `ImmutableList<T>` of the same item type. A default array, a null list, another collection or an item conversion is refused. |

**Operations**

- Indexing, `Add`, `SetItem`, `RemoveAt`, `Insert`. Indexes are checked (`CollectionBounds`).
- `Contains`, `IndexOf`, `LastIndexOf` (the first or last index of an equal item, or -1).
- `Remove(item)` (the first equal item, or nothing), `RemoveRange(index, count)`, `Slice(start, length)` / `GetRange(index, count)`, `Clear()`, `AddRange(items)`.
- `ImmutableList<T>.Reverse()`.

Rules:

- **Item comparison.** Items are compared as `EqualityComparer<T>.Default` compares them: `double.Equals` for a `double` (NaN is found, `-0.0` finds `0.0`), a record by its fields, a string by its characters. Items compared by reference (a class, an immutable collection) or of a type parameter are `VER101`. So is an overload that takes a comparer.
- **Ranges.** A range must lie within the sequence (`0 <= index`, `0 <= count`, `index + count <= length`), else `ArgumentOutOfRangeException`.
- **Size limit (#272).** An `ImmutableArray` holds an array, so it holds at most `Array.MaxLength` (0x7FFFFFC7) items. `Add`, `Insert`, `AddRange`, `CreateRange` and `ToImmutableArray` must prove the result is no larger, else `OutOfMemoryException` (or `OverflowException`, by OS and size). Bound the inputs (`Spec.Requires(xs.Length <= 1000, ...)`). Filtering or converting an `ImmutableArray` needs no bound. `ImmutableList`, `ImmutableHashSet` and `ImmutableDictionary` are trees with no such limit. See [Length limits](strings.md#length-limits).
- **Default arrays.** A default `ImmutableArray` throws on its own members (except `Clear`, which returns `Empty`) and when it is passed as the items of `AddRange`, `CreateRange` or `ToImmutableList`. `ToImmutableArray()` of an `ImmutableArray` returns it as it is, even a default one.
- **Inside a LINQ lambda.** `IndexOf`, `LastIndexOf` and `Remove` are `VER101` there. `Contains` is fine.
- **Order-preserving facts** across `RemoveAt` and `Insert` can be stated with `Spec.ForAll`.

## LINQ

Over an `ImmutableArray<T>` or `ImmutableList<T>`, these become quantified formulas:

| Group | Members |
| --- | --- |
| Predicates | `Any`, `All`, `Count`, `Contains` |
| Shaping | `Where`, `Select`, `Take(n)`, `Skip(n)` (both clamp `n` to `0..Count`), `Reverse()`, `Append(x)`, `Prepend(x)`, `Concat(other)`, `Zip(other)` (pairs, as many as the shorter has), `Distinct()` (the first of equal items, compared as `Contains` compares) |
| Ending | `First`, `Last`, `Single` (each with or without a predicate, and their `OrDefault` forms), `ElementAt(i)`, `ElementAtOrDefault(i)`, `Min()`, `Max()`, `Sum()` (also with a selector) |
| Sorting | `OrderBy(key)`, `OrderByDescending(key)`, then `ThenBy(key)` or `ThenByDescending(key)`; `Order()`, `OrderDescending()`. See [Sorting](#sorting) |
| Back to a sequence | `ToImmutableArray()`, `ToImmutableList()`, `CreateRange` |
| Uniqueness | `items.GroupBy(i => i.CategoryId).Any(g => g.Count() > 1)` and `.All(g => g.Count() == 1)` |

```csharp
public readonly record struct Line(int Sku, int Quantity);

[Verifiable]
public static class Carts
{
    public static bool HasStock(ImmutableList<Line> lines)
    {
        Spec.Requires(lines.All(l => l.Quantity >= 0), "No line has a negative quantity.");
        Spec.Ensures<bool>(r => r == lines.Any(l => l.Quantity > 0), "True when some line has stock.");

        return lines.Count(l => l.Quantity > 0) > 0;
    }
}
```

What each member needs:

| Member | You must prove |
| --- | --- |
| `First`, `Last`, `Min`, `Max` | The sequence has an item (`InvalidOperationException` otherwise). `Min` / `Max` work over the integer types, `char` and enums only. |
| `Single` | Exactly one item. |
| `SingleOrDefault` | At most one item. |
| `ElementAt` | An index inside the sequence. |
| `Sum` over `int` or `long` | No partial sum overflows. It adds in order with checked arithmetic and throws `OverflowException` when any partial sum overflows, even when the total fits. The prover checks every partial sum when the items are written out. Otherwise it asks that every item be at most `int.MaxValue / Count` (`long.MaxValue / Count`) in size. |

Rules:

- `Sum` over `int` or `long` is the value `Spec.Sum(0, xs.Length, i => xs[i])` states.
- `Take`, `Skip`, `Reverse`, `Append`, `Prepend`, `Concat`, `Zip` and `ElementAt` must come before any `Where` or `Distinct` (`VER101` otherwise).
- A filtered query made into a sequence (`xs.Where(p).ToImmutableList()`) is known to hold exactly the items that pass the filter (its `Count` is the query's `Count()`), not their order.
- `Select` and `Where` with an index, and `GroupBy` in any form other than the two above, are refused.
- **`GroupBy` keys** are compared as .NET's default comparer does. Two `DateTimeOffset` keys at the same instant are one key whatever their offsets. A key that is compared by reference (an `ImmutableArray<T>`, an `ImmutableList<T>`, a class) is `VER101`.
- A lambda in a query is a single expression that only reads. See [Quantifiers](contracts.md#quantifiers).

### Sorting

```csharp
public static ImmutableList<Entry> Statement(ImmutableList<Entry> lines)
{
    Spec.Ensures<ImmutableList<Entry>>(r => r.Count < 2 || r[0].Date <= r[1].Date, "Oldest first.");
    Spec.Ensures<ImmutableList<Entry>>(
        r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == Spec.Sum(0, lines.Count, k => (decimal)lines[k].Units),
        "Sorting changes no total.");
    return lines.OrderBy(l => l.Date).ThenBy(l => l.Id).ToImmutableList();
}
```

The prover knows that a sorted sequence holds the same items as its source, that it is in order, and that items with equal keys keep the order they had.

- **Keys.** A key is a whole number (`Int128` included), a `decimal`, a `DateOnly`, `DateTime`, `DateTimeOffset`, `TimeOnly` or `TimeSpan`, a `char`, a `bool` or an enum. A `double` is refused, because NaN has no place in the order of `<`.
- **Text** needs `StringComparer.Ordinal`: `OrderBy(l => l.Code, StringComparer.Ordinal)`. Without it, .NET sorts by the language of the machine, so it is refused. No other comparer is modelled.
- **Totals.** A sum or a count over the whole of a sorted list is the one over the list it was sorted from, when that list was sorted and nothing else. Sort first, then filter or convert.
- **`ThenBy`** follows the `OrderBy` in the same expression.
- **Inside a lambda** a sort is `VER101`. Sort before the query.

## Dictionaries and sets

`ImmutableDictionary<K, V>` and `ImmutableHashSet<T>` are modelled with the key type's default comparer. A collection built in verified code from `Empty` or `Create()` uses it; one handed in must say so (see [Comparers](#comparers)).

```csharp
[Verifiable]
public static class Stock
{
    public static int OnHand(ImmutableDictionary<int, int> stock, int sku)
    {
        Spec.Requires(stock.KeyComparer == EqualityComparer<int>.Default, "Keyed by the default comparer.");
        Spec.Ensures<int>(r => stock.ContainsKey(sku) || r == 0, "An unknown SKU has no stock.");
        return stock.TryGetValue(sku, out var quantity) ? quantity : 0;
    }
}
```

**Modelled members**

- The indexer, `ContainsKey`, `Add`, `SetItem`, `Remove`, `Contains`, `Count`.
- `IsEmpty` and `Clear()`. `Clear` keeps the comparers. It returns the collection itself when that is already empty (a hash set whose last item was removed is empty but is not `Empty`), and otherwise `Empty` when the comparers are the defaults.
- `d.TryGetValue(k, out var v)`: true when the key is there; `v` is its value, or `default(V)`. The `out` argument must be a local or `_`, and the call is allowed in code only.
- `d.GetValueOrDefault(k)` and `d.GetValueOrDefault(k, fallback)`.
- `d.SetItems(items)`: the items of another `ImmutableDictionary`. Theirs win.
- `SetItem` and `SetItems` keep the old value when `ValueComparer` finds it equal to the new one: `SetItem(k, -0.0)` over `0.0` keeps `0.0`. For a value type whose `Equals` the model does not hold, either value may be the one kept.
- `d.RemoveRange(keys)`: an `ImmutableHashSet`, `ImmutableArray` or `ImmutableList` of keys. A key that is not there, null included, is skipped.
- The parameterless `ImmutableDictionary.Create<K, V>()` and `ImmutableHashSet.Create<T>()` are the empty collection.
- The set algebra of `ImmutableHashSet<T>`: `Union`, `Intersect`, `Except`, `SymmetricExcept`, `IsSubsetOf`, `IsSupersetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, `Overlaps` and `SetEquals`, with another `ImmutableHashSet<T>` (any other argument is `VER101`).

**What throws.** A null key (a string, a nullable, a record class) throws `ArgumentNullException`, as does a null argument. Reading a missing key through the indexer throws.

**What is known about `Count`.** The members of a result are exact. Its `Count` is known when one collection lies inside the other, when they share nothing, or (for `RemoveRange` with keys written out) key by key. Otherwise it is only known not to be negative.

**Key types the model cannot follow** are `VER101` on lookups and updates:

| Key type | Why |
| --- | --- |
| `DateTimeOffset`, or a record or struct holding one | Two keys at the same instant are one key whatever their offsets. Key by `UtcTicks`. |
| An immutable collection or a class | Compared by reference. |
| A type with its own `Equals` | The model does not hold it. |
| A type holding a `double` or `float` | .NET finds `0.0` under `-0.0`; the model would not. |

<a id="comparers"></a>**Comparers.** A call that takes a comparer (`ImmutableDictionary.Create(comparer)`, `WithComparers`, ...) is `VER101`. The model gives the members the default comparer's meaning, so it needs to know the collection uses it. One built in the method (or in a helper whose body is expanded) from `Empty` or the parameterless `Create()` does, and so does everything built from it with `Add`, `Remove`, `SetItem`, `Clear` or the set algebra, through records, tuples, `with` and generic helpers. A collection the method did not build (a parameter, a field, an element, the result of a call) may use any comparer: a lookup or an update on it (`Contains`, `ContainsKey`, the indexer, `TryGetValue`, `Add`, `Remove`, `SetItem`, `Min`, the set algebra, ...) is `VER102` until the comparer is stated:

```csharp
Spec.Requires(s.KeyComparer == EqualityComparer<int>.Default, "The default comparer.");
Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<string>.Default, "The default comparers.");
Spec.Requires(sorted.KeyComparer == Comparer<int>.Default, "The default order.");
```

`SetItem` and `SetItems` compare values too, so they also need `ValueComparer`. A check in code (`if (s.KeyComparer != EqualityComparer<int>.Default) return ...;`), a postcondition of a callee (`r.KeyComparer == ...`) or a record's `[Invariant]` states it as well. Only that comparison with `Default` is modelled; any other use of `KeyComparer` or `ValueComparer` is `VER006`. `Count`, `IsEmpty` and `Clear()` compare nothing and need no comparer. Before #267 a collection handed in was trusted to use the default comparer, which proved false contracts for one that did not.

**Interfaces.** The `IImmutableDictionary` and `IImmutableSet` interface methods are refused. Use the concrete type.

## Stacks, queues and sorted collections

| Type | Modelled members | Notes |
| --- | --- | --- |
| `ImmutableStack<T>` | `Push`, `Pop`, `Peek`, `Clear`, `IsEmpty` | Last in, first out. |
| `ImmutableQueue<T>` | `Enqueue`, `Dequeue`, `Peek`, `Clear`, `IsEmpty` | First in, first out. |
| `ImmutableSortedSet<T>` | `Count`, `IsEmpty`, `Contains`, `Add`, `Remove`, `Clear`, `Min`, `Max`, `TryGetValue` | A set. `Min` and `Max` are the least and greatest members, and `default(T)` for an empty set (they do not throw). |
| `ImmutableSortedDictionary<K, V>` | `Count`, `IsEmpty`, the indexer, `ContainsKey`, `Add`, `SetItem`, `Remove`, `Clear`, `TryGetValue` | A map. |

- `Pop`, `Dequeue` and `Peek` of an empty stack or queue throw `InvalidOperationException`. The prover asks you to show it is not empty: `Spec.Requires(!s.IsEmpty)`.
- A sorted collection handed in must be stated to use `Comparer<T>.Default` (`s.KeyComparer == Comparer<int>.Default`), as for [dictionaries and sets](#comparers): one with a reversed order makes `Min` and `Max` swap.
- The sorted collections are modelled only when the keys are of an integer type, `char`, `bool` or an enum, whose `Comparer<T>.Default` the model holds exactly. Any other key type is `VER101` (a string compares by the current culture, a `double` puts NaN first).
- The `Count` of an immutable builder, sorted collection, queue or stack that the prover keeps as an unknown value may be used in code but not in a contract. [Framework members](../framework-members.md) says "code only" for those.

## Equality and identity

Immutable collections compare by reference. An `ImmutableList<T>`, `ImmutableDictionary<K, V>` or `ImmutableHashSet<T>` is equal only to the same object, so a record holding one compares it that way too.

The model gives each such collection an identity:

- A value passed along (a parameter, a field, a `with` copy, `Empty`) keeps it.
- Every collection an operation builds (`Add`, `SetItem`, `Remove`, `Create(...)`, `[a, b]`) gets a new one. It is not known to differ from the receiver's: .NET returns the receiver from some operations that change nothing.

So:

- `result.Board == board` is proved when the method returns the `board` it was given.
- Two collections built apart with the same items are not known to be equal.
- `==` and `Equals` on the collection itself are refused. Compare the lengths and the items.
- `==` on `ImmutableArray` is refused.
- A record holding any other immutable collection type (`ImmutableSortedSet<T>`, a stack, a queue, ...) cannot be compared (`VER101`).

## Spans and memory

A `ReadOnlySpan<T>` and a `ReadOnlyMemory<T>` are pure immutable sequences: a length and items. `Span<T>` is banned (`VER002`), so nothing aliases them or changes the items under them.

A span or memory **of `char` is a string that is never null**. `default` and the span of a null string are empty. So a `ReadOnlySpan<char>` parameter works with `Regex.IsMatch` and the string members.

Modelled:

- `Length`, `IsEmpty`, the indexer (`IndexOutOfRangeException` unless `0 <= i < Length`).
- `Slice(start)` and `Slice(start, length)` (`ArgumentOutOfRangeException` unless the range is inside).
- `ReadOnlyMemory<T>.Span`.
- `ImmutableArray<T>.AsSpan()` and `AsMemory()`. A default array gives an empty span: `AsSpan` does not throw as `Length` does.
- `string.AsSpan` and `AsMemory` with no argument, a start, or a start and a length. A null string is empty, so only a start and a length of 0 are allowed for it.
- A span made from a string (`ReadOnlySpan<char> s = text;`).
- A collection expression (`ReadOnlySpan<int> s = [1, 2, 3];`).
- Spans as parameters and results of verified methods.
- `foreach` over a `ReadOnlySpan<T>` of anything but `char`.

A postcondition lambda cannot mention a span parameter (a ref struct cannot be captured). State it with `Spec.Ensures(Spec.Result<int>() == s.Length, "...")`, or take a `ReadOnlyMemory<T>`.

```csharp
[Verifiable]
public static class Buffers
{
    public static int Last(ReadOnlySpan<int> values)
    {
        Spec.Requires(values.Length >= 1, "There is at least one value.");
        Spec.Ensures(Spec.Result<int>() == values[values.Length - 1], "The last value.");
        return values[^1];
    }
}
```

Not modelled, and refused:

- `==` and `Equals` on a span or memory, and on a record holding a memory field. They compare where the items are held, not the items. Compare the lengths and the items.
- A span made from an array. The array is mutable (`VER002`).
- `ToString()`, `SequenceEqual`, `IndexOf`, `foreach` over a `ReadOnlySpan<char>`, and the other `MemoryExtensions` members.

**Trusted.** A span or memory passed in may be a view of an array that code outside the verified code still holds. It is trusted to hold the same items for as long as the verified method runs. See [The Trusted Core](../trusted-core.md#what-is-still-trusted-not-proved).

## `^k` and ranges

`^k` and `a..b` (`System.Index` and `System.Range`) work on:

| Type | `^k` | `a..b` |
| --- | --- | --- |
| `string` | Yes | Yes (`Substring`) |
| `ImmutableArray<T>` | Yes | Yes |
| `ImmutableList<T>` | Yes | No (it has no `Slice`) |
| `ReadOnlySpan<T>` | Yes | Yes |
| `ReadOnlyMemory<T>` | No | Yes |

The compiler writes `x[^k]` as `x[x.Length - k]` and `x[a..b]` as `x.Slice(a, b - a)` (`Substring` for a string). The prover models what it calls.

- An index `i` (an int from the start, or `^k` from the end) needs `0 <= i < Length`. `s[^0]` is one past the end and throws.
- A range needs `0 <= start <= end <= Length`, with each end counted from the start or from the end: `s[^3..]`, `s[1..^1]`, `s[..k]`, `s[..]`. An empty range at the end is fine.
- The member the compiler calls is the one the manifest lists, so the exceptions are the ones in [Framework members](../framework-members.md). On .NET 8 to 10 an `ImmutableArray` range whose length is beyond what an array can hold throws `OutOfMemoryException` instead of `ArgumentOutOfRangeException`. The proof treats both the same way: a throw.

An `Index` or `Range` **value** is modelled too (`Index i = ^2;`, `Range r = 1..^1;`, passed, returned or stored):

- Modelled: `Value`, `IsFromEnd`, `GetOffset(length)`, `Index.Start`, `Index.End`, `Index.FromStart`, `Index.FromEnd`, `Range.Start`, `Range.End`, `Range.All`, `Equals`, and the conversion `Index i = k;` (`ArgumentOutOfRangeException` for a negative `k`, as for `^k` built as a value).
- Refused: `GetOffsetAndLength`, `ToString`, `GetHashCode` and the constructors.
