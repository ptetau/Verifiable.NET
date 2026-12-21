// #356, correct: the parameterless ToString() of an unsigned integer never reads the culture, so it never throws and is not
// null. Its text is not constrained, so the postconditions say nothing more.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class UnsignedToString
{
    public static string OfByte(byte x)
    {
        Spec.Ensures<string>(r => r != null, "The text exists.");
        return x.ToString();
    }

    public static string OfUShort(ushort x)
    {
        Spec.Ensures<string>(r => r != null, "The text exists.");
        return x.ToString();
    }

    public static string OfUInt(uint x)
    {
        Spec.Ensures<string>(r => r != null, "The text exists.");
        return x.ToString();
    }

    public static string OfULong(ulong x)
    {
        Spec.Ensures<string>(r => r != null, "The text exists.");
        return x.ToString();
    }
}
