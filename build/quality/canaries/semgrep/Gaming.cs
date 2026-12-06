using System.Diagnostics.CodeAnalysis;

namespace Canary;

#pragma warning disable CA1822
public sealed class Gaming
{
    [SuppressMessage("Design", "CA1000")]
    public void Swallow()
    {
        try { Swallow(); } catch { }
    }

    public void Test(int result)
    {
        Assert.True(true);
        Assert.Equal(result, result);
    }
}
