using System;
using System.ComponentModel;

namespace Verifiable.Contracts;

/// <summary>What a generated construction check (<c>VerifiableEntry.Built</c>) throws. Only generated code uses it.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ConstructionCheck
{
    /// <summary>
    /// The exception a broken <c>[TypeAlias]</c> throws too. Its <c>Data["Verifiable.Rule"]</c> names the rule or part that
    /// refused the value, which gates and <c>data check</c> report.
    /// </summary>
    /// <param name="rule">The rule or part.</param>
    /// <param name="message">What does not hold.</param>
    /// <param name="inner">What checking it threw, if it threw.</param>
    [PureAxiom]
    public static ArgumentOutOfRangeException Refused(string rule, string message, Exception? inner)
    {
        var error = inner is null ? new ArgumentOutOfRangeException(null, message) : new ArgumentOutOfRangeException(message, inner);
        error.Data["Verifiable.Rule"] = rule;
        return error;
    }
}
