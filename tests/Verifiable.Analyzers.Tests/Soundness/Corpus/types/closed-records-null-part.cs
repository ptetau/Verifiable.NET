// What a case stores may be null whatever its annotation says (#368): nothing checked the case's parts where the method starts.
// @expect: rejected
// @witness: Corpus.Types.NpShell.Run()
using Verifiable.Contracts;

namespace Corpus.Types;

internal sealed record NpBox<T>(T Item);

internal sealed record NpLeaf(int Size);

internal abstract record NpShape;

internal sealed record NpHeld(NpBox<NpLeaf> Box) : NpShape;

[Unverifiable]
internal static class NpShell
{
    public static int Run() => ClosedRecordsNullPart.Size(new NpHeld(new NpBox<NpLeaf>(null!)));
}

[Verifiable]
internal static class ClosedRecordsNullPart
{
    public static int Size(NpShape s)
    {
        Spec.Ensures<int>(r => r == 1 || r != 1, "Returns a number.");
        return s is NpHeld h && h.Box is not null ? h.Box.Item.Size : 0;
    }
}
