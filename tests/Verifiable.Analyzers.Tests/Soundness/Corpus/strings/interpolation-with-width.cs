// A width pads the text, so it is not the text of the hole.
// @expect: rejected
// @witness: Corpus.Strings.InterpolationWidth.Padded("a")
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationWidth
{
    public static string Padded(string name)
    {
        Spec.Requires(name != null && name.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r.Length == name.Length, "Forgets the width.");
        return $"{name,5}";
    }
}
