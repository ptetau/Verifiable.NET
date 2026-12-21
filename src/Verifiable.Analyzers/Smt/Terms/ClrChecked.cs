using System.Collections.Generic;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The result of a checked operation: the exact value (not reduced into range, as the model keeps it while the overflow
/// obligation is open) and the obligations that make it safe.
/// </summary>
internal sealed record ClrChecked(SmtTerm Exact, IReadOnlyList<ClrObligation> Obligations);
