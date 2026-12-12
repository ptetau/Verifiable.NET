namespace Verifiable.Query;

/// <summary>What an error report says it was about: the claim, its assumption and reason, and the symbol or type.</summary>
internal sealed record ReportSubject(string Claim, string? Assume, string? Because, string? Target)
{
    /// <summary>Only a target.</summary>
    public static ReportSubject OfTarget(string? target) => new(string.Empty, null, null, target);
}
