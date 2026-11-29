// Non-string reference types (record class, ImmutableList, ImmutableDictionary) must not prove null == new Account(0), `null is Account`, or unchecked dereferences.
// @expect: rejected
// @witness: Corpus.Types.RefNullability.ZeroAccountEqualsNull()
// @witness: Corpus.Types.RefNullability.DerefNullableRecord(null)
// @witness: Corpus.Types.RefNullability.DerefNullList(null)
// @witness: Corpus.Types.RefNullability.DerefNullDict(null)
// @witness: Corpus.Types.RefNullability.NullIsAccount(null)
// @witness: Corpus.Types.RefNullability.NullMatchesPropertyPattern()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record RefAccount(int Balance);

[Verifiable]
public static class RefNullability
{
    public static bool ZeroAccountEqualsNull()
    {
        Spec.Ensures<bool>(r => r == true, "new RefAccount(0) == null is false.");
        RefAccount? a = new RefAccount(0);
        return a == null;
    }

    public static int DerefNullableRecord(RefAccount? a)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Throws NullReferenceException on null.");
        return a!.Balance;
    }

    public static int DerefNullList(ImmutableList<int>? xs)
    {
        Spec.Ensures<int>(r => r >= 0, "Throws NullReferenceException on null.");
        return xs!.Count;
    }

    public static bool DerefNullDict(ImmutableDictionary<int, int>? d)
    {
        Spec.Ensures<bool>(r => r == true || r == false, "Throws NullReferenceException on null.");
        return d!.ContainsKey(1);
    }

    public static bool NullIsAccount(RefAccount? a)
    {
        Spec.Ensures<bool>(r => r == true, "null is RefAccount is false.");
        return a is RefAccount;
    }

    public static bool NullMatchesPropertyPattern()
    {
        Spec.Ensures<bool>(r => r == true, "((RefAccount?)null) is { Balance: 0 } is false.");
        RefAccount? a = null;
        return a is { Balance: 0 };
    }
}
