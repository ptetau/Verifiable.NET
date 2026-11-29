// Rows that leave April uncovered: the build must fail (VER204), not return the March row for April.
// @expect: rejected
// @no-witness: the generated lookup returns the first row's value in the gap and has no contract saying otherwise
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[ValueTable("2026-01-01", 100, To = "2026-03-31")]
[ValueTable("2026-05-01", 120)]
public static partial class R3GapRate { }
