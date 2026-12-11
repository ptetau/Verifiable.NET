using System.IO;
using Verifiable.Analyzers.Tests.TranslationValidation;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>The nightly progress file (#294) lands where the workflow uploads it from, not next to the test binaries.</summary>
public sealed class TvProgressTests
{
    [Fact]
    public void RelativePath_IsTakenFromTheRepositoryRoot()
    {
        var resolved = TvProgress.ResolvePath(Path.Combine("TestResults", "tv-progress.log"));

        var root = Path.GetDirectoryName(Path.GetDirectoryName(resolved))!;
        Assert.True(File.Exists(Path.Combine(root, "Verifiable.NET.sln")), $"'{resolved}' is not under the repository root.");
    }

    [Fact]
    public void AbsolutePath_IsKept()
    {
        var absolute = Path.Combine(Path.GetTempPath(), "tv-progress.log");

        Assert.Equal(absolute, TvProgress.ResolvePath(absolute));
    }
}
