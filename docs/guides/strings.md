# Strings, chars, parsing and formatting

String operations are modelled exactly where .NET's behaviour is the same on every runtime and culture. Anything that depends on the current culture is refused.

- [The basics](#the-basics)
- [Ordinal search and comparison](#ordinal-search-and-comparison)
- [Transforms](#transforms)
- [`char`](#char)
- [Regular expressions](#regular-expressions)
- [Parsing with the invariant culture](#parsing-with-the-invariant-culture)
- [Formatting with the invariant culture](#formatting-with-the-invariant-culture)

The complete member list is in [Framework members](../framework-members.md#string).

## The basics

```csharp
[Verifiable]
public static class Names
{
    public static string Initial(string name)
    {
        Spec.Requires(!string.IsNullOrEmpty(name), "A name has at least one character.");
        Spec.Ensures<string>(r => r.Length == 1, "An initial is one character.");
        return name.Substring(0, 1);
    }
}
```

Rules that apply to every string member:

- **A receiver must be non-null.** Reading `s.Length` or calling a string method needs `s` proved non-null.
- **Each throw is an obligation you must prove:** a null receiver or argument, an index, start or count out of range, a negative width, an empty old value.
- **Ordinal only.** `StartsWith(string)` and `EndsWith(string)` without a `StringComparison` are culture-sensitive, so they are refused. So are non-ordinal `StringComparison` values. Write `StringComparison.Ordinal`, as a constant. `Contains(string)` and the `char` overloads are ordinal already.
- **Concatenation with a value that is not a string** (`"#" + x`, `s += x`) calls `x.ToString()`. That call is checked as if written out. A `char` or a `[Verifiable]` type's `ToString` is fine. An unverified one, `object`'s virtual one, or a number's (formatted with the current culture) is `VER006`.
- **`$"{prefix}-{number}"`** is its parts joined, when every hole is a `string` (null reads as empty) or a `char`. A number or a date in a hole is refused, because how it prints can depend on the machine's settings: turn it into text first with `n.ToString(CultureInfo.InvariantCulture)`. A width or a format (`{name,10}`, `{date:d}`) is `VER101`.

Modelled: `string.Empty` (it is `""`), `s[i]` (the UTF-16 code unit at `i`; needs `0 <= i < s.Length`), `Length`, `string.IsNullOrEmpty`, `string.IsNullOrWhiteSpace` (Unicode white space), `Trim()`, `Contains`, `StartsWith`, `EndsWith`.

`string.Join` with up to 32 literal or `params` elements, and `char.ToString()`, are modelled, with non-null checks on the receiver and arguments.

List patterns, `^k` and ranges on strings are covered in [the language reference](../reference/language.md#patterns-and-deconstruction) and [Collections](collections.md#k-and-ranges).

## Ordinal search and comparison

| Member | Notes |
| --- | --- |
| `Substring(start[, length])` | Range checked. |
| `IndexOf(char)` (optionally with a start and a count) | |
| `IndexOf(string, StringComparison.Ordinal)` | |
| `LastIndexOf(char)`, `LastIndexOf(string, StringComparison.Ordinal)` | `LastIndexOf("")` is the length. |
| `Equals(t, StringComparison.Ordinal)`, static `string.Equals(a, b[, StringComparison.Ordinal])` | |
| `string.CompareOrdinal(a, b)`, `string.Compare(a, b, StringComparison.Ordinal)` | Only the sign is known. The runtime returns a difference such as 31, not -1/0/1. A null string sorts first. |

The culture-sensitive overloads stay refused: `IndexOf(string)`, `Compare(a, b)`, `ToUpper()`, a non-ordinal `StringComparison`.

## Transforms

| Member | Notes |
| --- | --- |
| `Replace(char, char)` | |
| `Replace(string, string?[, StringComparison.Ordinal])` | An empty or null old value throws. |
| `Trim(char)`, `TrimStart()`, `TrimEnd()` and their one-char forms | White space is `char.IsWhiteSpace`'s set, the same on .NET 8 to 11. |
| `PadLeft`, `PadRight` | A negative width throws. A width past the longest string throws (see [Length limits](#length-limits)). |
| `string.Concat` of 2 to 4 strings, or of strings written out | Null reads as empty. The result must fit in a string (see [Length limits](#length-limits)). |
| `ToUpperInvariant`, `ToLowerInvariant` | They keep the length and map ASCII by the ASCII rule. A non-ASCII code unit maps to an unknown one (the Kelvin sign U+212A lowers to an ASCII `k`). |

**Not supported inside a quantified predicate** (`Spec.ForAll`, a LINQ lambda; `VER101`): `LastIndexOf`, `Replace(char, char)`, the trims, the pads and the invariant casing of a string. Compute them before it.

## Length limits

A .NET string holds at most 0x3FFFFFDF (1,073,741,791) chars, and an array at most `Array.MaxLength` (0x7FFFFFC7) items. Code that would build a longer string, or an `ImmutableArray` with more items, throws `OutOfMemoryException`, or `OverflowException` on some OSes (macOS, for a string of `int.MaxValue` chars). That happens whatever memory the machine has (#272), and the proof does not depend on which of the two is thrown. So every operation that can make a string longer must prove that the result fits:

- `+` and `+=` on strings, and on a string and any other value (formatted with its `ToString`)
- `string.Concat` and `string.Join`
- `$"..."` with more than one part
- `PadLeft` and `PadRight` (the width must be at most 0x3FFFFFDF)
- `Replace(string, string)` when the new value is longer than the old one

`ImmutableArray`'s `Add`, `Insert`, `AddRange`, `ImmutableArray.CreateRange` and `ToImmutableArray` must prove that the result holds at most `Array.MaxLength` items. Operations that keep or shrink a length (`Substring`, the trims, `Replace(char, char)`, the invariant casing) need no proof.

The prover knows nothing about the length of a string parameter, or of a string a callee returns without a length postcondition, so `a + b` on two such strings cannot be proved. Bound the lengths with `Spec.Requires`, or have the callee ensure a bound:

```csharp
public static string Label(string name, string unit)
{
    Spec.Requires(name != null && unit != null && name.Length <= 200 && unit.Length <= 20, "Short names.");
    return name + " (" + unit + ")";
}
```

When the bound is missing, the obligation is reported with `VER102` (refuted) when the prover finds a counterexample, such as a pad width of `int.MaxValue`. Showing that a concatenation overflows needs a string over a billion chars long, which Z3 cannot build. So a missing bound on a concatenation usually shows as `VER103` (undecided), with a hint that points here. Either way the code is rejected.

A string concatenated with a value of another type gets a fresh text, of at most the value's longest formatted length (1 for a `char`, 5 for a `bool`, 40 for a `Guid`, 32 for a `TimeSpan`). Any other type has no known bound: an enum's text uses the culture's negative sign, which can be any length, and a record's `ToString` can return any string. So `"P: " + record` is refused until the string is built from the record's fields.

A string parameter, a string a call returns, a string field of either, and a string a loop carries are real strings, so the prover knows each holds at most 0x3FFFFFDF chars. So `s + ""` and `s.Substring(0, i) + s.Substring(i)` prove without a bound.

`ImmutableList`, `ImmutableHashSet` and `ImmutableDictionary` are trees of nodes, not one array, so they have no such limit. Filling one with 2^31 items needs over 100 GB, and running out of memory depends on the machine, as with any allocation.

## `char`

| Members | Exactness |
| --- | --- |
| `IsAscii`, `IsAsciiDigit`, `IsAsciiLetter`, `IsAsciiLetterLower`, `IsAsciiLetterUpper`, `IsAsciiLetterOrDigit`, `IsAsciiHexDigit`, `IsAsciiHexDigitLower`, `IsAsciiHexDigitUpper` (these include `0`–`9`), `IsBetween`, `IsWhiteSpace` | Exact. `IsBetween` with `max < min` wraps: `c >= min \|\| c <= max`. |
| `IsDigit`, `IsLetter`, `ToUpperInvariant`, `ToLowerInvariant` | Exact on ASCII and unknown beyond it, since their Unicode tables change between runtimes. |

The two-argument forms such as `char.IsDigit(s, i)` are refused: they throw for an index outside `s` and have no model.

```csharp
[Verifiable]
public static class Digits
{
    public static int Value(char c)
    {
        Spec.Requires(char.IsAsciiDigit(c), "The character is 0 to 9.");
        Spec.Ensures<int>(r => r >= 0 && r <= 9, "A digit's value.");
        return c - '0';
    }
}
```

## Regular expressions

These translate a decidable subset of regex syntax to Z3:

- static `Regex.IsMatch(input, constPattern[, options])`;
- `[GeneratedRegex]` factories;
- `static readonly Regex` fields with constant patterns.

They always require a non-null input. The input may also be a `ReadOnlySpan<char>`: a parameter, `s.AsSpan()`, `(ReadOnlySpan<char>)s` or `ReadOnlySpan<char> span = s;`.

```csharp
[Verifiable]
public static class Codes
{
    public static bool LooksLikeSku(string text)
    {
        Spec.Requires(text is not null, "The text is present.");
        Spec.Ensures<bool>(r => !r || text.StartsWith("SKU-", StringComparison.Ordinal), "A SKU starts with its prefix.");
        return Regex.IsMatch(text, "^SKU-");
    }
}
```

| Topic | Rule |
| --- | --- |
| Supported syntax | Anchors `^` / `$` / `\A` / `\Z` / `\z`, character classes, quantifiers, grouping, alternation. |
| Anchored literal alternatives (`^ab`, `cd$`, `\Aab\z`, `^a\|b$`, with metacharacters escaped by a backslash) | Modelled directly as a prefix, suffix, equality or substring test. `$` and `\Z` also match before a final `\n`. This lets the solver prove claims that compare the match with `StartsWith` / `EndsWith`. |
| Any other pattern, and the options `IgnoreCase`, `Multiline`, `RightToLeft` and `ECMAScript` | Use the general regular-expression model. |
| A quantifier on an anchor (`^*`, `^{2}`, `$?`) | `VER101`. |
| Patterns .NET itself refuses: a quantifier with nothing to repeat (`{2}a`), stacked quantifiers (`a{2}{3}`, `a*{2}`) | `VER101`. |
| A `{` that does not form a valid `{n}`, `{n,}` or `{n,m}` | Stays literal text. |
| Character class subtraction (`[a-z-[aeiou]]`, also after a single character as in `[A-[A]]`) | Modelled as .NET evaluates it: the subtraction applies after any negation and must be the last element of the class. Not modelled under `RegexOptions.ECMAScript`. |
| `[GeneratedRegex]` with a finite `matchTimeoutMilliseconds` | `VER101`, because `IsMatch` can then throw `RegexMatchTimeoutException`. Leave the timeout out, or pass `Timeout.Infinite`. |
| Pattern and options | Must be constants. The receiver of `regex.IsMatch(s)` must be a `[GeneratedRegex]` or a static readonly field. |

Regex proofs get a larger solver budget than other proofs (see [solver budget](../reference/msbuild.md#solver-budget)).

## Parsing with the invariant culture

`TryParse` and `TryParseExact` are modelled with the invariant culture. In every form:

- the `out` argument must be a local or `_`;
- the call is not allowed in a specification.

```csharp
[Verifiable]
public static class Quantities
{
    public static int ParseOrZero(string text)
    {
        Spec.Ensures<int>(r => r >= 0, "A quantity is never negative.");

        if (int.TryParse(text, CultureInfo.InvariantCulture, out var value) && value >= 0)
        {
            return value;
        }
        return 0;
    }
}
```

**Integers and `bool`**

| Call | Types |
| --- | --- |
| `int.TryParse(s, CultureInfo.InvariantCulture, out var v)`, and the same with `NumberStyles.Integer` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong` |
| `bool.TryParse(s, out var v)` | `bool` |

- The integer grammar is exact: optional ASCII white space (tab to carriage return, and space; not U+00A0), an optional `+` or `-`, ASCII digits (leading zeros allowed), optional ASCII white space, then any number of `\0` chars. The value must fit the type (`"-0"` parses as 0 for the unsigned types).
- `bool.TryParse` accepts `true` or `false` in any ASCII case, with `char.IsWhiteSpace` chars and `\0` around it.

**Business types**

| Type | Supported |
| --- | --- |
| `decimal` | `TryParse` with the invariant culture and `NumberStyles.Number` or `NumberStyles.Integer`. |
| `DateOnly`, `TimeOnly`, `TimeSpan` | `TryParse` and `TryParseExact` with the invariant culture, a listed constant format, no styles. |
| `Guid` | `TryParse` and `TryParseExact` (`"D"`, `"N"`, `"B"`, `"P"`, `"X"`). |
| `DateTime` | `TryParse` with `NoCurrentDateDefault \| AdjustToUniversal \| AssumeUniversal`; `TryParseExact` with a listed constant format and `DateTimeStyles.None`. |
| `DateTimeOffset` | `TryParseExact` with a listed constant format and `DateTimeStyles.None`. |

- `DateTimeOffset.TryParse` stays refused (`VER006`). It throws `ArgumentException` for `NoCurrentDateDefault`, and under other styles a text without a date or an offset reads the clock or the local time zone.
- `double` and `float` parsing, and any other provider or style, stay refused (`VER006`).

**What the model states about a business-type parse.** On any text it states only what .NET 8 to 11 agree on:

- success needs a non-null, non-empty text;
- a failure sets the `out` local to `default`;
- the value is in the type's range.

**Constant texts.** A constant text is folded to its exact result only in a narrow form that the analyzer parses with its own code (never with the compiler host's runtime, which may not be the program's):

- a plain decimal with at most 28 significant digits (strict thousands groups allowed);
- a Guid in the exact `N` / `D` / `B` / `P` shape;
- a `yyyy-MM-dd` or `MM/dd/yyyy` date;
- an `HH:mm[:ss[.fffffff]]` time with an hour below 24;
- a `[-][d.]hh:mm:ss[.f]` time span;
- for `DateTimeOffset`, a text with its offset;
- null and blank texts fail.

Any other constant gets only the symbolic facts above. Examples: hour 24 (.NET 11 reads `"24:00"` as the next midnight, .NET 8 to 10 reject it), a date without a year (it takes the current year), a `DateTimeOffset` text without an offset (it takes the local zone's).

## Formatting with the invariant culture

`ToString` is modelled with `CultureInfo.InvariantCulture`, or without a provider for `bool.ToString()` and `Guid.ToString([fmt])`. The provider must be `CultureInfo.InvariantCulture` and any format must be a constant the model supports.

| Type | What is known |
| --- | --- |
| `bool` | Exactly `"True"` or `"False"`. |
| Signed and unsigned integers (8 to 128 bits, `nint`, `nuint`) | Exact, negative values included. |
| `decimal.ToString("F0".."F8", CultureInfo.InvariantCulture)` | Deterministic, with `Length >= (digits == 0 ? 1 : digits + 2)`. |
| `decimal.ToString(CultureInfo.InvariantCulture)` | A constant is folded. A symbolic value gives a fresh non-empty unknown string, because `1.0m == 1.00m` as numbers while their strings differ. |
| `Guid` | `"N"` has 32 characters, `"D"` 36, `"B"` and `"P"` 38. |
| `DateOnly` | `"O"`, `"yyyy-MM-dd"` and `"d"` have 10 characters. |
| `TimeOnly` | `"O"` has 16 characters, `"HH:mm:ss"` 8, `"HH:mm"` and `"t"` 5. |
| `DateTime` | `"s"`, `"yyyy-MM-ddTHH:mm:ss"` and `"yyyy-MM-dd HH:mm:ss"` have 19 characters, `"yyyy-MM-dd"` 10, `"HH:mm:ss"` 8. `"O"`, `"R"` and `"u"` stay refused (`VER006`): they depend on `Kind`. |
| `DateTimeOffset` | `"O"` has 33 characters, `"s"` and `"yyyy-MM-ddTHH:mm:ss"` 19, `"yyyy-MM-dd"` 10, `"HH:mm:ss"` 8. |
| `TimeSpan` | `ToString()` and `"c"` have at least 8 characters, `"g"` at least 7. |

For the date, time and Guid types, a constant value is formatted by the analyzer's own code. A symbolic value is deterministic (the same value gives the same string) with the lengths above.

A number formatted without a provider uses the current culture and is refused.
