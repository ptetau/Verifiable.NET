namespace Verifiable.Analyzers;

/// <summary>
/// The ways checked code makes a default that <see cref="AliasDefaults"/> refuses, carried by the diagnostic as <c>Way</c>.
/// Each has a row in <c>AliasDefaultTests</c>.
/// </summary>
internal enum AliasDefaultWay
{
    Value,
    ImplicitConstructor,
    UnsetMember,
    OrDefaultCall,
    GenericMember,
}
