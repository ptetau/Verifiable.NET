using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Verifiable.CodeFixes.Tests.RuledFormHarness;

namespace Verifiable.CodeFixes.Tests;

/// <summary>#366, S4: every ruled type of the samples checks its rule when a value is built, and the samples are proved so.</summary>
public class RuledFormSampleTests
{
    [Theory]
    [InlineData("AccountingApp/AccountingApp.Shared/", "LedgerEngine.cs")]
    [InlineData("InventoryPricing/", "PricingEngine.cs")]
    [InlineData("TodoApp/TodoApp.Shared/", "TodoEngine.cs")]
    public async Task ASample_IsProved_AndHasNoRuledTypeLeftToRewrite(string folder, string engine)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Verifiable.NET.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("No Verifiable.NET.sln above the tests.");
        }

        var sources = new[] { "DomainTypes.cs", engine }
            .Select(file => new Source("Sample", file, File.ReadAllText(Path.Combine(root.FullName, "samples", folder, file))))
            .Append(new Source("Sample", "Usings.cs", "global using System; global using System.Collections.Generic; global using System.Linq;"))
            .ToList();
        var errors = await ErrorsAsync(sources);
        Assert.True(errors.Count == 0, string.Join('\n', errors));
        Assert.Equal(0, (await FixAsync(sources)).Reports);
    }
}
