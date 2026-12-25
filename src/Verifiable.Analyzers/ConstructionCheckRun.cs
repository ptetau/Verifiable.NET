namespace Verifiable.Analyzers;

/// <summary>Whether a construction runs a construction check, <c>VerifiableEntry.Built(this)</c> (#366).</summary>
internal enum ConstructionCheckRun
{
    /// <summary>No constructor it runs ends with the check.</summary>
    None,

    /// <summary>The constructor itself ends with it, and no constructor it chains into does.</summary>
    Own,

    /// <summary>A constructor it chains into ends with it, on a value the outer one has not finished.</summary>
    Chained,
}
