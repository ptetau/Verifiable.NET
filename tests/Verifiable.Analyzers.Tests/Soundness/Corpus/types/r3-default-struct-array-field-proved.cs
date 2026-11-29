// A default struct holds a default ImmutableArray, and IsDefault says so: this is modelled as it really is.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public struct R3ArrayHolder
{
    public ImmutableArray<int> Items;
}

[Verifiable]
public static class R3DefaultArrayHolder
{
    public static bool IsDefaultOfDefault()
    {
        Spec.Ensures<bool>(r => r, "A default holder has a default array.");
        var h = default(R3ArrayHolder);
        return h.Items.IsDefault;
    }
}
