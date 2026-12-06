// #250 (found in the review of #247): the compiler calls an interpolated string handler's AppendFormatted for
// `Log($"x{s}")`, so its name is written nowhere. #247 made a method that was not checked an error only when code here
// might call it, found by searching the source for its name, so AppendFormatted (which cannot be translated: a type
// pattern) was only a warning while A and ACall were proved. Both throw SwitchExpressionException for a plain shape.
// A method that was not checked is now an error wherever and however it is called.
// @expect: rejected
// @witness: Corpus.Calls.UncheckedHandler.ACall()
// @witness: Corpus.Calls.UncheckedHandler.A(new Corpus.Calls.UhhShape(1))
using System.Runtime.CompilerServices;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record UhhShape(int Size);

[Verifiable]
public sealed record UhhSquare(int Size) : UhhShape(Size);

[Verifiable]
[InterpolatedStringHandler]
public readonly ref struct UhhHandler
{
    public UhhHandler(int literalLength, int formattedCount)
    {
    }

    public void AppendLiteral(string s)
    {
    }

#pragma warning disable CS8509 // the switch is not exhaustive on purpose
    public void AppendFormatted(UhhShape s)
    {
        var k = s switch { UhhSquare => 1 };
    }
#pragma warning restore CS8509
}

[Verifiable]
public static class UncheckedHandler
{
    public static void Log(UhhHandler h)
    {
    }

    public static int A(UhhShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == 1, "Wrong: AppendFormatted throws for a plain shape.");
        Log($"x{s}");
        return 1;
    }

    public static int ACall()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: A throws.");
        return A(new UhhShape(1));
    }
}
