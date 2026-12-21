namespace Verifiable.Analyzers.Smt;

/// <summary>A safety goal a checked operation owes: its kind as the obligations are named (<c>Overflow</c> or <c>DivisionByZero</c>) and the term that must hold.</summary>
internal sealed record ClrObligation(string Kind, SmtTerm Goal);
