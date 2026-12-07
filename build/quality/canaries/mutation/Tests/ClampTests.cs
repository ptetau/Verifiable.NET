using Xunit;

namespace Canary;

public sealed class ClampTests
{
    // Only the in-range branch is tested, so mutants of the two bounds survive.
    [Fact]
    public void InRange_IsUnchanged() => Assert.Equal(5, Clamp.Into(5, 0, 10));
}
