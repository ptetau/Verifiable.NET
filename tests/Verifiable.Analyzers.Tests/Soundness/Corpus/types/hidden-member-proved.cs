// #249 controls: reading members by the symbol the compiler bound proves what C# does with hidden, overridden and
// inherited members, and ordinary inheritance and virtual overrides are still proved. BaseAssignment and
// DeconstructHiding are the controls of the #251 review.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HpvShape(int Size)
{
    public int Area => Size;
    public virtual int Sides() => 0;
}

[Verifiable]
public sealed record HpvSquare(int Size) : HpvShape(Size)
{
    public new int Area => 0;
    public override int Sides() => 4;
}

[Verifiable]
public record HpvB
{
    public int Size { get; init; }
    public int BaseSize() => Size;
}

[Verifiable]
public sealed record HpvD : HpvB
{
    public new int Size { get; init; }
    public bool Differ() => base.Size != Size;
}

[Verifiable]
public record HpvVB
{
    public virtual int X { get; init; }
    // No `int ViaBase() => X;` here: since #250 a method of an unsealed type that reads its own virtual property is
    // refused, as a subclass elsewhere may override it with code nobody checked (MemberHidingTests).
}

[Verifiable]
public sealed record HpvVD : HpvVB
{
    public override int X { get; init; }
    public int BaseX() => base.X;
}

[Verifiable]
public record HpvGB
{
    public virtual int X { get; init; }
}

[Verifiable]
public sealed record HpvGD : HpvGB
{
    public override int X => 7;
}

[Verifiable]
public sealed record HpvBaseSet : HpvVB
{
    public override int X { get; init; }
    public HpvBaseSet(int v) { base.X = v; }
    public int BaseX() => base.X;
}

[Verifiable]
public record HpvPB(int X, int Y);

[Verifiable]
public sealed record HpvPD(int X, int Y) : HpvPB(0, Y)
{
    public new int X { get; init; } = X;
}

[Verifiable]
public static class HiddenProved
{
    private static int AreaOf<TT>(TT x) where TT : HpvShape => x.Area;

    public static bool Inherited()
    {
        Spec.Ensures<bool>(r => r, "An inherited computed property reads the base's field.");
        var sq = new HpvSquare(3);
        return sq.Sides() == 4 && sq.Size == 3 && ((HpvShape)sq).Size == 3;
    }

    public static bool Generic()
    {
        Spec.Ensures<bool>(r => r, "The constraint's Area is read, the size.");
        return AreaOf(new HpvSquare(3)) == 3 && new HpvSquare(3).Area == 0;
    }

    public static bool Initializer()
    {
        Spec.Ensures<bool>(r => r, "The initializer sets the hiding property; the hidden one keeps 0.");
        var d = new HpvD { Size = 5 };
        return d.Size == 5 && d.BaseSize() == 0 && d.Differ() && d is { Size: 5 };
    }

    public static bool With()
    {
        Spec.Ensures<bool>(r => r, "'with' sets the hiding property; the hidden one keeps its value.");
        var d = new HpvD() with { Size = 6 };
        return d.Size == 6 && d.BaseSize() == 0;
    }

    public static bool Override()
    {
        Spec.Ensures<bool>(r => r, "The override's init and get run; the base's backing field keeps 0.");
        var d = new HpvVD { X = 5 };
        return d.X == 5 && d.BaseX() == 0 && (d with { X = 6 }).X == 6;
    }

    public static bool BaseAssignment()
    {
        Spec.Ensures<bool>(r => r, "'base.X = v' stores into the base's field; the override's keeps 0.");
        var d = new HpvBaseSet(5);
        return d.BaseX() == 5 && d.X == 0;
    }

    public static bool DeconstructHiding(HpvPD d)
    {
        Spec.Requires(d != null, "d");
        Spec.Ensures<bool>(r => r, "The compiler's Deconstruct reads the hiding X.");
        var (a, b) = d;
        return a == d.X && b == d.Y && d is HpvPD(var c, _) && c == d.X;
    }

    public static bool GetterOverride()
    {
        Spec.Ensures<bool>(r => r, "The overriding getter runs; the base's init stores into the base's field.");
        return new HpvGD { X = 5 }.X == 7;
    }
}
