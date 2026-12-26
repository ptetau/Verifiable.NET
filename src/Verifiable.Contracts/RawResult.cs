namespace Verifiable.Contracts;

/// <summary>
/// The raw form of a <see cref="Result{T, TError}"/> parameter of an <c>[InboundPort]</c>: what a shell reads from
/// outside. A successful one has <see cref="Value"/> and no <see cref="Error"/>, a failed one the other way round. The
/// port answers anything else with a <see cref="ContractViolation"/>.
/// </summary>
/// <typeparam name="TValue">The raw form of the success payload.</typeparam>
/// <typeparam name="TError">The raw form of the error payload.</typeparam>
public sealed class RawResult<TValue, TError>
{
    /// <summary>Gets or sets which side the result is. It has no default: a raw form that does not say is refused.</summary>
    public bool? IsSuccess { get; set; }

    /// <summary>Gets or sets the raw success payload.</summary>
    public TValue? Value { get; set; }

    /// <summary>Gets or sets the raw error payload.</summary>
    public TError? Error { get; set; }
}
