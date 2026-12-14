namespace Verifiable.Analyzers;

/// <summary>
/// The settings that add entry facts: <c>VerifiableClosedEnums</c>, and <c>VerifiableNonDefaultImmutableArrays</c> (or the
/// <c>verifiable.non_default_immutable_arrays</c> setting of the file that declares the member entered).
/// </summary>
internal readonly record struct CageEntrySettings(bool ClosedEnums, bool NonDefaultArrays);
