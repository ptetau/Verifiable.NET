using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;

namespace Verifiable.Query;

/// <summary>
/// Decides which syntax trees of a workspace are the author's code. One rule for every command: a tree is skipped only
/// when it is a Verifiable generator's own output (<see cref="VerifiableSymbolHelpers.IsVerifiableGeneratorOutput"/>) or one
/// of the query tool's own synthetic trees. A hand-written <c>*.g.cs</c> file is author code.
/// </summary>
internal static class SourceTrees
{
    private const string GlobalUsingsPath = "VerifiableQuery.GlobalUsings.g.cs";

    /// <summary>Whether <paramref name="tree"/> is code the author wrote, so its contracts belong in the query results.</summary>
    public static bool IsAuthorTree(SyntaxTree? tree) =>
        tree is not null &&
        !string.IsNullOrEmpty(tree.FilePath) &&
        !string.Equals(tree.FilePath, GlobalUsingsPath, StringComparison.Ordinal) &&
        !string.Equals(tree.FilePath, QueryExpressionBinder.ProbePath, StringComparison.Ordinal) &&
        !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree) &&
        !VerifiableSymbolHelpers.IsEntryGuardOutput(tree);
}
