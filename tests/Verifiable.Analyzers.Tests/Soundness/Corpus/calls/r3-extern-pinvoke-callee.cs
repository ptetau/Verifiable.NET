// A P/Invoke method declared inside a [Verifiable] class runs native code the prover cannot see: it may have side effects,
// return a different value on each call, or fail to load. A verified caller must be refused (VER006), not let through as
// if the callee were a verified method. (Before #146 the extern method had no body, so nothing checked it, and a call to
// it counted as a call to verified code.)
// @expect: rejected
// @witness: Corpus.Calls.R3ExternPInvoke.Read(1)
using System.Runtime.InteropServices;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3ExternPInvoke
{
    [DllImport("verifiable-corpus-no-such-native-library")]
    private static extern int Next(int seed);

    public static int Read(int seed)
    {
        Spec.Requires(seed > 0, "A positive seed.");
        return Next(seed);
    }
}
