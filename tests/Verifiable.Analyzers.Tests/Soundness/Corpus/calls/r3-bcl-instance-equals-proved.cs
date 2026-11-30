// A correct program: Equals(T) of the primitives, string and decimal compares by value (ordinal for a string, 1.0m equals 1.00m).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclInstanceEqualsProved
{
    public static bool SameInt(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameLong(long a, long b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameUInt(uint a, uint b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameULong(ulong a, ulong b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameShort(short a, short b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameUShort(ushort a, ushort b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameByte(byte a, byte b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameSByte(sbyte a, sbyte b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameChar(char a, char b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameBool(bool a, bool b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals is ==.");
        return a.Equals(b);
    }

    public static bool SameDecimal(decimal a, decimal b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals compares the value, not the scale.");
        return a.Equals(b);
    }

    public static bool SameString(string a, string b)
    {
        Spec.Requires(a != null, "The receiver is given.");
        Spec.Ensures<bool>(r => r == (a == b), "Ordinal, and false for a null argument.");
        return a.Equals(b);
    }

    public static bool NothingEqualsNull(string a)
    {
        Spec.Requires(a != null, "The receiver is given.");
        Spec.Ensures<bool>(r => !r, "A string never equals null.");
        return a.Equals(null);
    }
}
