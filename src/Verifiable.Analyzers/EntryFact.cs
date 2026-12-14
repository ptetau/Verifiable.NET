namespace Verifiable.Analyzers;

/// <summary>
/// One fact a crossing into proved code relies on: what it is, said of the value it is about, and whether it is about a
/// part of the value passed (a field, an element) rather than the value itself.
/// </summary>
internal readonly record struct EntryFact(CageEntryFact Fact, string Statement, bool AboutAPart);
