namespace SemgrepTests;

public sealed class Tautologies
{
    public void T(int result, string name)
    {
        // ruleid: verifiable.tautological-assert
        Assert.True(true);
        // ruleid: verifiable.tautological-assert
        Assert.True(true, "always");
        // ruleid: verifiable.tautological-assert
        Assert.False(false);
        // ruleid: verifiable.tautological-assert
        Assert.Equal(result, result);
        // ruleid: verifiable.tautological-assert
        Assert.Same(name, name);
        // ruleid: verifiable.tautological-assert
        Assert.NotNull("text");

        // ok: verifiable.tautological-assert
        Assert.Equal(3, result);
        // ok: verifiable.tautological-assert
        Assert.True(result > 0);
    }
}
