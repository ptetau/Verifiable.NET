using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #363, review of #435: a <c>[Verifiable]</c> member with no code (abstract, or partial with no implementation) still
/// makes its project one whose module initializers are checked. A native one does not, as before.
/// </summary>
public class RuntimeCalledScopeTests
{
    private const string Boot = """
        using System.Runtime.CompilerServices;
        using Verifiable.Contracts;
        static class Boot { [ModuleInitializer] public static void Go() => throw new System.InvalidOperationException(); }

        """;

    private static async Task<bool> RefusesBoot(string member) =>
        (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(Boot + member, [], AnalyzerTestHarness.CheckedBuild, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(true))
        .Any(d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, "VER006", StringComparison.Ordinal) &&
            d.ToString().Contains("Boot.Go", StringComparison.Ordinal));

    [Theory]
    [InlineData("public abstract class A { [Verifiable] public abstract int F(); }")]
    [InlineData("public static partial class A { [Verifiable] static partial void X(); }")]
    public async Task MemberWithNoCode_StillHasTheInitializerChecked(string member) =>
        Assert.True(await RefusesBoot(member).ConfigureAwait(true));

    [Theory]
    [InlineData("public static class A { [Verifiable] public static extern void F(); }")]
    [InlineData("public static partial class A { [Verifiable] static partial void X(); static extern partial void X(); }")]
    public async Task NativeMember_DoesNotHaveTheInitializerChecked(string member) =>
        Assert.False(await RefusesBoot(member).ConfigureAwait(true));
}
