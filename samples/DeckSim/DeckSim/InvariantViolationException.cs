namespace DeckSim;

/// <summary>Thrown when a run breaks one of the spec's invariants (INV-1..INV-5, VC-1..VC-3).</summary>
public sealed class InvariantViolationException(string message) : Exception(message);
