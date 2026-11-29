// A static auto-property read back is only known to have its type, so a method that needs more tests it first.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3SOkPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3StaticOk
{
    public static R3SOkPos One { get; } = R3SOkPos.From(1);

    public static int Read()
    {
        Spec.Ensures<int>(r => r > 0, "Positive.");
        var v = One.Value;
        return v > 0 ? v : 1;
    }
}
