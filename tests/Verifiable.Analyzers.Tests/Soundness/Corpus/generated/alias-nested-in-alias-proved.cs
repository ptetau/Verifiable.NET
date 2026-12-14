// #348 control: an alias nested in another alias. The inner alias's template declares the outer one too, as a wrapper
// with nothing in it but the inner type; that is neither a second template of the outer alias nor a part its generator
// did not see, so neither alias is refused (VER108) and both templates are trusted.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("Not negative.")]
public readonly partial record struct Shelf
{
    public static bool IsValid(int value) => value >= 0;

    [TypeAlias<int>("Positive.")]
    public readonly partial record struct Slot
    {
        public static bool IsValid(int value) => value > 0;
    }
}

[Verifiable]
public static class NestedAliasUse
{
    public static int MakeShelf()
    {
        Spec.Ensures<int>(r => r == 3, "Three.");
        return Shelf.From(3).Value;
    }

    public static int MakeSlot()
    {
        Spec.Ensures<int>(r => r == 4, "Four.");
        return Shelf.Slot.From(4).Value;
    }

    public static bool Ordered(Shelf a, Shelf b)
    {
        Spec.Ensures<bool>(r => r == (a.Value < b.Value), "As the values.");
        return a < b;
    }
}
