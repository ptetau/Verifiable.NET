using System;

namespace Verifiable.Analyzers.Smt;

/// <summary>A term was built from operands of the wrong sort.</summary>
internal sealed class SmtSortException(string message) : Exception(message);
