using System.Collections.Immutable;

namespace Verifiable.Analyzers;

/// <summary>
/// What <see cref="RuledShape.Of"/> answers. <see cref="Reasons"/> is empty when a value of the type exists only through
/// its construction check and never changes afterwards. A <see langword="default"/> of a struct is no reason: no
/// constructor runs for it, so an entry still has to ask it the rule (<see cref="DefaultSkipsTheCheck"/>), and whether it
/// holds a null or a default where the type says it cannot (<see cref="DefaultBreaksAPart"/>).
/// <see cref="WalkOnly"/> are the reasons that only keep the entry walk and are not to be errors: a settable member of a
/// struct that the rule does not read, which the owner left free.
/// </summary>
internal sealed record ShapeAnswer(
    ImmutableArray<string> Reasons, ImmutableArray<string> WalkOnly, bool DefaultSkipsTheCheck, bool DefaultBreaksAPart)
{
    public bool Passes => Reasons.IsEmpty;
}
