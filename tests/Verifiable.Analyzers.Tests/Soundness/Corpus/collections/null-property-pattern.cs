// #268: C# tests a property or recursive pattern for null before it reads a property, so `xs is { Count: < 1 }` and
// `xs is { }` are false for a null list. Each method was proved to return true for one, and each call below returns false.
// @expect: rejected
// @witness: Corpus.Collections.NppApp.Small(null)
// @witness: Corpus.Collections.NppApp.Full(null)
// @witness: Corpus.Collections.NppApp.Keys(null)
// @witness: Corpus.Collections.NppApp.Any(null)
// @witness: Corpus.Collections.NppApp.Arm(null)
// @witness: Corpus.Collections.NppApp.Nested(new Corpus.Collections.NppShelf(null))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record NppShelf(ImmutableList<int>? Items);

[Verifiable]
public static class NppApp
{
    public static bool Small(ImmutableList<int>? xs)
    {
        Spec.Requires(xs is null, "A null list.");
        Spec.Ensures<bool>(r => r, "Wrong: the pattern fails on null.");
        return xs is { Count: < 1 };
    }

    public static bool Full(ImmutableList<int>? xs)
    {
        Spec.Requires(xs is null, "A null list.");
        Spec.Ensures<bool>(r => r, "Wrong: either branch of the pattern fails on null.");
        return xs is { IsEmpty: true } or { IsEmpty: false };
    }

    public static bool Keys(ImmutableDictionary<int, int>? d)
    {
        Spec.Requires(d is null, "A null map.");
        Spec.Ensures<bool>(r => r, "Wrong: the pattern fails on null.");
        return d is { Count: < 1 };
    }

    public static bool Any(ImmutableList<int>? xs)
    {
        Spec.Requires(xs is null, "A null list.");
        Spec.Ensures<bool>(r => r, "Wrong: an empty property pattern is a null test.");
        return xs is { };
    }

    public static bool Arm(ImmutableList<int>? xs)
    {
        Spec.Requires(xs is null, "A null list.");
        Spec.Ensures<bool>(r => r, "Wrong: the arm fails on null.");
        return xs switch { { Count: var n } => n < 1, _ => false };
    }

    public static bool Nested(NppShelf s)
    {
        Spec.Requires(s.Items is null, "A shelf with no list.");
        Spec.Ensures<bool>(r => r, "Wrong: the nested pattern fails on null.");
        return s is { Items.Count: < 1 };
    }
}
