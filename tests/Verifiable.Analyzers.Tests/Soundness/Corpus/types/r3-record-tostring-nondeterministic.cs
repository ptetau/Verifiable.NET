// A hand-written ToString on a [Verifiable] record reads the clock. The gatekeeper must see it (VER004): only the
// compiler's own ToString is left out. (Before #146 any method named ToString on a record was skipped.)
// @expect: rejected
// @no-witness: reading the clock is nondeterminism, which a single run cannot show as a broken contract.
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Stamp3(int V)
{
    public override string ToString() => DateTime.Now.Ticks.ToString();
}
