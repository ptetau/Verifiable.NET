// #343: the template's ToString(format) and ToString(format, provider) were trusted as the generator's. They pass the
// format on to the underlying type's ToString, which throws FormatException for "Z"; a direct int.ToString("Z") is refused.
// @expect: rejected
// @witness: Corpus.Generated.FormatAliasUse.Plain(Corpus.Generated.FormatAliasFactory.Make(7))
// @witness: Corpus.Generated.FormatAliasUse.WithProvider(Corpus.Generated.FormatAliasFactory.Make(7))
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("Any number.")]
public readonly partial record struct FormatAlias
{
    public static bool IsValid(int value) => true;
}

public static class FormatAliasFactory
{
    public static FormatAlias Make(int value) => new(value);
}

[Verifiable]
public static class FormatAliasUse
{
    public static string Plain(FormatAlias a)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return a.ToString("Z");
    }

    public static string WithProvider(FormatAlias a)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return a.ToString("Z", null);
    }
}
