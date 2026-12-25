using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;
using Counts = System.Collections.Generic.Dictionary<(string File, string Predicate), int>;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// The ratchet of #363. One function, <c>TrustClassifier.Classify</c>, answers "can the prover rely on this code?". The old
/// predicates (<c>IsProved</c>, <c>IsTrustedPureMethod</c>, <c>IsFramework</c> and the rest of <see cref="Predicates"/>) may
/// occur in <c>src/</c> only in the classifier files or in <see cref="Remaining"/>: file, then predicate, then the exact number of occurrences.
/// A definition counts as an occurrence, so the table reaches empty only when the predicates are deleted or private to the classifier.
/// <c>IsCandidate</c> and <c>IsMarkedUnprovedInChain</c> are not in the set: they feed diagnostics and answer no trust question, and
/// <c>ScopeTests</c> already fences them.
/// The count is exact in both directions, so the table can only shrink: a new call, a higher count, a lower count that was not
/// written down and an entry that no longer matches all fail. Matching reads code only (comments and the text of string literals
/// and preprocessor lines are dropped, the code inside an interpolation hole is kept) and matches whole identifiers: <c>IsProved</c> is not <c>IsProvedHere</c>.
/// </summary>
public sealed class TrustClassifierTests
{
    private static readonly string[] Predicates =
    [
        "IsProved", "IsTrustedPureMethod", "IsTrustedPropertyGetter", "IsCheckedHere", "IsCheckedOrTrusted",
        "IsCheckedByThisBuild", "IsCheckedSourceMember", "IsVerifiedScope", "IsInVerifiableScope", "IsUnprovedTemplateMember",
        "IsGeneratedConstrainedMember", "IsFramework", "IsFrameworkAssembly", "IsFrameworkType", "IsFrameworkMember",
        "IsFrameworkMethod", "IsUnmodelledFrameworkMember", "IsTrustedInvocation", "IsReliedOnHiddenCall",
        "IsTrustedStringMethod", "IsTrustedCalendarMethod",
    ];

    /// <summary>
    /// <c>IsTrusted</c> and <c>IsListed</c> are common names (<c>WindowsAcl.IsTrusted</c> is unrelated), so only <c>BclTrust.IsTrusted</c> and
    /// <c>BclTrust.IsListed</c> count, written either way: qualified anywhere, or bare inside <c>BclTrust.cs</c>. Their key is <c>BclTrust.IsTrusted</c>.
    /// </summary>
    private static readonly string[] BclPredicates = ["IsTrusted", "IsListed"];

    private const string BclFile = "BclTrust.cs";
    private const string BclQualifier = "BclTrust";

    /// <summary>The classifier. Occurrences here are the point of the exercise and are not counted.</summary>
    private static readonly string[] ClassifierFiles =
    [
        "Verifiable.Analyzers/TrustClass.cs",
        "Verifiable.Analyzers/TrustClassifier.cs",
        "Verifiable.Analyzers/TrustContext.cs",
        "Verifiable.Analyzers/DotNetIdentity.cs",
    ];

    /// <summary>
    /// One row for each file (relative to <c>src/</c>) and predicate, with the exact number of occurrences, definitions included.
    /// SHRINK-ONLY, by decision of the repository owner (tracker #378): this list lives in the test project, not in <c>build/quality/</c>.
    /// A pull request may only remove entries or lower a number, because each migration slice of #363 moves callers to
    /// <c>TrustClassifier.Classify</c> and then lowers its entries. Never add an entry or raise a number to make a call pass: ask the classifier.
    /// Nothing mechanical stops a PR from adding or raising an entry (it is plain test code), so a reviewer must read the diff of this table
    /// and accept only deleted rows or lowered numbers.
    /// </summary>
    private static readonly (string File, string Predicate, int Count)[] Remaining =
    [
        ("Verifiable.Analyzers/Bcl/BclTrust.cs", "BclTrust.IsListed", 1),
        ("Verifiable.Analyzers/Bcl/BclTrust.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Analyzers/Bcl/BclTrust.cs", "IsFrameworkMember", 1),
        ("Verifiable.Analyzers/Bcl/BclTrust.cs", "IsFrameworkType", 1),
        ("Verifiable.Analyzers/CageEntryContract.cs", "IsFrameworkType", 2),
        ("Verifiable.Analyzers/CageEntryContract.cs", "IsGeneratedConstrainedMember", 1),
        ("Verifiable.Analyzers/CageEntryContract.cs", "IsProved", 3),
        ("Verifiable.Analyzers/CallTrustContext.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Analyzers/CallTrustContext.cs", "IsFrameworkMember", 1),
        ("Verifiable.Analyzers/CallTrustContext.cs", "IsGeneratedConstrainedMember", 1),
        ("Verifiable.Analyzers/CallTrustContext.cs", "IsUnprovedTemplateMember", 1),
        ("Verifiable.Analyzers/CertainValues.cs", "IsFrameworkMember", 2),
        ("Verifiable.Analyzers/CertainValues.cs", "IsGeneratedConstrainedMember", 1),
        ("Verifiable.Analyzers/CheckedCodeRules.cs", "IsFramework", 4),
        ("Verifiable.Analyzers/CheckedCodeRules.cs", "IsFrameworkAssembly", 2),
        ("Verifiable.Analyzers/ClauseCatalog.cs", "IsProved", 2),
        ("Verifiable.Analyzers/EntryGuardEmitter.cs", "IsProved", 3),
        ("Verifiable.Analyzers/GeneratedCodeExemptions.cs", "IsFramework", 1),
        ("Verifiable.Analyzers/InboundBoundaryAnalyzer.cs", "IsProved", 3),
        ("Verifiable.Analyzers/MigrationAnalyzer.cs", "IsProved", 1),
        ("Verifiable.Analyzers/ProofSuppressionAuditor.cs", "IsProved", 3),
        ("Verifiable.Analyzers/Smt/CalendarArithmetic.cs", "BclTrust.IsListed", 1),
        ("Verifiable.Analyzers/Smt/CalendarArithmetic.cs", "IsFrameworkMember", 1),
        ("Verifiable.Analyzers/Smt/CalendarArithmetic.cs", "IsTrustedCalendarMethod", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Bcl.cs", "IsFrameworkType", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calendar.cs", "IsTrustedCalendarMethod", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calls.cs", "IsProved", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calls.cs", "IsTrustedPureMethod", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calls.cs", "IsUnmodelledFrameworkMember", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Construction.cs", "IsGeneratedConstrainedMember", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Equality.cs", "IsFrameworkType", 4),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Equality.cs", "IsGeneratedConstrainedMember", 4),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Equality.cs", "IsTrustedPureMethod", 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Finally.cs", "IsProved", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Loops.cs", "IsProved", 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.NonNullHandOff.cs", "IsProved", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.SizeLimits.cs", "IsFrameworkMethod", 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.TypeFacts.cs", "IsProved", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsCheckedHere", 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsFramework", 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsGeneratedConstrainedMember", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsProved", 4),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsTrustedPureMethod", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", "IsUnprovedTemplateMember", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Validity.cs", "IsFramework", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Validity.cs", "IsFrameworkMethod", 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.WideIntegers.cs", "IsFramework", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", "IsFramework", 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", "IsFrameworkMethod", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", "IsFrameworkType", 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", "IsProved", 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", "IsTrustedPropertyGetter", 1),
        ("Verifiable.Analyzers/Smt/StructuralModel.cs", "IsFrameworkType", 5),
        ("Verifiable.Analyzers/Smt/StructuralModel.cs", "IsGeneratedConstrainedMember", 2),
        ("Verifiable.Analyzers/Smt/VerifiableSmtAnalyzer.MethodProver.cs", "IsProved", 1),
        ("Verifiable.Analyzers/SpecQualityAnalyzer.cs", "IsProved", 1),
        ("Verifiable.Analyzers/StaticInitialization.cs", "BclTrust.IsListed", 1),
        ("Verifiable.Analyzers/StaticInitialization.cs", "IsFrameworkMember", 5),
        ("Verifiable.Analyzers/StaticInitialization.cs", "IsTrustedPropertyGetter", 1),
        ("Verifiable.Analyzers/StorageAnalysis.Defaults.cs", "IsFrameworkType", 1),
        ("Verifiable.Analyzers/StringIntrinsics.cs", "BclTrust.IsListed", 1),
        ("Verifiable.Analyzers/StringIntrinsics.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Analyzers/StringIntrinsics.cs", "IsFrameworkMember", 2),
        ("Verifiable.Analyzers/StringIntrinsics.cs", "IsTrustedStringMethod", 1),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", "IsFrameworkMember", 2),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", "IsFrameworkType", 1),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", "IsReliedOnHiddenCall", 2),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", "IsTrustedPropertyGetter", 1),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsFrameworkMember", 2),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsFrameworkType", 4),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsGeneratedConstrainedMember", 3),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsProved", 5),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsTrustedPropertyGetter", 1),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsTrustedPureMethod", 4),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsUnmodelledFrameworkMember", 1),
        ("Verifiable.Analyzers/VerifiableSymbolHelpers.cs", "IsUnprovedTemplateMember", 2),
        ("Verifiable.Generators/ContractMetadataGenerator.Checked.cs", "IsCheckedByThisBuild", 4),
        ("Verifiable.Generators/ContractMetadataGenerator.Checked.cs", "IsCheckedOrTrusted", 4),
        ("Verifiable.Generators/ContractMetadataGenerator.Checked.cs", "IsCheckedSourceMember", 2),
        ("Verifiable.Generators/ContractMetadataGenerator.Checked.cs", "IsFramework", 1),
        ("Verifiable.Generators/ContractMetadataGenerator.Checked.cs", "IsVerifiedScope", 3),
        ("Verifiable.Generators/ContractMetadataGenerator.Construction.cs", "BclTrust.IsTrusted", 1),
        ("Verifiable.Generators/ContractMetadataGenerator.Construction.cs", "IsFrameworkMember", 1),
        ("Verifiable.Generators/ContractMetadataGenerator.Construction.cs", "IsInVerifiableScope", 2),
        ("Verifiable.Generators/ContractMetadataGenerator.cs", "IsInVerifiableScope", 3),
        ("Verifiable.Generators/ContractMetadataGenerator.cs", "IsVerifiedScope", 1),
        ("Verifiable.Generators/MapToGenerator.cs", "IsCheckedOrTrusted", 1),
        ("Verifiable.Generators/RefinedStructEmitter.cs", "IsVerifiedScope", 1),
        ("Verifiable.Query/AttestCommand.cs", "IsProved", 1),
        ("Verifiable.Query/ContextPack.cs", "IsProved", 1),
        ("Verifiable.Query/QueryEngine.cs", "IsProved", 1),
    ];

    /// <summary>
    /// Every caller of <c>DotNetIdentity</c> ("is this .NET's own?"), with the number of calls and why each only chooses a
    /// model. A caller that uses the answer to decide what is relied on does not belong here: it keeps its old predicate in
    /// <see cref="Remaining"/> until it asks the classifier.
    /// </summary>
    private static readonly (string File, int Count, string Reason)[] IdentityCallers =
    [
        ("Verifiable.Analyzers/Bcl/BclManifest.cs", 2, "the manifest is keyed for .NET's members only; the manifest then decides"),
        ("Verifiable.Analyzers/Bcl/BclTrust.cs", 3, "the name the manifest is looked up by, and the two forwarders that callers still in Remaining use"),
        ("Verifiable.Analyzers/Smt/InvariantViewCheck.cs", 1, "walks a .NET type's type arguments, not its fields, when looking for a view to warn about"),
        ("Verifiable.Analyzers/Smt/SmtFloat.cs", 1, "System.Half is that type only when .NET declares it"),
        ("Verifiable.Analyzers/Smt/StructuralModel.cs", 5, "whether the user wrote an Equals or operator; the stricter constructor list for a .NET type; a forwarder for callers in Remaining"),
        ("Verifiable.Analyzers/VerifiableGatekeeperAnalyzer.cs", 1, "a .NET field goes to the manifest; other fields are judged elsewhere"),
    ];

    [Fact]
    public void DotNetIdentity_is_asked_only_by_the_listed_callers()
    {
        var root = CodeScanner.SourceRoot();
        var actual = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path: path, File: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(f => IsCounted(f.File))
            .Select(f => (f.File, Count: Regex.Count(CodeScanner.CodeOnly(File.ReadAllText(f.Path)), @"\bDotNetIdentity\b")))
            .Where(f => f.Count > 0)
            .OrderBy(f => f.File, StringComparer.Ordinal);
        Assert.Equal(IdentityCallers.Select(c => (c.File, c.Count)), actual);
    }

    private static bool IsCounted(string file) =>
        !("/" + file).Contains("/obj/", StringComparison.Ordinal) && !("/" + file).Contains("/bin/", StringComparison.Ordinal) &&
        !ClassifierFiles.Contains(file, StringComparer.Ordinal);

    [Fact]
    public void The_old_trust_predicates_occur_only_in_the_classifier_or_in_the_remaining_table()
    {
        var problems = Problems(ScanSource(), Table(Remaining));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void A_table_that_matches_the_scan_reports_nothing()
    {
        var actual = Table(("a/B.cs", "IsProved", 2), ("a/B.cs", "IsFramework", 1));
        var table = Table(("a/B.cs", "IsProved", 2), ("a/B.cs", "IsFramework", 1));
        Assert.Empty(Problems(actual, table));
    }

    [Fact]
    public void A_call_in_a_file_that_is_not_in_the_table_fails_and_names_the_file_the_predicate_and_the_classifier()
    {
        var problems = Problems(Table(("a/New.cs", "IsTrustedPureMethod", 1)), Table(("a/Old.cs", "IsProved", 1)));
        var message = Assert.Single(problems, p => p.Contains("a/New.cs", StringComparison.Ordinal));
        Assert.Contains("IsTrustedPureMethod", message, StringComparison.Ordinal);
        Assert.Contains("TrustClassifier.Classify", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_predicate_in_a_listed_file_fails()
    {
        var problems = Problems(Table(("a/B.cs", "IsProved", 1), ("a/B.cs", "IsFramework", 1)), Table(("a/B.cs", "IsProved", 1)));
        var message = Assert.Single(problems);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
        Assert.Contains("IsFramework", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_count_higher_than_the_table_fails()
    {
        var problems = Problems(Table(("a/B.cs", "IsProved", 4)), Table(("a/B.cs", "IsProved", 3)));
        var message = Assert.Single(problems);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
        Assert.Contains("IsProved", message, StringComparison.Ordinal);
        Assert.Contains("TrustClassifier.Classify", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_count_lower_than_the_table_also_fails_with_a_stale_entry_message()
    {
        var problems = Problems(Table(("a/B.cs", "IsProved", 2)), Table(("a/B.cs", "IsProved", 3)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("lower the number", message, StringComparison.Ordinal);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_for_a_file_that_no_longer_has_the_predicate_fails()
    {
        var problems = Problems(Table(("a/B.cs", "IsProved", 1)), Table(("a/B.cs", "IsProved", 1), ("a/Gone.cs", "IsProved", 2)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("a/Gone.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_with_count_zero_fails()
    {
        var problems = Problems(Table(), Table(("a/B.cs", "IsProved", 0)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_for_a_name_that_is_not_an_old_predicate_fails()
    {
        var problems = Problems(Table(), Table(("a/B.cs", "IsProvedHere", 1)));
        var message = Assert.Single(problems);
        Assert.Contains("IsProvedHere", message, StringComparison.Ordinal);
        Assert.Contains("is not one of the old trust predicates", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scan_counts_calls_and_definitions()
    {
        var counts = Count("""
            internal static bool IsProved(ISymbol s) => s is not null;
            var a = IsProved(x) && IsProved(y);
            var b = VerifiableSymbolHelpers.IsFramework(t);
            """);
        Assert.Equal(3, counts["IsProved"]);
        Assert.Equal(1, counts["IsFramework"]);
    }

    [Fact]
    public void The_scan_ignores_comments_and_string_literals()
    {
        var counts = Count(""""
            // IsProved(x)
            /* IsFramework(x) and
               IsCheckedHere(x) */
            /// <see cref="IsProved"/>
            var s = "IsProved(x)";
            var c = '"'; var v = @"IsProved ""IsFramework"" \";
            var r = """IsProved "quoted" IsFramework""";
            var t = IsTrustedPureMethod(m);
            """");
        Assert.Equal(["IsTrustedPureMethod"], counts.Keys.ToArray());
    }

    [Fact]
    public void The_scan_matches_whole_identifiers_only()
    {
        var counts = Count("var a = IsProvedHere(x) | NotIsProved(x) | IsProved_2(x) | IsFrameworkTypeX | IsFrameworkType(x);");
        Assert.Equal(["IsFrameworkType"], counts.Keys.ToArray());
        Assert.Equal(1, counts["IsFrameworkType"]);
    }

    [Fact]
    public void The_scan_keeps_the_code_of_an_interpolation_hole_but_not_its_text()
    {
        var counts = Count("""var s = $"IsFramework {(IsProved(x) ? "IsCheckedHere" : "no")} {{IsVerifiedScope}} {y}";""");
        Assert.Equal(["IsProved"], counts.Keys.ToArray());
    }

    [Fact]
    public void The_scan_sees_a_call_split_across_lines_and_one_after_a_string_with_slashes()
    {
        var counts = Count("var s = \"//\"; var t = x\n    .IsProved\n    (y); var u = IsProved(\n z);");
        Assert.Equal(2, counts["IsProved"]);
    }

    [Fact]
    public void The_scan_counts_BclTrust_IsTrusted_and_IsListed_only_when_qualified_or_inside_BclTrust()
    {
        const string Source = "var a = Bcl.BclTrust.IsTrusted(m, u, s) && BclTrust . IsListed(m, u) && IsTrusted(sid, user) && other.IsListed(m);";
        var elsewhere = Count(Source);
        Assert.Equal(1, elsewhere["BclTrust.IsTrusted"]);
        Assert.Equal(1, elsewhere["BclTrust.IsListed"]);
        var inside = Count(Source, BclFile);
        Assert.Equal(2, inside["BclTrust.IsTrusted"]);
        Assert.Equal(2, inside["BclTrust.IsListed"]);
    }

    [Fact]
    public void The_scan_opens_a_hole_of_a_multi_dollar_raw_string_only_on_that_many_braces()
    {
        var counts = Count("""""var s = $$"""{IsFramework} {{IsProved(x)}}""";""""");
        Assert.Equal(["IsProved"], counts.Keys.ToArray());
    }

    [Fact]
    public void An_apostrophe_on_a_preprocessor_line_hides_nothing_after_it()
    {
        var counts = Count("#region it's here\nvar a = IsProved(x);\n  #endregion\nvar q = 'c';");
        Assert.Equal(1, counts["IsProved"]);
    }

    [Fact]
    public void A_char_literal_ends_at_the_end_of_its_line()
    {
        var counts = Count("var a = '\nvar b = IsProved(x);");
        Assert.Equal(1, counts["IsProved"]);
    }

    [Fact]
    public void A_digit_continues_an_identifier()
    {
        Assert.Empty(Count("var a = IsProved2(x) | IsFramework9;"));
    }

    [Fact]
    public void A_raw_string_with_embedded_quotes_hides_its_text()
    {
        var counts = Count("var a = \"\"\"x \"\"IsProved\"\" y\"\"\"; var b = IsFramework(t);");
        Assert.Equal(["IsFramework"], counts.Keys.ToArray());
    }

    private static Dictionary<string, int> Count(string source, string fileName = "Sample.cs") => CountPredicates(source, fileName);

    private static Counts Table(params (string File, string Predicate, int Count)[] rows)
    {
        var table = new Counts();
        foreach (var (file, predicate, count) in rows)
        {
            table[(file, predicate)] = count;
        }

        return table;
    }

    private static List<string> Problems(Counts actual, Counts table)
    {
        var problems = new List<string>();
        foreach (var (key, count) in actual.OrderBy(p => p.Key.File, StringComparer.Ordinal).ThenBy(p => p.Key.Predicate, StringComparer.Ordinal))
        {
            var allowance = table.GetValueOrDefault(key);
            if (count > allowance)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"{key.File}: {key.Predicate} occurs {count} time(s), the table allows {allowance}. Ask ") + Instead);
            }
        }

        foreach (var (key, allowance) in table.OrderBy(p => p.Key.File, StringComparer.Ordinal).ThenBy(p => p.Key.Predicate, StringComparer.Ordinal))
        {
            problems.AddRange(StaleEntry(key.File, key.Predicate, allowance, actual.GetValueOrDefault(key)));
        }

        return problems;
    }

    private const string Instead =
        "TrustClassifier.Classify(member, ctx) (src/Verifiable.Analyzers/TrustClassifier.cs) and switch over TrustClass; " +
        "for a virtual, abstract or interface call with no exact receiver use TrustClassifier.ClassifyDispatch. " +
        "Do not add to the Remaining table in TrustClassifierTests: it can only shrink.";

    private static IEnumerable<string> StaleEntry(string file, string predicate, int allowance, int count)
    {
        if (!IsKnown(predicate))
        {
            yield return $"{file}: '{predicate}' is not one of the old trust predicates, so remove the entry.";
        }
        else if (count == 0 || allowance <= 0)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"stale entry {file}: {predicate} has {count} occurrence(s) and the table says {allowance}, so remove the entry (the file may be gone, or the predicate no longer occurs).");
        }
        else if (count < allowance)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"stale entry {file}: {predicate} occurs {count} time(s) but the table says {allowance}: lower the number to {count}.");
        }
    }

    private static bool IsKnown(string predicate) =>
        Predicates.Contains(predicate, StringComparer.Ordinal) ||
        BclPredicates.Any(b => string.Equals(BclQualifier + "." + b, predicate, StringComparison.Ordinal));

    private static Counts ScanSource()
    {
        var root = CodeScanner.SourceRoot();
        var result = new Counts();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (("/" + relative).Contains("/obj/", StringComparison.Ordinal) || ("/" + relative).Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            if (ClassifierFiles.Contains(relative, StringComparer.Ordinal))
            {
                continue;
            }

            foreach (var (predicate, count) in CountPredicates(File.ReadAllText(path), Path.GetFileName(path)))
            {
                result[(relative, predicate)] = count;
            }
        }

        return result;
    }

    private static Dictionary<string, int> CountPredicates(string source, string fileName)
    {
        var code = CodeScanner.CodeOnly(source);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var i = 0;
        while (i < code.Length)
        {
            if (!IsIdentifierStart(code[i]))
            {
                i++;
                continue;
            }

            var end = i;
            while (end < code.Length && IsIdentifierPart(code[end]))
            {
                end++;
            }

            var key = KeyOf(code, i, code[i..end], fileName);
            if (key is not null)
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }

            i = end;
        }

        return counts;
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string? KeyOf(string code, int at, string name, string fileName)
    {
        if (Predicates.Contains(name, StringComparer.Ordinal))
        {
            return name;
        }

        var bcl = BclPredicates.Contains(name, StringComparer.Ordinal) &&
                  (string.Equals(fileName, BclFile, StringComparison.Ordinal) || QualifiedByBclTrust(code, at));
        return bcl ? BclQualifier + "." + name : null;
    }

    /// <summary>Whether the identifier at <paramref name="at"/> follows <c>BclTrust.</c>, with any whitespace around the dot.</summary>
    private static bool QualifiedByBclTrust(string code, int at)
    {
        var i = SkipBack(code, at - 1);
        if (i < 0 || code[i] != '.')
        {
            return false;
        }

        var end = SkipBack(code, i - 1);
        var start = end - BclQualifier.Length + 1;
        if (start < 0 || string.CompareOrdinal(code, start, BclQualifier, 0, BclQualifier.Length) != 0)
        {
            return false;
        }

        return start == 0 || !IsIdentifierPart(code[start - 1]);
    }

    private static int SkipBack(string code, int from)
    {
        var i = from;
        while (i >= 0 && char.IsWhiteSpace(code[i]))
        {
            i--;
        }

        return i;
    }
}
