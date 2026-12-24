using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// #394. Another assembly's <c>VerifiableContractMetadata</c> entries are read in one place, <c>CheckedCodeRules</c>,
/// which gives none of an unbelieved record. A reader that picks them out itself needs the attribute's name, so the
/// files that hold the name are listed here, each with why it does not read another assembly's entries.
/// </summary>
public class MetadataGateTests
{
    private static readonly string[] MayName =
    [
        "Verifiable.Analyzers/CheckedCodeRules.cs",             // the gate, and the source's own hand-written entries
        "Verifiable.Analyzers/ContractMetadataAuthorAnalyzer.cs", // VER108, this compilation's source
        "Verifiable.Analyzers/ProofSuppressionAuditor.cs",        // whether the contracts library is referenced
        "Verifiable.Analyzers/VerifiedBuildGenerator.cs",         // the writer
        "Verifiable.Generators/TypeRefHelper.cs",                 // the writers' constant
    ];

    [Fact]
    public void OnlyTheGateReadsMetadataEntries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Verifiable.NET.sln")))
        {
            root = root.Parent;
        }

        var src = Path.Combine(root.FullName, "src");
        var naming = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.Contains("Verifiable.Contracts", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("\"Verifiable.Contracts.VerifiableContractMetadataAttribute\"", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'));
        Assert.All(naming, f => Assert.Contains(f, MayName));
    }
}
