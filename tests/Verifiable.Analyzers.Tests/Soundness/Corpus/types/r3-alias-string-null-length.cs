// R3NullTitle.IsValid lets null in, and the generated Length reads Value.Length, so t.Length throws for From(null).
// @expect: rejected
// @witness: Corpus.Types.R3AliasNullLen.Len(Corpus.Types.R3NullTitle.From(null))
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<string>("At most five characters, or no title.")]
public readonly partial record struct R3NullTitle
{
    public static bool IsValid(string? value) => value is null || value.Length <= 5;
}

[Verifiable]
public static class R3AliasNullLen
{
    public static int Len(R3NullTitle t)
    {
        Spec.Ensures<int>(r => r <= 5, "At most five.");
        return t.Length;
    }
}
