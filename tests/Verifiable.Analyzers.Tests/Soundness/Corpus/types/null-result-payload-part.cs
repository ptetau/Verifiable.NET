// #319: a Result<NrpSquare?, string> that succeeded with null was handed on as a Result<NrpSquare, string>. Read is
// proved as if a successful payload is not null, and the slots of a Result were passed over by the check of the parts
// of a value, so Boom was proved: it throws NullReferenceException. Failed (whose payload is null whatever its type
// says, and is not read) is proved.
// @expect: rejected
// @witness: Corpus.Types.NrpApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NrpSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NrpApp
{
    public static int Read(Result<NrpSquare, string> r)
    {
        Spec.Ensures<int>(x => x == 7 || x == 0, "Seven, or nothing.");
        return r.IsSuccess ? r.Value.Seven() : 0;
    }

    public static int Boom()
    {
        Spec.Ensures<int>(x => x == 7 || x == 0, "Wrong: the payload is null.");
        var r = Result<NrpSquare?, string>.Ok(null);
        return Read(r!);
    }

    public static int Failed()
    {
        Spec.Ensures<int>(x => x == 7 || x == 0, "A failed result has no payload to read.");
        var r = Result<NrpSquare?, string>.Fail("none");
        return Read(r!);
    }
}
