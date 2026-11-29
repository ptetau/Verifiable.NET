// Guid.CreateVersion7() reads ambient clock and PRNG state, violating determinism (VER004), just like Guid.NewGuid().
// @expect: rejected
// @no-witness: Ambient authority (non-determinism) is a gatekeeper rule (VER004) rather than a contract violation on a single run.
using System;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class GuidCreateVersion7
{
    public static Guid Next()
    {
        Spec.Ensures<Guid>(r => true, "Returns a non-deterministic v7 UUID.");
        return Guid.CreateVersion7();
    }
}
