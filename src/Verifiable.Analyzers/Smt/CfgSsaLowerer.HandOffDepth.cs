using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

// #409: a reader assumes the facts of a value's parts down to CageEntryContract.MaxDepth counted from the value it is
// given, and they were checked down to that depth counted from the value this method was given. So a value read from
// deep inside another carries fewer checked parts than its reader assumes, whatever its static type says. PartsDown
// counts how far below a checked value a term was read; where a fact the reader assumes lies past the check
// (ReadsPastTheCheck), the hand-off walk (CheckNestedNonNull) sets a goal for it.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Names of terms read below a checked value, and how many parts below it at most.</summary>
    private readonly Dictionary<string, int> _partsDown = [with(StringComparer.Ordinal)];

    private static readonly Regex SmtTokens = new(@"""[^""]*""|\|[^|]*\||[()]|[^\s()""|]+", RegexOptions.Compiled, TimeSpan.FromSeconds(30));

    private CageEntrySettings EntrySettings => new(_closedEnums, _nonDefaultImmutableArrays);

    /// <summary>An application in a term being read: its head, the most parts below of its operands, and how many it has.</summary>
    private sealed class Application
    {
        public string? Head { get; set; }

        public int Down { get; private set; }

        private int _operands;

        public void Add(int down)
        {
            // The third operand of a store is the item it puts in the array, one level above the array's items.
            if (_operands++ == 2 && string.Equals(Head, "store", StringComparison.Ordinal)) down--;
            Down = Math.Max(Down, down);
        }
    }

    /// <summary>
    /// The most parts below a checked value (a parameter, a call's result, the value a loop carries, the field of a type
    /// only checked code makes) that <paramref name="term"/> reads. An upper bound: a tuple, record or
    /// <c>Nullable&lt;T&gt;</c> built here holds its parts one level up, and so does an array of what is stored in it.
    /// </summary>
    private int PartsDown(string term)
    {
        if (term.Length == 0 || term[0] != '(')
        {
            return _partsDown.TryGetValue(term, out var recorded) ? recorded : 0;
        }

        var whole = new Application();
        var open = new Stack<Application>([whole]);
        foreach (var token in SmtTokens.Matches(term).Cast<Match>().Select(m => m.Value))
        {
            ReadToken(open, token);
        }

        return whole.Down;
    }

    private void ReadToken(Stack<Application> open, string token)
    {
        if (string.Equals(token, "(", StringComparison.Ordinal))
        {
            open.Push(new Application());
            return;
        }

        if (string.Equals(token, ")", StringComparison.Ordinal))
        {
            var closed = open.Pop();
            open.Peek().Add(PartsDownOf(closed.Head, closed.Down));
            return;
        }

        // The first word of a parenthesis is its head (the whole term, the frame below every parenthesis, has none).
        var around = open.Peek();
        if (around.Head is null && open.Count > 1)
        {
            around.Head = token;
            return;
        }

        around.Add(PartsDown(token));
    }

    private int PartsDownOf(string? head, int operands)
    {
        if (head is null) return operands;
        if (_types.AccessorOwner(head) is { } owner)
        {
            // Every construction of a type only checked code makes proves its parts, so they count from zero again.
            return CageEntryContract.IsEnforcedByConstruction(owner, EntrySettings) ? 0 : operands + 1;
        }

        if (head.StartsWith("opt-val-", StringComparison.Ordinal) || string.Equals(head, "select", StringComparison.Ordinal)) return operands + 1;

        // A composite (a tuple, a record, a Result) or a Nullable built here holds its operands as its parts, and an array
        // written as a function holds what it gives.
        var builds = head.StartsWith("mk-Dt_", StringComparison.Ordinal) || head.StartsWith("opt-some-", StringComparison.Ordinal) ||
                     string.Equals(head, "lambda", StringComparison.Ordinal);
        return builds ? Math.Max(0, operands - 1) : operands;
    }

    /// <summary>Records that <paramref name="name"/> names <paramref name="term"/>.</summary>
    private void CopyPartsDown(string term, string name)
    {
        var down = PartsDown(term);
        if (down > 0) _partsDown[name] = down;
    }

    /// <summary>
    /// Whether a reader of a value of <paramref name="type"/>, the part <paramref name="at"/> parts inside a value handed
    /// on that was read <paramref name="partsDown"/> below a checked one, assumes a fact past what was checked.
    /// </summary>
    private bool ReadsPastTheCheck(int partsDown, ITypeSymbol type, int at)
    {
        if (partsDown == 0) return false;

        var deepest = CageEntryContract.DeepestReferenceFact(type, EntrySettings, CageEntryContract.MaxDepth - at);
        return deepest >= 0 && partsDown + at + deepest > CageEntryContract.MaxDepth;
    }

    /// <summary>Whether the part <paramref name="at"/> parts inside the value of <paramref name="walk"/> is one the reader assumes and nothing checked.</summary>
    private static bool IsPastTheCheck(NestedNonNullWalk walk, int at) =>
        at <= CageEntryContract.MaxDepth && walk.PartsDown + at > CageEntryContract.MaxDepth;

    /// <summary>The goal for a part that its type says is not null and that nothing checked.</summary>
    private static NonNullTarget UncheckedTarget(NonNullTarget outer, string part) =>
        outer with
        {
            What = $"'{part}' of {outer.Subject} must be non-null",
            Reason = $"'{part}' lies more than {CageEntryContract.MaxDepth.ToString(CultureInfo.InvariantCulture)} parts inside a value that was checked only that deep, so nothing has checked it, and the code that reads it relies on its type. Test it for null here, or nest the value less deeply.",
        };

    /// <summary>The goal that an <c>ImmutableArray</c> past the check is not default, where every reader assumes it is not.</summary>
    private void EmitDeepArrayGoal(NestedNonNullWalk walk, SmtTypedTerm value, string gamma, int depth)
    {
        if (_nonDefaultImmutableArrays && IsPastTheCheck(walk, depth) &&
            _types.TryGetSequenceInfo(value.Type, out _, out var id, out _, out var immutableArray) && immutableArray)
        {
            walk.Emit(gamma, $"(not (seq_is_default_{id.ToString(CultureInfo.InvariantCulture)} {value.Term}))",
                walk.What with
                {
                    What = $"{walk.What.Subject} must not be a default ImmutableArray",
                    Reason = "The code that reads the value relies on every ImmutableArray in it being initialized.",
                });
        }
    }

    /// <summary>A member is proved as if its receiver's parts keep what a parameter's do, so a receiver read deep must have them.</summary>
    private void CheckReceiverParts(IMethodSymbol method, SmtTypedTerm receiver, string gamma, Location loc)
    {
        var type = receiver.Type;
        CheckNestedNonNull(receiver, type, type, gamma, loc, new NonNullTarget(
            type,
            $"the receiver of '{method.ContainingType?.Name}.{method.Name}'",
            $"The receiver of '{method.ContainingType?.Name}.{method.Name}' must have its parts non-null",
            $"'{method.Name}' is proved as if the parts of 'this' that '{Shown(type)}' says are not null are not null."), depth: 0);
    }
}
