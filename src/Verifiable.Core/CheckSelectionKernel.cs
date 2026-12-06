namespace Verifiable.Core;

/// <summary>
/// What the analyzer does with one <c>[Verifiable]</c> method after lowering it to SMT.
/// </summary>
[Verifiable]
internal enum MethodCheck
{
    /// <summary>Lowering finished and found nothing to prove. Nothing is reported.</summary>
    NothingToProve = 0,

    /// <summary>Lowering finished. Every obligation it found goes to Z3.</summary>
    Prove = 1,

    /// <summary>
    /// Lowering stopped at code it cannot translate, so the method was not checked. <c>VER101</c> is an error, and the
    /// obligations found before the stop still go to Z3.
    /// </summary>
    UnsupportedError = 2
}

/// <summary>
/// Decides which <c>[Verifiable]</c> methods are checked, from what lowering them produced.
/// </summary>
/// <remarks>
/// Every <c>[Verifiable]</c> method is lowered. No method is skipped because of a guess about its source
/// code: a method is passed over in silence only when lowering it finished and found no obligation.
/// </remarks>
internal static class CheckSelectionKernel
{
    /// <summary>
    /// Chooses what to do with a method.
    /// </summary>
    /// <param name="obligationCount">Proof obligations lowering produced (before it stopped, if it failed).</param>
    /// <param name="loweringFailed">Whether lowering stopped at code it could not translate.</param>
    /// <param name="knownObligationSource">
    /// Decides nothing since #250: a method that cannot be translated is an error whatever it holds. It is kept so that
    /// the analyzer still builds against the frozen kernel (Verifiable.Analyzers.Bootstrap), where it made such a method
    /// with no obligation only a warning; the analyzer passes <paramref name="loweringFailed"/>, so both kernels agree.
    /// Remove it once this kernel is promoted.
    /// </param>
    internal static MethodCheck Select(int obligationCount, bool loweringFailed, bool knownObligationSource)
    {
        Spec.Requires(obligationCount >= 0, "An obligation count is never negative.");
        Spec.Ensures<MethodCheck>(
            r => (r == MethodCheck.NothingToProve) == (!loweringFailed && obligationCount == 0),
            "A method is passed over in silence only when it was lowered completely and has nothing to prove, so a skipped method can never hide an obligation.");
        Spec.Ensures<MethodCheck>(
            r => (r == MethodCheck.Prove) == (!loweringFailed && obligationCount > 0),
            "A fully lowered method with obligations has every one of them sent to Z3.");
        Spec.Ensures<MethodCheck>(
            r => (r == MethodCheck.UnsupportedError) == loweringFailed,
            "A method whose code cannot be translated was not checked, and that is always a build error: any caller, in this assembly or another, reached in any way, is proved as if the call returns normally, so no build may pass with such a method in it (#250).");

        if (loweringFailed) return MethodCheck.UnsupportedError;
        if (obligationCount > 0) return MethodCheck.Prove;
        return MethodCheck.NothingToProve;
    }
}
