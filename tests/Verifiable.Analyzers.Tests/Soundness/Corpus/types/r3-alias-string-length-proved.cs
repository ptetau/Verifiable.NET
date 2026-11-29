// R3NonNullTitle.IsValid rules out null, so reading Length of a valid title is safe.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<string>("One to five characters.")]
public readonly partial record struct R3NonNullTitle
{
    public static bool IsValid(string value) => value is { Length: >= 1 and <= 5 };
}

[Verifiable]
public static class R3AliasLen
{
    public static int Len(R3NonNullTitle t)
    {
        Spec.Ensures<int>(r => r >= 1 && r <= 5, "One to five.");
        return t.Length;
    }
}
