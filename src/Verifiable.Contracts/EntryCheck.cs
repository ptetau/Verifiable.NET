using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Verifiable.Contracts;

/// <summary>
/// One run of a generated entry guard (#323): the state a guard keeps while it checks the facts a proved member assumes
/// of its receiver and parameters, and of every part of them, where the member starts. Only generated code uses it.
/// </summary>
/// <remarks>
/// A guard is generated for a member that calls it as its first statement (<c>VerifiableEntry.Member(...)</c>), and runs
/// only in a build with <c>&lt;VerifiableRuntimeBoundaryChecks&gt;true&lt;/VerifiableRuntimeBoundaryChecks&gt;</c>. A fact
/// that does not hold throws <see cref="PreconditionViolationException"/>, as a broken <see cref="Spec.Requires"/> does.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EntryCheck
{
    /// <summary>
    /// The state of the checks of the guards running on this thread: the outermost one, and those that run inside it (the
    /// guards of the <c>[Invariant]</c> members and rules it evaluates), which carry on the same walk. Each object found to
    /// keep its facts is checked once per checker however many guards reach it. A guard that meets an object its own checks
    /// have under way (a cycle) does not check it again; a guard that meets one another guard's checks have under way (a
    /// rule that hands its own value, or a value that reaches it, to a guarded member) fails, since the member would run on
    /// facts not checked yet. Forgotten when the outermost guard ends.
    /// </summary>
    /// <remarks>
    /// Sharing what was found to hold is sound because nothing a guard runs can change what was checked: the guard reads fields, the items of
    /// framework collections whose enumeration runs no code of the program, and calls only rules that are proved (an
    /// <c>[Invariant]</c> member, an <c>IsValid</c>), and proved code writes no state (<c>VER001</c>) and calls nothing that
    /// is not proved (<c>VER006</c>). The generator reports any other part as a gap (<c>VER009</c>).
    /// </remarks>
    [ThreadStatic]
    private static Shared? t_shared;

    private readonly string _member;
    private readonly Type _holder;
    private readonly Shared _shared;

    /// <summary>The depth the walk was at when this guard started.</summary>
    private readonly int _start;

    /// <summary>
    /// Objects this guard checked whose checks reached an object its own checks had under way (a cycle). They are not
    /// checked again by this guard, but another guard checks them, since what they rest on may still be under way.
    /// </summary>
    private readonly HashSet<Visit> _finished = [];

    /// <summary>Starts the checks of the member <paramref name="member"/> (<c>Type.Member</c>), by the checkers of <paramref name="holder"/>.</summary>
    /// <param name="member">The member whose entry is checked, for the message.</param>
    /// <param name="holder">The generated class whose checkers run: checker numbers are its own.</param>
    public EntryCheck(string member, Type holder)
    {
        _member = member;
        _holder = holder;
        _shared = Join();
        _start = _shared.Depth;
    }

    /// <summary>
    /// Ends this run of the guard (in a <see langword="finally"/>, so also when a check fails): whatever it left under way
    /// when a check threw is dropped, so it can never be taken for checked or under way later.
    /// </summary>
    public void End()
    {
        var shared = _shared;
        foreach (var stale in shared.UnderWay.Where(e => ReferenceEquals(e.Value.Guard, this)).Select(e => e.Key).ToList())
        {
            shared.UnderWay.Remove(stale);
        }

        shared.Depth = _start;
        if (shared.Lowest >= _start)
        {
            shared.Lowest = int.MaxValue;
        }

        Leave(shared);
    }

    /// <summary>The state of the guards running on this thread, with one more guard running.</summary>
    private static Shared Join()
    {
        var shared = t_shared ??= new Shared();
        shared.Guards++;
        return shared;
    }

    /// <summary>One guard fewer runs on this thread: when none is left, what they checked is forgotten.</summary>
    private static void Leave(Shared shared)
    {
        if (--shared.Guards == 0)
        {
            t_shared = null;
        }
    }

    /// <summary>
    /// Whether the object <paramref name="value"/> is still to be checked by the checker numbered <paramref name="checker"/>:
    /// not checked by it yet by the guards running on this thread, and not under way. Each <see langword="true"/> is followed
    /// by <see cref="Exit"/> once its checks are done. An object another guard's checks have under way fails.
    /// </summary>
    /// <param name="value">An object the guard reached.</param>
    /// <param name="checker">Which checks reach it (those of a declared type, under the facts of its place).</param>
    /// <returns><see langword="true"/> the first time, then <see langword="false"/>.</returns>
    /// <exception cref="PreconditionViolationException">
    /// When the value nests too deep to check on this thread's stack, or another guard's checks have it under way.
    /// </exception>
    public bool Enter(object value, int checker)
    {
        Step();
        var visit = new Visit(value, _holder, checker);
        var shared = _shared;
        if (shared.Done.Contains(visit))
        {
            return false;
        }

        if (shared.UnderWay.TryGetValue(visit, out var under))
        {
            if (!ReferenceEquals(under.Guard, this))
            {
                throw new PreconditionViolationException(
                    "a rule checked by an outer guard reached `" + _member + "` with a value whose checks are still under way, so its proof would rest on facts not checked yet",
                    clause: null);
            }

            shared.Lowest = Math.Min(shared.Lowest, under.Depth);
            return false;
        }

        if (_finished.Contains(visit))
        {
            // It rests on an object that was under way when it was checked: so does whatever reaches it now.
            shared.Lowest = -1;
            return false;
        }

        shared.UnderWay[visit] = (shared.Depth, this);
        shared.Depth++;
        return true;
    }

    /// <summary>
    /// Records that the checks <see cref="Enter"/> started for <paramref name="value"/> passed. They are taken to hold for the
    /// rest of the walk; whatever reaches the object again skips it. An object whose checks reached an object still under
    /// way above it (a cycle) taints what reaches it, since that object's facts were not all checked yet.
    /// </summary>
    /// <param name="value">The object <see cref="Enter"/> was given.</param>
    /// <param name="checker">The checker <see cref="Enter"/> was given.</param>
    public void Exit(object value, int checker)
    {
        var visit = new Visit(value, _holder, checker);
        var shared = _shared;
        shared.Depth--;
        shared.UnderWay.Remove(visit);
        if (shared.Lowest >= shared.Depth)
        {
            shared.Done.Add(visit);
            if (shared.Lowest == shared.Depth)
            {
                shared.Lowest = int.MaxValue;
            }
        }
        else
        {
            _finished.Add(visit);
        }
    }

    /// <summary>
    /// Checks there is room on the stack to check one more nested value, which a value that nests without end (through
    /// structs that hold arrays, say) runs out of: such a value cannot be checked, so it does not pass.
    /// </summary>
    /// <exception cref="PreconditionViolationException">When the value nests too deep to check on this thread's stack.</exception>
    public void Step()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new PreconditionViolationException(
                "the arguments of `" + _member + "` nest too deep to check the facts its proof assumes where it starts", clause: null);
        }
    }

    /// <summary>Throws for the fact <paramref name="fact"/> of the value at <paramref name="path"/>, which does not hold.</summary>
    /// <param name="path">Where the value is: a parameter and the parts read to reach it (<c>order.Lines[i]</c>).</param>
    /// <param name="fact">What does not hold of it (<c>is not null</c>).</param>
    /// <exception cref="PreconditionViolationException">Always.</exception>
    [DoesNotReturn]
    public void Fail(string path, string fact) => throw new PreconditionViolationException(Describe(path, fact), clause: null);

    /// <summary>
    /// Throws for the rule <paramref name="fact"/> of the value at <paramref name="path"/>, whose check threw
    /// <paramref name="inner"/>: a rule that cannot be evaluated does not hold.
    /// </summary>
    /// <param name="path">Where the value is.</param>
    /// <param name="fact">The rule that was checked.</param>
    /// <param name="inner">What its check threw.</param>
    /// <exception cref="PreconditionViolationException">Always.</exception>
    [DoesNotReturn]
    public void Fail(string path, string fact, Exception inner) =>
        throw new PreconditionViolationException(Describe(path, fact) + " (checking it threw " + inner.GetType().Name + ")", clause: null, inner);

    private string Describe(string path, string fact) =>
        "`" + path + "` " + fact + ", which the proof of `" + _member + "` assumes where it starts";

    /// <summary>The state the guards running on one thread share.</summary>
    private sealed class Shared
    {
        /// <summary>Objects found to keep every fact of a checker.</summary>
        public HashSet<Visit> Done { get; } = [];

        /// <summary>The objects whose checks are under way, the depth each is at, and the guard checking it.</summary>
        public Dictionary<Visit, (int Depth, EntryCheck Guard)> UnderWay { get; } = [];

        /// <summary>How many objects' checks are under way.</summary>
        public int Depth { get; set; }

        /// <summary>The shallowest depth of an object under way that a check reached again, since it was last cleared.</summary>
        public int Lowest { get; set; } = int.MaxValue;

        /// <summary>How many guards are running.</summary>
        public int Guards { get; set; }
    }

    /// <summary>An object reached by one checker of one generated class, compared by reference.</summary>
    private readonly struct Visit : IEquatable<Visit>
    {
        private readonly object _value;
        private readonly Type _holder;
        private readonly int _checker;

        public Visit(object value, Type holder, int checker)
        {
            _value = value;
            _holder = holder;
            _checker = checker;
        }

        public bool Equals(Visit other) => ReferenceEquals(_value, other._value) && _holder == other._holder && _checker == other._checker;

        public override bool Equals(object? obj) => obj is Visit other && Equals(other);

        public override int GetHashCode() => (RuntimeHelpers.GetHashCode(_value) * 31 + _holder.GetHashCode()) * 31 + _checker;
    }
}
