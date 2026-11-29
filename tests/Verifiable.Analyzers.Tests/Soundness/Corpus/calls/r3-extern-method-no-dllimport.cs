// An extern method without [DllImport] (here bound by the runtime, so a call fails) is native code too: a [Verifiable]
// caller cannot rely on it. (Before #146 a call to it counted as a call to verified code.)
// @expect: rejected
// @witness: Corpus.Calls.R3ExternNoImport.Positive(1)
using System.Runtime.CompilerServices;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3ExternNoImport
{
    [MethodImpl(MethodImplOptions.InternalCall)]
    private static extern int Native(int x);

    public static int Positive(int x)
    {
        Spec.Requires(x > 0, "Positive input.");
        return Native(x);
    }
}
