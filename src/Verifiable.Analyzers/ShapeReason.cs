namespace Verifiable.Analyzers;

/// <summary>
/// One reason a type does not pass. Every reason keeps the entry walk. <see cref="Refuses"/> also marks it as one that can
/// become an error. Only a member that a rule reads loses <see langword="init"/> and <see langword="set"/>, so a reason
/// about a member that no rule is seen to read never refuses.
/// </summary>
internal readonly record struct ShapeReason(ShapeReasonKind Kind, string Text, bool Refuses);
