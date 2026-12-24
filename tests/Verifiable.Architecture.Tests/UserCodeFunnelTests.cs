using System.Text.RegularExpressions;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// #330: the prover's lowerer has one funnel for running user code, <c>EnterUserCode</c> in
/// <c>CfgSsaLowerer.Funnel.cs</c>. A source scan: the checks the funnel owns are called from nowhere else, and each place
/// that leaves a part out is a row here. The tables may only shrink: a new row is a new way past the funnel.
/// </summary>
public sealed partial class UserCodeFunnelTests
{
    private const string Funnel = "Verifiable.Analyzers/Smt/CfgSsaLowerer.Funnel.cs";

    private static readonly string[] FunnelOnly =
    [
        "RequireCheckedCode", "RefuseStaticDispatch", "CheckRecursiveCall", "EmitReceiverValidityObligations",
        "BindCalleeParameters", "ShareLargeCallOperands", "RefuseUnmodelledImplementationCall",
    ];

    /// <summary>The call checks that a path outside the funnel still runs on its own, by the method that runs them.</summary>
    private static readonly string[] Outside =
    [
        "CfgSsaLowerer.Calls.cs LowerGeneratedFrom CheckMethodRequires x1",
        "CfgSsaLowerer.Calls.cs CheckMethodRequires CheckMethodRequires x1", // the overload that binds the parameters
        "CfgSsaLowerer.Equality.cs LowerSourceConstructor CheckMethodRequires x1", // constructor expansion
        "CfgSsaLowerer.Validity.cs CheckConstructorCall CheckMethodRequires x1", // `new`
        "CfgSsaLowerer.Validity.cs CheckConstructorCall EmitArgumentValidityObligations x1", // `new`
    ];

    /// <summary>The sites that enter the funnel and leave a part out.</summary>
    private static readonly string[] Omissions =
    [
        "CfgSsaLowerer.Calls.cs LowerHelperCallCore CheckedCode|Recursion|ReceiverValidity x1", // a call in a contract
        "CfgSsaLowerer.Construction.cs LowerObjectCreation CallBlock x1", // `new`
        "CfgSsaLowerer.cs RefuseCompoundConversion CallBlock x1", // refused next
        "CfgSsaLowerer.cs LowerPropertyReference CallBlock x1", // a getter
        "CfgSsaLowerer.cs ResolveMemberAccess CallBlock x1", // the inlined getter
        "CfgSsaLowerer.cs LowerIndexerRead CallBlock x1", // before the accessor is known to be proved
        "CfgSsaLowerer.cs RefuseAccessorPrecondition CallBlock x1", // set and init
    ];

    [Fact]
    public void The_funnels_checks_are_called_only_by_the_funnel()
    {
        var strays = Calls(FunnelOnly).Where(c => !c.StartsWith(Path.GetFileName(Funnel) + " ", StringComparison.Ordinal));
        Assert.Empty(strays);
    }

    [Fact]
    public void Call_checks_outside_the_funnel_are_the_listed_ones()
    {
        var actual = Calls(["CheckMethodRequires", "EmitArgumentValidityObligations"])
            .Where(c => !c.StartsWith(Path.GetFileName(Funnel) + " ", StringComparison.Ordinal));
        Assert.Equal(Outside.Order(StringComparer.Ordinal), actual, StringComparer.Ordinal);
    }

    [Fact]
    public void Each_site_that_omits_a_part_is_listed()
    {
        var actual = Tally(Sources().Where(s => !string.Equals(s.File, Path.GetFileName(Funnel), StringComparison.Ordinal)).SelectMany(s => OmissionSite.Matches(s.Code).Select(m =>
        {
            var parts = string.Join('|', OmittedPart.Matches(m.Value).Select(p => p.Groups["part"].Value));
            return $"{s.File} {EnclosingMethod(s.Code, m.Index)} {parts}";
        })));
        Assert.Equal(Omissions.Order(StringComparer.Ordinal), actual, StringComparer.Ordinal);
    }

    private static List<string> Calls(string[] names) => Tally(
        from source in Sources()
        from name in names
        from Match call in Regex.Matches(source.Code, $@"(?<![\w.]){name}\s*\(", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
        where !IsDeclaration(source.Code, call.Index)
        select $"{source.File} {EnclosingMethod(source.Code, call.Index)} {name}");

    private static List<string> Tally(IEnumerable<string> rows) =>
        rows.GroupBy(r => r, StringComparer.Ordinal).Select(g => $"{g.Key} x{g.Count()}").Order(StringComparer.Ordinal).ToList();

    private static IEnumerable<(string File, string Code)> Sources() =>
        Directory.EnumerateFiles(Path.Combine(CodeScanner.SourceRoot(), "Verifiable.Analyzers", "Smt"), "CfgSsaLowerer*.cs")
            .Select(path => (Path.GetFileName(path), CodeScanner.CodeOnly(File.ReadAllText(path))));

    private static bool IsDeclaration(string code, int at) =>
        Declaration.Matches(code).Any(d => d.Groups["name"].Index == at);

    private static string EnclosingMethod(string code, int at) =>
        Declaration.Matches(code).Last(d => d.Index < at).Groups["name"].Value;

    /// <summary>A method declaration's first line: a modifier, then its name before the parameter list.</summary>
    [GeneratedRegex(@"^[ \t]*(?:private|internal|public|protected)\s[^=;{\r\n]*?\b(?<name>\w+)(?:<[^>\r\n]*>)?\(", RegexOptions.Multiline | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Declaration { get; }

    /// <summary>A funnel site that names what it leaves out: an <c>Omits</c> expression other than <c>Omits.None</c>.</summary>
    [GeneratedRegex(@"Omits\.(?!None)\w+(?:\s*\|\s*Omits\.\w+)*", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OmissionSite { get; }

    [GeneratedRegex(@"Omits\.(?<part>\w+)", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OmittedPart { get; }
}
