// `"" + 1.5` formats the double with the current culture ("1.5" or "1,5"), which is ambient state: the same input gives
// a different string on another machine. It must be refused (VER004), like CultureInfo.CurrentCulture.
// @expect: rejected
// @no-witness: the result depends on the culture of the machine that runs it, which a single run cannot show.
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class R3ConcatDoubleCulture
{
    public static string Show(double d)
    {
        return "Value: " + d;
    }
}
