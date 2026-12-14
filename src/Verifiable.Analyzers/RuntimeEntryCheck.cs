namespace Verifiable.Analyzers;

/// <summary>How the run-time half of the cage entry contract checks a fact where a member starts (#323).</summary>
internal enum RuntimeEntryCheck
{
    /// <summary>The member's own <c>Spec.Requires</c> and <c>Spec.RequiresWhen</c> calls, compiled in with <c>VERIFIABLE_RUNTIME_CHECKS</c>.</summary>
    SpecRequiresCall,

    /// <summary>The member's generated entry guard (<see cref="EntryGuardEmitter"/>), called as its first statement.</summary>
    EntryGuard,
}
