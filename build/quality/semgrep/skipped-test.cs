namespace SemgrepTests;

public sealed class Skipped
{
    // ruleid: verifiable.new-skipped-test
    [Fact(Skip = "flaky")]
    public void A() { }

    // ruleid: verifiable.new-skipped-test
    [Theory(DisplayName = "x", Skip = "later")]
    public void B() { }

    // ok: verifiable.new-skipped-test
    [Fact(DisplayName = "runs")]
    public void C() { }

    // ok: verifiable.new-skipped-test
    private const string Fixture = "[Fact(Skip = \"x\")]";
}
