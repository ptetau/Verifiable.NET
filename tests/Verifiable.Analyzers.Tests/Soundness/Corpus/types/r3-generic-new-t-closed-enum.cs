// MakeNew<T>() returns new T(); at T = R3GNStatus that is 0, which is not a declared member of the closed enum.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3GenNew.Use()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public enum R3GNStatus { Open = 1, Closed = 2 }

[Verifiable]
public static class R3GenNew
{
    public static T MakeNew<T>() where T : new() => new T();

    public static int Use()
    {
        Spec.Ensures<int>(r => r == 1 || r == 2, "A status is Open or Closed.");
        return (int)MakeNew<R3GNStatus>();
    }
}
