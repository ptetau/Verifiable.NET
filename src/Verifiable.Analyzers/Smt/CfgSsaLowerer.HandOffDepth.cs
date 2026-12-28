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
    /// <summary>How many parts below a checked value each name of a term reads (<see cref="NewTermName"/>).</summary>
    private readonly Dictionary<string, int> _partsDown = [with(StringComparer.Ordinal)];

    private const string TermNamePrefix = "ssa_";

    /// <summary>
    /// How far below a checked value a new name of a term was read. Every new name is given one (<see cref="NewTermName"/>),
    /// and there is none by default: whoever makes a name says who checked its value.
    /// </summary>
    private sealed class Origin
    {
        private Origin(int partsDown) => PartsDown = partsDown;

        public int PartsDown { get; }

        /// <summary>
        /// Code whose parts are checked gave the value: a checked (or <c>[PureAxiom]</c>) member's result or field, a
        /// static's initializer, a checked constructor, a loop's head (checked on entry and after each pass), or .NET,
        /// trusted for what it makes of nothing and handed only values whose parts the call proved.
        /// </summary>
        public static Origin CheckedCode { get; } = new(0);

        /// <summary>A number, a Boolean or a string of the model's own: nothing reads a part of it.</summary>
        public static Origin Primitive { get; } = new(0);

        public static Origin At(int partsDown) => new(partsDown);
    }

    /// <summary>The value is <paramref name="term"/> under another name.</summary>
    private Origin SameAs(string term) => Origin.At(PartsDown(term));

    /// <summary>The value is one of <paramref name="terms"/>.</summary>
    private Origin AnyOf(IEnumerable<string> terms) => Origin.At(terms.Select(PartsDown).DefaultIfEmpty(0).Max());

    /// <summary>
    /// The value was read out of <paramref name="holder"/>, which the model gives no term for: a .NET property, or one
    /// another assembly does not export. It is one part deeper than the holder, as a stored field is.
    /// </summary>
    private Origin PartOf(SmtTypedTerm holder) => Origin.At(PartsDown(holder.Term) + 1);

    /// <summary>A new name for a term, and the one place that makes one, so that <see cref="PartsDown"/> knows every name.</summary>
    private string NewTermName(string suffix, Origin origin)
    {
        var name = FormattableString.Invariant($"{TermNamePrefix}{++_ssaCounter}_{suffix}");
        _partsDown[name] = origin.PartsDown;
        return name;
    }

    /// <summary>
    /// The depth of a word of a term. A name of a term that <see cref="NewTermName"/> did not make has no known depth, so
    /// it refuses the method rather than count as checked. Any other word (a parameter, a literal) is zero parts down.
    /// </summary>
    internal static int PartsDownOfName(IReadOnlyDictionary<string, int> recorded, string name)
    {
        if (recorded.TryGetValue(name, out var down)) return down;

        return name.StartsWith(TermNamePrefix, StringComparison.Ordinal)
            ? throw new ContractLoweringException($"Verifiable does not know how deep the value '{name}' was read, so it cannot check what is handed on.")
            : 0;
    }

    private static readonly Regex SmtTokens = new(@"""[^""]*""|\|[^|]*\||[()]|[^\s()""|]+", RegexOptions.Compiled, TimeSpan.FromSeconds(30));

    /// <summary>The depth of what is read out of a <c>Result</c>'s <c>Error</c>: more than any check reaches.</summary>
    private const int InAnError = 1000;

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
            return PartsDownOfName(_partsDown, term);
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

        around.Add(PartsDownOfName(_partsDown, token));
    }

    private int PartsDownOf(string? head, int operands)
    {
        if (head is null) return operands;
        // The count of a sequence is a number, whatever it was counted in: it has no part, so it takes no depth with it
        // into the sequence that holds it.
        if (head.StartsWith("seq_count_", StringComparison.Ordinal)) return 0;
        if (_types.AccessorOwner(head) is { } owner)
        {
            // Nothing checks the Error of a Result that comes in (the entry check asks nothing of it), so what is read
            // out of one is past every check (#426).
            if (IsResultType(owner) && head.EndsWith("_Error", StringComparison.Ordinal)) return InAnError;

            // Every construction of a type only checked code makes proves its parts, so they count from zero again.
            return CountsFromZero(owner) ? 0 : operands + 1;
        }

        if (ReadsAPart(head)) return operands + 1;

        // A composite (a tuple, a record, a Result) or a Nullable built here holds its operands as its parts, and an array
        // written as a function holds what it gives.
        var builds = head.StartsWith("mk-Dt_", StringComparison.Ordinal) || head.StartsWith("opt-some-", StringComparison.Ordinal) ||
                     string.Equals(head, "lambda", StringComparison.Ordinal);
        return builds ? Math.Max(0, operands - 1) : operands;
    }

    /// <summary>
    /// Whether <paramref name="function"/> gives a part of its operand that is no field: a payload, an item, or the value seen as
    /// one of the cases of its family, which the entry check counts as a part (<see cref="ValuePartKind.Case"/>).
    /// </summary>
    private bool ReadsAPart(string function) =>
        function.StartsWith("opt-val-", StringComparison.Ordinal) || string.Equals(function, "select", StringComparison.Ordinal) || _types.IsDowncast(function);

    /// <summary>
    /// Whether every value of <paramref name="owner"/> a field is read from has its parts proved. The owner is one of the
    /// types that share a datatype, whatever the nullable annotations of their arguments, and whether the default of a
    /// generic value type breaks a fact depends on those, so a generic value type never counts from zero.
    /// </summary>
    private bool CountsFromZero(ITypeSymbol owner) =>
        CageEntryContract.IsEnforcedByConstruction(owner, EntrySettings) &&
        !(owner.IsValueType && owner is INamedTypeSymbol { IsGenericType: true });

    /// <summary>
    /// Whether a reader of a value of <paramref name="type"/>, the part <paramref name="at"/> parts inside the value of
    /// <paramref name="walk"/>, assumes a fact past what was checked.
    /// </summary>
    private bool ReadsPastTheCheck(NestedNonNullWalk walk, ITypeSymbol type, int at)
    {
        if (walk.PartsDown + walk.Reach <= CageEntryContract.MaxDepth) return false;

        var deepest = CageEntryContract.DeepestReferenceFact(type, EntrySettings, walk.Reach - at);
        return deepest >= 0 && walk.PartsDown + at + deepest > CageEntryContract.MaxDepth;
    }

    /// <summary>Whether the part <paramref name="at"/> parts inside the value of <paramref name="walk"/> is one the reader assumes and nothing checked.</summary>
    private static bool IsPastTheCheck(NestedNonNullWalk walk, int at) =>
        at <= walk.Reach && walk.PartsDown + at > CageEntryContract.MaxDepth;

    /// <summary>The goal for a part that its type says is not null and that nothing checked.</summary>
    private static NonNullTarget UncheckedTarget(NestedNonNullWalk walk, string part)
    {
        var where = walk.PartsDown >= InAnError
            ? "is read out of the Error of a Result, which the entry check does not look at"
            : $"lies more than {CageEntryContract.MaxDepth.ToString(CultureInfo.InvariantCulture)} parts inside a value that was checked only that deep";
        return walk.What with
        {
            What = $"'{part}' of {walk.What.Subject} must be non-null",
            Reason = $"'{part}' {where}, so nothing has checked it, and the code that reads it relies on its type. Test it for null here.",
        };
    }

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
            $"'{method.Name}' is proved as if the parts of 'this' that '{Shown(type)}' says are not null are not null.")
        {
            Declared = method.OriginalDefinition.ContainingType,
        }, depth: 0);
    }
}
