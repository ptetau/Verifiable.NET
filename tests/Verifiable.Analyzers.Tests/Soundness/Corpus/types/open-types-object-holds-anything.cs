// A value typed object can be of a type nobody proved: Describe is right only for the kinds its author thought of, and
// nothing says that those are all.
// @expect: rejected
// @no-witness: nothing here breaks a contract. The program is refused because `object` does not say what it holds.
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record OtoNote(string Text, object Attachment);

[Verifiable]
public static class OtoApp
{
    public static bool HasOne(OtoNote note)
    {
        Spec.Ensures<bool>(r => r == (note.Attachment is not null), "Whether there is an attachment.");
        return note.Attachment is not null;
    }
}
