using Verifiable.Analyzers.Smt;
using Xunit;
using Terms = Verifiable.Analyzers.Smt.SmtTerm.Terms;

namespace Verifiable.Analyzers.Tests;

/// <summary>Pins the exact text of the printers the premise sink uses (#364). The text is what Z3 reads and what the proof cache hashes, so it must not change.</summary>
public class PremiseTermTests
{
    private static SmtTerm Fact => SmtTerm.Raw("(> x 0)", SmtSort.Bool);

    [Fact]
    public void Assert_prints_the_assert_form() =>
        Assert.Equal("(assert (> x 0))", SmtPrinter.Print(Terms.Assert(Fact)));

    [Fact]
    public void Named_prints_the_name_attribute() =>
        Assert.Equal("(assert (! (> x 0) :named p_3_Requires))", SmtPrinter.Print(Terms.Assert(Terms.Named(Fact, "p_3_Requires"))));

    [Fact]
    public void Forall_with_a_pattern_prints_binders_and_the_trigger() =>
        Assert.Equal(
            "(forall ((i Int) (s (_ BitVec 32))) (! (> x 0) :pattern (select a i)))",
            SmtPrinter.Print(Terms.Forall(new[] { ("i", "Int"), ("s", "(_ BitVec 32)") }, Terms.Pattern(Fact, "select a i"))));

    [Fact]
    public void Wrapped_premise_prints_as_the_string_built_text()
    {
        var wrapped = Terms.Forall(new[] { ("k", "Int") }, Terms.Pattern(Fact, "f k"));
        Assert.Equal("(assert (! (forall ((k Int)) (! (> x 0) :pattern (f k))) :named p_1_TypeRange))", SmtPrinter.Print(Terms.Assert(Terms.Named(wrapped, "p_1_TypeRange"))));
    }

    [Fact]
    public void The_null_count_definition_prints_as_before() =>
        Assert.Equal(
            "(assert (= (seq_count_4 null_ref_7) (- 1)))",
            SmtPrinter.Print(Terms.Assert(Terms.Eq(Terms.Call("seq_count_4", SmtSort.Int, Terms.Var("null_ref_7", SmtSort.Datatype("Null"))), Terms.IntLit(-1)))));
}
