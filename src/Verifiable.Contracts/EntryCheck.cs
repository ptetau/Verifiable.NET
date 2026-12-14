using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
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
    /// The objects found to keep every fact of one checker while a guard runs on this thread, shared by the guards that run
    /// inside it (those of the <c>[Invariant]</c> members and rules it evaluates), so that each object is checked once per
    /// checker however many guards reach it. Cleared when the outermost guard ends.
    /// </summary>
    [ThreadStatic]
    private static Shared? t_shared;

    private readonly string _member;
    private readonly Type _holder;
    private readonly Shared _shared;

    /// <summary>The objects whose checks are under way, outermost first, and the depth each is at.</summary>
    private readonly List<Visit> _frames = [];
    private readonly Dictionary<Visit, int> _underWay = [];

    /// <summary>Objects checked in this run whose checks reached an object still under way above them (a cycle).</summary>
    private HashSet<Visit>? _finished;

    /// <summary>The shallowest depth of an object under way that a check reached again, since it was last cleared.</summary>
    private int _lowest = int.MaxValue;

    /// <summary>Starts the checks of the member <paramref name="member"/> (<c>Type.Member</c>), by the checkers of <paramref name="holder"/>.</summary>
    /// <param name="member">The member whose entry is checked, for the message.</param>
    /// <param name="holder">The generated class whose checkers run: checker numbers are its own.</param>
    public EntryCheck(string member, Type holder)
    {
        _member = member;
        _holder = holder;
        _shared = Join();
    }

    /// <summary>Ends this run of the guard (in a <see langword="finally"/>, so also when a check fails).</summary>
    public void End() => Leave(_shared);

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
    /// not checked by it yet in this guard or a guard running around it, and not under way (a cycle). A graph that reaches an
    /// object twice the same way, or holds a cycle, is checked once per object and checker. Each <see langword="true"/> is
    /// followed by <see cref="Exit"/> once its checks are done.
    /// </summary>
    /// <param name="value">An object the guard reached.</param>
    /// <param name="checker">Which checks reach it (those of a declared type, under the facts of its place).</param>
    /// <returns><see langword="true"/> the first time, then <see langword="false"/>.</returns>
    /// <exception cref="PreconditionViolationException">When the value nests too deep to check on this thread's stack.</exception>
    public bool Enter(object value, int checker)
    {
        Step();
        var visit = new Visit(value, _holder, checker);
        if (_shared.Done.Contains(visit))
        {
            return false;
        }

        if (_finished?.Contains(visit) == true)
        {
            // It rests on an object that was under way when it was checked: so does whatever reaches it now, for this run.
            _lowest = -1;
            return false;
        }

        if (_underWay.TryGetValue(visit, out var depth))
        {
            _lowest = Math.Min(_lowest, depth);
            return false;
        }

        _underWay[visit] = _frames.Count;
        _frames.Add(visit);
        return true;
    }

    /// <summary>
    /// Records that the checks <see cref="Enter"/> started for <paramref name="value"/> passed. They hold for good, for every
    /// guard on this thread, unless they reached an object whose own checks were still under way above it (a cycle): those
    /// facts were not all checked yet, so only this run skips the object again.
    /// </summary>
    /// <param name="value">The object <see cref="Enter"/> was given.</param>
    /// <param name="checker">The checker <see cref="Enter"/> was given.</param>
    public void Exit(object value, int checker)
    {
        var visit = new Visit(value, _holder, checker);
        var depth = _frames.Count - 1;
        _frames.RemoveAt(depth);
        _underWay.Remove(visit);
        if (_lowest >= depth)
        {
            _shared.Done.Add(visit);
            if (_lowest == depth)
            {
                _lowest = int.MaxValue;
            }
        }
        else
        {
            (_finished ??= []).Add(visit);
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
        public HashSet<Visit> Done { get; } = [];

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
