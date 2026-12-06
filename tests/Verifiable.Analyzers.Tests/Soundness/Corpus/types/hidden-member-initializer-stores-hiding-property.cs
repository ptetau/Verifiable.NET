// #249 D: `new HiD { Size = 5 }` sets HiD.Size, which hides HiB.Size: HiB.Size stays 0. The model kept one field per name,
// so the initializer's 5 was read back by HiB.BaseSize.
// @expect: rejected
// @witness: Corpus.Types.HiddenInitializer.Pre()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HiB
{
    public int Size { get; init; }
    public int BaseSize() => Size;
}

[Verifiable]
public sealed record HiD : HiB
{
    public new int Size { get; init; }
}

[Verifiable]
public static class HiddenInitializer
{
    public static bool Pre()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the initializer sets HiD.Size; HiB.Size stays 0.");
        var d = new HiD { Size = 5 };
        return d.BaseSize() == 5;
    }
}
