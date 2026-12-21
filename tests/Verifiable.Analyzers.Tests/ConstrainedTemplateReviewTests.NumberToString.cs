using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #356: the template's parameterless <c>ToString()</c> of an alias over a number follows the underlying one. The six unsigned
/// integers' is total (never reads the culture), so an alias over one of them is lifted (#353); an alias over a signed
/// integer or a floating point type stays refused (witness: <c>Bcl/NumberToStringCultureWitnessTests</c>).
/// </summary>
public partial class ConstrainedTemplateReviewTests
{
    [Theory]
    [InlineData("byte", "same")]
    [InlineData("ushort", "same")]
    [InlineData("uint", "same")]
    [InlineData("uint", "metadata")]
    [InlineData("ulong", "same")]
    public async Task ToStringOfAnAliasOverAnUnsignedInteger_IsTrusted(string underlying, string setup)
    {
        var diags = await AnalyzeAppAsync(ToStringLibrary(underlying), ToStringApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.False(ErrorIn(diags, "P.S"), Show(diags));
        Assert.False(ToStringRefused(diags), Show(diags));
        Assert.Contains(GeneratedIds(AnalyzerTestHarness.LibraryCompilation(ToStringLibrary(underlying), "ToStringLib", buildProperties: null, generators: null, extraReferences: null)),
            id => string.Equals(id, "M:T.A.ToString", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sbyte", "same")]
    [InlineData("short", "same")]
    [InlineData("long", "same")]
    [InlineData("nint", "same")]
    [InlineData("System.Int128", "same")]
    [InlineData("float", "same")]
    [InlineData("decimal", "same")]
    [InlineData("System.Half", "same")]
    [InlineData("System.Numerics.BigInteger", "same")]
    public async Task ToStringOfAnAliasOverASignedOrFloatingNumber_StaysRefused(string underlying, string setup)
    {
        var diags = await AnalyzeAppAsync(ToStringLibrary(underlying), ToStringApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.S"), Show(diags));
        Assert.True(ToStringRefused(diags), Show(diags));
    }

    /// <summary>
    /// An alias over <c>nuint</c> or <c>UInt128</c> is refused for another reason, which #356 does not change: the template is
    /// not built for those underlying types (#343, <c>IsTemplateUnderlyingType</c>), so none of its members is trusted.
    /// </summary>
    [Theory]
    [InlineData("nuint")]
    [InlineData("System.UInt128")]
    public async Task ToStringOfAnAliasOverNuintOrUInt128_StaysRefusedAsAnUnsupportedTemplate(string underlying)
    {
        var diags = await AnalyzeAppAsync(ToStringLibrary(underlying), ToStringApp, "same");
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.S"), Show(diags));
    }
}
