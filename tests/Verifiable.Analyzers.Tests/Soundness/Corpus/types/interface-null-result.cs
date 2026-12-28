// C# only warns when an implementation may give null and the interface says it does not. The caller relies on the interface.
// @expect: rejected
// @witness: Corpus.Types.InrApp.Length()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IInrNamed
{
    InrName Name();
}

[Verifiable]
public sealed record InrName(int Length);

[Verifiable]
public sealed record InrNone : IInrNamed
{
#nullable disable warnings
    public InrName? Name() => null;
#nullable restore warnings
}

[Verifiable]
public static class InrApp
{
    public static int Length() => Of(new InrNone());

    private static int Of(IInrNamed named) => named.Name().Length;
}
