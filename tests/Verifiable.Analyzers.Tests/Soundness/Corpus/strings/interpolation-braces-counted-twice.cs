// A doubled brace is one brace in the text.
// @expect: rejected
// @witness: Corpus.Strings.InterpolationBraces.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationBraces
{
    public static string Run()
    {
        var name = "a";
        Spec.Ensures<string>(r => r.Length == 5, "Counts both braces.");
        return $"{{{name}}}";
    }
}
