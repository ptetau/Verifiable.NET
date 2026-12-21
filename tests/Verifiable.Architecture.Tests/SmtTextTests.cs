using System.Globalization;
using Xunit;
using Counts = System.Collections.Generic.Dictionary<(string File, string Kind), int>;

namespace Verifiable.Architecture.Tests;

/// <summary>
/// The ratchet of #362. SMT text is built in one place, <c>SmtPrinter</c> with <c>SmtTerm.Terms</c> (<c>src/Verifiable.Analyzers/Smt/Terms/</c>, which is
/// exempt: it is the printer). Everywhere else in <c>src/Verifiable.Analyzers/Smt/</c>, two kinds of hand-written SMT text may occur only in the
/// files and with the exact counts of <see cref="Remaining"/>:
/// <list type="bullet">
/// <item><see cref="Interpolated"/>: an interpolated string literal (<c>$"..."</c>, <c>$@"..."</c>, <c>$"""..."""</c>, one-line or many-line) whose
/// text outside the holes has an S-expression opening: a <c>(</c>, then a head made of letters, digits, SMT symbol characters (<c>_ = &lt; &gt; + * / ! . - # :</c>)
/// and holes, that does not start with a digit, then a blank. <c>$"(= {a} {b})"</c>, <c>$"(_ bv{n} 32)"</c> and <c>$"({op} {a})"</c> match; <c>$"(and)"</c>,
/// <c>$"f({x})"</c> and <c>$"({x})"</c> do not. A literal counts once however many S-expressions it holds.</item>
/// <item><see cref="TextRead"/>: a call of <c>.Contains</c>, <c>.StartsWith</c>, <c>.EndsWith</c>, <c>.IndexOf</c> or <c>.LastIndexOf</c> that reads SMT text:
/// either its receiver is a name that ends in <c>Term</c> (<c>value.Term</c>, <c>goalTerm</c>, <c>added.GoalTerm</c>; case does not matter, and <c>Terms</c> is not
/// <c>Term</c>, so <c>_knownNonNullTerms.Contains(x)</c> is a set lookup and is not counted), or its first argument is a string literal (plain or interpolated, also as the start of
/// a concatenation) that holds a <c>(</c>, a <c>)</c> or a <c>#</c>, such as <c>"(- "</c>, <c>"(fp "</c>, <c>"#b"</c> or <c>$"(declare-fun {n} (Int) Int)"</c>.</item>
/// </list>
/// Comments, preprocessor lines, and the text of strings that are not interpolated are not read as code. Reading goes through <see cref="CodeScanner"/>, which the
/// trust ratchet of #363 also uses.
/// <para>
/// A false positive is a prose diagnostic such as <c>$"Z3 returned unknown (reason: {x})."</c> (about 45 of the counted sites today): a new message must not put a word and a blank after a <c>(</c>, so write a comma or a dash.
/// The receiver rule is "the name ends in <c>term</c>, case-insensitive", so <c>determ.Contains(x)</c> counts too.
/// Plain (not interpolated) S-expression literals such as <c>"(_ BitVec 32)"</c> (about 232 today) are not guarded at all: the final slice S-R must close that gap.
/// What is NOT detected: SMT text made by <c>+</c> concatenation, <c>string.Format</c>, <c>string.Join</c>, <c>StringBuilder</c> or a plain (not interpolated) literal;
/// an interpolated literal with no <c>(</c> that is part of a later join; a head directly followed by a hole (<c>$"(not{a})"</c>); a <c>(</c> directly followed by a newline in a verbatim string; an escaped tab after the head (<c>"\\t"</c> is not a blank); a text read whose receiver is not named <c>*Term</c> and whose argument is not a literal with
/// <c>(</c>, <c>)</c> or <c>#</c> (for example <c>result.Contains("str.len")</c> on a variable called <c>result</c>, or <c>x.Contains(d.Term)</c>); a <c>==</c> or <c>switch</c> on term text
/// (<c>value.Term == "str-null"</c>); receivers that are not a plain name (<c>terms[0].Contains(..)</c>, <c>GetTerm(x).Contains(..)</c>) and calls that take the text as an argument (<c>Regex.IsMatch(t.Term, ..)</c>); and anything outside <c>Smt/</c>. The two kinds cannot tell a term from another string by type (this is a text scan, not a compiler pass), so
/// a prose message such as <c>$"(see {x} below)"</c> or a <c>path.StartsWith("(")</c> counts as well: they are in the table like the rest, and a count in the table is not a claim that every site is SMT.
/// </para>
/// The table is a count for each file and kind, exact in both directions: a new site, a higher count, a lower count that was not written down, and an entry that no longer matches all fail.
/// </summary>
public sealed class SmtTextTests
{
    private const string Interpolated = SmtText.Interpolated;

    private const string TextRead = SmtText.TextRead;

    private const string SmtFolder = "Verifiable.Analyzers/Smt/";

    /// <summary>The printer. Exempt: it is where SMT text is allowed to be written.</summary>
    private const string PrinterFolder = "Verifiable.Analyzers/Smt/Terms/";

    private static readonly string[] Kinds = [Interpolated, TextRead];

    /// <summary>
    /// One row for each file (relative to <c>src/</c>) and kind, with the exact number of sites.
    /// SHRINK-ONLY, by decision of the repository owner (tracker #378): this list lives in the test project, not in <c>build/quality/</c>.
    /// A pull request may only remove entries or lower a number, because each migration slice of #362 moves a file to <c>SmtTerm.Terms</c> and then lowers its entries.
    /// Never add an entry or raise a number to make a site pass: build the term with <c>SmtTerm.Terms</c> and print it with <c>SmtPrinter</c>.
    /// Nothing mechanical stops a PR from adding or raising an entry (it is plain test code), so a reviewer must read the diff of this table
    /// and accept only deleted rows or lowered numbers.
    /// </summary>
    private static readonly (string File, string Kind, int Count)[] Remaining =
    [
        ("Verifiable.Analyzers/Smt/CalendarArithmetic.cs", Interpolated, 10),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Bcl.Collections.cs", Interpolated, 38),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Bcl.cs", Interpolated, 34),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.BitOperations.cs", Interpolated, 34),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.BitOperations.cs", TextRead, 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calendar.cs", Interpolated, 150),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calendar.cs", TextRead, 5),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Calls.cs", Interpolated, 12),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Chars.cs", Interpolated, 15),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Collections.cs", Interpolated, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Comparers.cs", Interpolated, 20),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ConditionalEffects.cs", Interpolated, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Construction.cs", Interpolated, 7),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Division.cs", Interpolated, 21),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Equality.cs", Interpolated, 25),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ExtensionalEquality.cs", Interpolated, 17),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Finally.cs", Interpolated, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.FloatMath.cs", Interpolated, 156),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Floats.cs", Interpolated, 113),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Floats.cs", TextRead, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Formatting.cs", Interpolated, 36),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Formatting.cs", TextRead, 4),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.GenericEquality.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Half.cs", Interpolated, 12),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ImmutableQueries.cs", Interpolated, 45),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.LinqOperators.cs", Interpolated, 56),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ListPatterns.cs", Interpolated, 12),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.LoopCarriedParts.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Loops.cs", Interpolated, 7),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ModelledNull.cs", Interpolated, 20),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.ModelledNull.cs", TextRead, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.NativeIntegers.cs", Interpolated, 9),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.NativeIntegers.cs", TextRead, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.NonNullHandOff.cs", Interpolated, 16),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Operators.cs", Interpolated, 16),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Parsing.cs", Interpolated, 24),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Premises.cs", Interpolated, 5),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.RefAliasing.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.SequenceOperations.cs", Interpolated, 34),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.SetAlgebra.cs", Interpolated, 53),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.SizeLimits.cs", Interpolated, 26),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Sizes.cs", Interpolated, 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Spans.cs", Interpolated, 41),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.StackQueueSorted.cs", Interpolated, 17),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.StringOps.cs", Interpolated, 72),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.StringOps.cs", TextRead, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Strings.cs", Interpolated, 36),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Strings.cs", TextRead, 2),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Sum.cs", Interpolated, 81),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Sum.cs", TextRead, 5),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.TupleConversions.cs", Interpolated, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.TypeFacts.cs", Interpolated, 44),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.TypeParameters.cs", Interpolated, 8),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs", Interpolated, 9),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Validity.cs", Interpolated, 16),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Validity.cs", TextRead, 1),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.WideIntegers.cs", Interpolated, 24),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Widths.cs", Interpolated, 49),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.Widths.cs", TextRead, 3),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", Interpolated, 115),
        ("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs", TextRead, 3),
        ("Verifiable.Analyzers/Smt/ContractExpressionTranslator.KnownParts.cs", Interpolated, 2),
        ("Verifiable.Analyzers/Smt/ContractExpressionTranslator.cs", Interpolated, 83),
        ("Verifiable.Analyzers/Smt/ContractExpressionTranslator.cs", TextRead, 3),
        ("Verifiable.Analyzers/Smt/MisplacedPreconditions.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/OneAnswerCheck.cs", Interpolated, 2),
        ("Verifiable.Analyzers/Smt/RegexModel.cs", Interpolated, 33),
        ("Verifiable.Analyzers/Smt/SmtCounterexampleAnalyzer.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/SmtFloat.cs", Interpolated, 10),
        ("Verifiable.Analyzers/Smt/SmtFloat.cs", TextRead, 5),
        ("Verifiable.Analyzers/Smt/SmtTypeSystem.cs", Interpolated, 26),
        ("Verifiable.Analyzers/Smt/SmtTypeSystem.cs", TextRead, 2),
        ("Verifiable.Analyzers/Smt/StructuralModel.cs", Interpolated, 4),
        ("Verifiable.Analyzers/Smt/VerifiableSmtAnalyzer.MethodProver.cs", Interpolated, 1),
        ("Verifiable.Analyzers/Smt/VerifiableSmtAnalyzer.cs", Interpolated, 3),
        ("Verifiable.Analyzers/Smt/VerifiableSmtAnalyzer.cs", TextRead, 1),
        ("Verifiable.Analyzers/Smt/Z3SolverRunner.cs", Interpolated, 15),
        ("Verifiable.Analyzers/Smt/Z3SolverRunner.cs", TextRead, 8),
    ];

    [Fact]
    public void Hand_written_SMT_text_occurs_only_in_the_remaining_table()
    {
        var problems = Problems(ScanSource(), Table(Remaining));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void The_table_has_no_duplicate_row_and_only_known_kinds()
    {
        var keys = Remaining.Select(r => (r.File, r.Kind)).ToArray();
        Assert.Equal(keys.Length, keys.Select(k => k.File + "|" + k.Kind).Distinct(StringComparer.Ordinal).Count());
        Assert.All(Remaining, r => Assert.True(Kinds.Contains(r.Kind, StringComparer.Ordinal), r.Kind));
    }

    [Fact]
    public void A_table_that_matches_the_scan_reports_nothing()
    {
        var actual = Table(("a/B.cs", Interpolated, 2), ("a/B.cs", TextRead, 1));
        var table = Table(("a/B.cs", Interpolated, 2), ("a/B.cs", TextRead, 1));
        Assert.Empty(Problems(actual, table));
    }

    [Fact]
    public void A_site_in_a_file_that_is_not_in_the_table_fails_and_names_the_file_the_kind_and_the_printer()
    {
        var problems = Problems(Table(("a/New.cs", Interpolated, 1)), Table(("a/Old.cs", Interpolated, 1)));
        var message = Assert.Single(problems, p => p.Contains("a/New.cs", StringComparison.Ordinal));
        Assert.Contains(Interpolated, message, StringComparison.Ordinal);
        Assert.Contains("SmtTerm.Terms", message, StringComparison.Ordinal);
        Assert.Contains("SmtPrinter", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_failure_message_tells_how_to_get_out_of_a_false_positive_on_a_diagnostic_message()
    {
        var message = Assert.Single(Problems(Table(("a/B.cs", Interpolated, 2)), Table(("a/B.cs", Interpolated, 1))));
        Assert.Contains("not SMT", message, StringComparison.Ordinal);
        Assert.Contains("reword it", message, StringComparison.Ordinal);
        Assert.Contains("comma or a dash", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_kind_in_a_listed_file_fails()
    {
        var problems = Problems(Table(("a/B.cs", Interpolated, 1), ("a/B.cs", TextRead, 1)), Table(("a/B.cs", Interpolated, 1)));
        var message = Assert.Single(problems);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
        Assert.Contains(TextRead, message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_count_higher_than_the_table_fails()
    {
        var problems = Problems(Table(("a/B.cs", Interpolated, 4)), Table(("a/B.cs", Interpolated, 3)));
        var message = Assert.Single(problems);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
        Assert.Contains("SmtTerm.Terms", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_count_lower_than_the_table_also_fails_with_a_stale_entry_message()
    {
        var problems = Problems(Table(("a/B.cs", Interpolated, 2)), Table(("a/B.cs", Interpolated, 3)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("lower the number to 2", message, StringComparison.Ordinal);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_for_a_file_with_no_site_left_fails()
    {
        var problems = Problems(Table(("a/B.cs", Interpolated, 1)), Table(("a/B.cs", Interpolated, 1), ("a/Gone.cs", TextRead, 2)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("a/Gone.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_with_count_zero_fails()
    {
        var problems = Problems(Table(), Table(("a/B.cs", Interpolated, 0)));
        var message = Assert.Single(problems);
        Assert.Contains("stale entry", message, StringComparison.Ordinal);
        Assert.Contains("a/B.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_for_a_kind_that_does_not_exist_fails()
    {
        var problems = Problems(Table(), Table(("a/B.cs", "Interpolation", 1)));
        var message = Assert.Single(problems);
        Assert.Contains("Interpolation", message, StringComparison.Ordinal);
        Assert.Contains("is not a kind of SMT text", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_Smt_files_outside_the_printer_folder_are_scanned()
    {
        Assert.True(IsScanned("Verifiable.Analyzers/Smt/CfgSsaLowerer.cs"));
        Assert.True(IsScanned("Verifiable.Analyzers/Smt/Sub/Other.cs"));
        Assert.False(IsScanned("Verifiable.Analyzers/Smt/Terms/SmtPrinter.cs"));
        Assert.False(IsScanned("Verifiable.Analyzers/Smt/obj/Debug/X.cs"));
        Assert.False(IsScanned("Verifiable.Analyzers/Other.cs"));
        Assert.False(IsScanned("Verifiable.Core/Smt/X.cs"));
        Assert.True(Directory.Exists(Path.Combine(CodeScanner.SourceRoot(), PrinterFolder)));
    }

    [Fact]
    public void An_interpolated_S_expression_is_found()
    {
        var counts = Count("""var a = $"(= {x} {y})"; var b = $"(_ bv{n} 32)"; var c = $"({op} {x} {y})";""");
        Assert.Equal(3, counts[Interpolated]);
    }

    [Fact]
    public void A_plain_string_with_parentheses_that_is_not_interpolated_is_not_found()
    {
        Assert.Empty(Count(""""var a = "(= x y)"; var b = @"(and a b)"; var c = """(or a b)""";""""));
    }

    [Fact]
    public void An_interpolated_string_that_is_not_an_S_expression_is_not_found()
    {
        Assert.Empty(Count("""var a = $"f({x})"; var b = $"({x})"; var c = $"(and)"; var d = $"(1 {x})"; var e = $"no parentheses {x}";"""));
    }

    [Fact]
    public void An_escaped_brace_is_text_so_it_does_not_hide_an_S_expression_but_a_hole_does()
    {
        Assert.Equal(1, Count("""var a = $"{{(= {x} y)";""")[Interpolated]);
        Assert.Empty(Count("""var a = $"{(= x y)}";"""));
    }

    [Fact]
    public void A_comment_that_looks_like_an_S_expression_is_not_found()
    {
        Assert.Empty(Count("// var a = $\"(= {x} {y})\";\n/* $\"(and {x} {y})\" and x.Term.Contains(\"(\") */\n/// $\"(or {x} {y})\"\n#region $\"(= {x} y)\"\nvar a = 1;\n#endregion"));
    }

    [Fact]
    public void A_raw_interpolated_string_is_found_once_and_a_raw_string_that_is_not_interpolated_is_not()
    {
        var counts = Count("""""var a = $$"""(= {{x}} {{y}}) (and {{x}} {{y}})"""; var b = """(= x y)""";""""");
        Assert.Equal(1, counts[Interpolated]);
    }

    [Fact]
    public void A_multi_line_interpolated_string_counts_once()
    {
        var counts = Count("var a = $@\"(and\n  (= {x} {y})\n  (not {z}))\";\nvar b = $\"\"\"\n  (ite {c}\n     {t} {e})\n  \"\"\";");
        Assert.Equal(2, counts[Interpolated]);
    }

    [Fact]
    public void An_S_expression_in_the_hole_of_an_interpolated_string_is_found_as_its_own_literal()
    {
        var counts = Count("""var a = $"x {Wrap($"(not {y})")}";""");
        Assert.Equal(1, counts[Interpolated]);
    }

    [Fact]
    public void A_text_read_on_a_name_that_ends_in_Term_is_found()
    {
        var counts = Count("""var a = result.Term.Contains("str.len") || goalTerm.StartsWith(prefix) || added.GoalTerm.EndsWith(tail) || t.TERM.IndexOf(x);""");
        Assert.Equal(4, counts[TextRead]);
    }

    [Fact]
    public void A_text_read_with_a_literal_that_holds_a_parenthesis_or_a_hash_is_found_on_any_receiver()
    {
        var counts = Count("""var a = s.StartsWith("(- ") && raw.EndsWith(")") && t.Contains("(fp.") && tok.StartsWith("#b") && _d.Contains($"(declare-const {n} Real)") && g.Contains("(" + fn + " ");""");
        Assert.Equal(6, counts[TextRead]);
    }

    [Fact]
    public void A_text_read_on_an_unrelated_string_is_not_found_but_counts_when_it_cannot_be_told_apart()
    {
        Assert.Empty(Count("""var a = name.StartsWith("System.") && _knownNonNullTerms.Contains(v.Term) && list.Contains(x) && f().Contains(y);"""));
        var counts = Count("""var a = path.StartsWith("(");""");
        Assert.Equal(1, counts[TextRead]);
    }

    [Fact]
    public void A_text_read_is_found_through_a_null_conditional_call_and_across_lines()
    {
        var counts = Count("var a = value?.Term\n    .Contains(\n  \"x\") && value.Term!.StartsWith(\"y\");");
        Assert.Equal(2, counts[TextRead]);
    }

    [Fact]
    public void A_call_with_a_literal_in_a_comment_or_a_string_is_not_a_text_read()
    {
        Assert.Empty(Count("var a = \".Term.Contains(\\\"(\\\")\"; // x.Term.Contains(\"(\")\n"));
    }

    [Fact]
    public void A_literal_that_is_not_the_first_argument_does_not_make_a_text_read()
    {
        Assert.Empty(Count("""var a = x.Contains(y, "(") | s.StartsWith(prefix, StringComparison.Ordinal);"""));
    }

    private static Dictionary<string, int> Count(string source)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (kind, count) in SmtText.Count(source))
        {
            counts[kind] = count;
        }

        return counts;
    }

    private static bool IsScanned(string relative) =>
        relative.StartsWith(SmtFolder, StringComparison.Ordinal) &&
        !relative.StartsWith(PrinterFolder, StringComparison.Ordinal) &&
        !("/" + relative).Contains("/obj/", StringComparison.Ordinal) &&
        !("/" + relative).Contains("/bin/", StringComparison.Ordinal);

    private static Counts Table(params (string File, string Kind, int Count)[] rows)
    {
        var table = new Counts();
        foreach (var (file, kind, count) in rows)
        {
            table[(file, kind)] = count;
        }

        return table;
    }

    private static Counts ScanSource()
    {
        var root = CodeScanner.SourceRoot();
        var result = new Counts();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Verifiable.Analyzers", "Smt"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!IsScanned(relative))
            {
                continue;
            }

            foreach (var (kind, count) in SmtText.Count(File.ReadAllText(path)))
            {
                result[(relative, kind)] = count;
            }
        }

        return result;
    }

    private static List<string> Problems(Counts actual, Counts table)
    {
        var problems = new List<string>();
        foreach (var (key, count) in actual.OrderBy(p => p.Key.File, StringComparer.Ordinal).ThenBy(p => p.Key.Kind, StringComparer.Ordinal))
        {
            var allowance = table.GetValueOrDefault(key);
            if (count > allowance)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"{key.File}: {key.Kind} occurs {count} time(s), the table allows {allowance}. ") + Instead);
            }
        }

        foreach (var (key, allowance) in table.OrderBy(p => p.Key.File, StringComparer.Ordinal).ThenBy(p => p.Key.Kind, StringComparer.Ordinal))
        {
            problems.AddRange(StaleEntry(key.File, key.Kind, allowance, actual.GetValueOrDefault(key)));
        }

        return problems;
    }

    private const string Instead =
        "Build the text with SmtTerm.Terms and print it with SmtPrinter (src/Verifiable.Analyzers/Smt/Terms/), " +
        "and decide on the term's structure, not on its text. " +
        "If the string is a diagnostic message and not SMT, reword it so that no '(' is followed by a word and a blank (use a comma or a dash). " +
        "Do not add to the Remaining table in SmtTextTests: it can only shrink.";

    private static IEnumerable<string> StaleEntry(string file, string kind, int allowance, int count)
    {
        if (!Kinds.Contains(kind, StringComparer.Ordinal))
        {
            yield return $"{file}: '{kind}' is not a kind of SMT text, so remove the entry.";
        }
        else if (count == 0 || allowance <= 0)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"stale entry {file}: {kind} has {count} site(s) and the table says {allowance}, so remove the entry (the file may be gone, or its sites may all be converted).");
        }
        else if (count < allowance)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"stale entry {file}: {kind} occurs {count} time(s) but the table says {allowance}: lower the number to {count}.");
        }
    }
}
