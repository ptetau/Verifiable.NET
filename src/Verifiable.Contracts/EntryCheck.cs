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
    private readonly string _member;
    private HashSet<Visit>? _visited;

    /// <summary>Starts the checks of the member <paramref name="member"/> (<c>Type.Member</c>).</summary>
    /// <param name="member">The member whose entry is checked, for the message.</param>
    public EntryCheck(string member) => _member = member;

    /// <summary>
    /// Whether the object <paramref name="value"/> is reached for the first time in this run by the checks numbered
    /// <paramref name="checker"/>, so its parts are to be checked. A graph that reaches an object twice the same way, or
    /// holds a cycle, is checked once per object and way.
    /// </summary>
    /// <param name="value">An object the guard reached.</param>
    /// <param name="checker">Which checks reach it (those of a declared type, under the facts of its place).</param>
    /// <returns><see langword="true"/> the first time, then <see langword="false"/>.</returns>
    /// <exception cref="PreconditionViolationException">When the value nests too deep to check on this thread's stack.</exception>
    public bool Enter(object value, int checker)
    {
        Step();
        _visited ??= [];
        return _visited.Add(new Visit(value, checker));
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

    /// <summary>An object reached by one checker, compared by reference.</summary>
    private readonly struct Visit : IEquatable<Visit>
    {
        private readonly object _value;
        private readonly int _checker;

        public Visit(object value, int checker)
        {
            _value = value;
            _checker = checker;
        }

        public bool Equals(Visit other) => ReferenceEquals(_value, other._value) && _checker == other._checker;

        public override bool Equals(object? obj) => obj is Visit other && Equals(other);

        public override int GetHashCode() => RuntimeHelpers.GetHashCode(_value) * 31 + _checker;
    }
}
