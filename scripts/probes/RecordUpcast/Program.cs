// Checks, on the runtime it runs on, the facts behind the analyzer's model of an upcast (#243): a value of a derived
// class seen as its base class. The model keeps null as null and keeps the base class's stored fields, and nothing else;
// what would need more (equality, the runtime type, `with`, a virtual member, a hiding member) is refused. Every line that
// starts with "VIOLATION" is a case where the model, or a refusal's reason, would be wrong.
using System.Reflection;

var violations = 0;
var checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok)
    {
        violations++;
        Console.WriteLine("VIOLATION " + what);
    }
}

Console.WriteLine($"Runtime {Environment.Version}");

static Type EqualityContractOf(object o) =>
    (Type)o.GetType().GetProperty("EqualityContract", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;

foreach (var n in new[] { int.MinValue, -1, 0, 1, 7, int.MaxValue })
{
    // ---- What the model keeps: null, and the base class's fields, read the same through either type ----
    var sq = new Square(n);
    Shape up = sq;
    Check(up.Size == sq.Size, $"Size through the base type of Square({n})");
    Check(ReferenceEquals(up, sq), "an upcast is the same object");

    var tagged = new Tagged(n, n ^ 0x5A5A);
    Shape upTagged = tagged;
    Check(upTagged.Size == n, $"the base Size of Tagged({n}, ...) is the Size passed to the base");

    var leaf = new Leaf(n, unchecked(n + 1), 3);
    Shape upLeaf = leaf;
    Mid upMid = leaf;
    Check(upLeaf.Size == leaf.Size && upMid.Size == leaf.Size && upMid.Extra == leaf.Extra, $"fields through two levels of Leaf({n})");

    var scaled = new Scaled(n / 4);
    Shape upScaled = scaled;
    Check(upScaled.Size == (n / 4) * 2, $"a base call that computes its argument stores what it computed ({n})");

    // A positional pattern on the base type calls the base record's Deconstruct, which reads the base properties.
    Check(up is Shape(var deconstructed) && deconstructed == n, $"positional pattern on an upcast Square({n})");
    Check(up is Shape { Size: var viaProperty } && viaProperty == n, $"property pattern on an upcast Square({n})");

    // ---- Type tests: an upcast value is still of its own class (so the model refuses tests for other classes) ----
    Check(up is Square, "an upcast Square is a Square");
    Check(up is Shape, "an upcast Square is a Shape");
    Check(up.GetType() == typeof(Square), "GetType of an upcast Square");
    Check(new Shape(n) is not Square, "a plain Shape is not a Square");
    Check((up switch { Square => 1, _ => 0 }) == 1, "a type switch on an upcast Square");

    // ---- Equality compares EqualityContract, the runtime type: never equal to a plain base record ----
    var plain = new Shape(n);
    Check(up.Size == plain.Size, "same Size");
    Check(!(up == plain) && up != plain, $"== on Square({n}) seen as Shape and Shape({n})");
    Check(!up.Equals(plain) && !plain.Equals(up), "Equals in both directions");
    Check(!up.Equals((object)plain) && !plain.Equals((object)up), "Equals(object) in both directions");
    Check(!EqualityComparer<Shape>.Default.Equals(up, plain), "EqualityComparer<Shape>.Default");
    Check(EqualityContractOf(up) == typeof(Square) && EqualityContractOf(plain) == typeof(Shape), "EqualityContract is the runtime type");
    Check(up == (Shape)new Square(n), "two Squares with the same Size are equal through the base type");
    Check(!(upTagged == (Shape)new Tagged(n, (n ^ 0x5A5A) + 1)) || (n ^ 0x5A5A) == int.MaxValue,
        "equality through the base type also compares the derived record's own fields");
    var set = new HashSet<Shape> { up, plain };
    Check(set.Count == 2, "a set of Shape holds a Square and a Shape with the same Size apart");
    Check(!new[] { up }.Contains(plain), "Contains compares the runtime type");

    // ---- `with` on the base type copies the runtime type and the derived fields ----
    Shape copied = upTagged with { Size = 1 };
    Check(copied is Tagged t && t.Tag == tagged.Tag, "'with' through the base type keeps the derived class and its fields");

    // ---- A virtual member through the base type runs the override ----
    VBase vb = new VLeaf(n, unchecked(n + 1));
    Check(vb.Get() == ((VLeaf)vb).Y, "a virtual call through the base type runs the sealed override");

    // ---- A hiding member: the two types read different storage (so the model refuses the upcast) ----
    var hd = new Hiding(n, 5);
    HiddenBase hb = hd;
    Check(hb.Size == 5 && hd.Size == n, "a 'new' member reads its own storage, the base type the base's");

    // ---- A virtual auto-property overridden by a computed one: the base type runs the override ----
    VAuto va = new VAutoLeaf { Size = n };
    Check(va.Size == 5, "a virtual auto-property read through the base type runs the override");
}

// ---- Null stays null ----
Square? none = null;
Shape? upNone = none;
Check(upNone is null, "an upcast null is null");
Check(upNone is not Shape, "an upcast null matches no type pattern");

// ---- A cast to the derived class throws for a plain base value ----
Shape baseOnly = new Shape(1);
var threw = false;
try { _ = ((Square)baseOnly).Size; } catch (InvalidCastException) { threw = true; }
Check(threw, "a downcast of a plain Shape throws InvalidCastException");
Check(baseOnly as Square is null, "'as' to the derived class gives null for a plain Shape");

// ---- Classes that are not records: the same, by reference ----
Animal a = new Dog(4, 1);
Check(a.Legs == 4, "a class's base field through the base type");

Console.WriteLine($"{checks} checks");
Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
return violations == 0 ? 0 : 1;

public record Shape(int Size);
public sealed record Square(int Size) : Shape(Size);
public sealed record Tagged(int Size, int Tag) : Shape(Size);
public record Mid(int Size, int Extra) : Shape(Size);
public sealed record Leaf(int Size, int Extra, int More) : Mid(Size, Extra);
public sealed record Scaled(int Side) : Shape(Side * 2);
public record VBase(int X) { public virtual int Get() => X; }
public sealed record VLeaf(int X, int Y) : VBase(X) { public override int Get() => Y; }
public record HiddenBase(int Size);
public sealed record Hiding(int Size, int Other) : HiddenBase(Other) { public new int Size { get; init; } = Size; }
public record VAuto { public virtual int Size { get; init; } }
public sealed record VAutoLeaf : VAuto { public override int Size { get => 5; init { } } }
public class Animal { public int Legs { get; } public Animal(int legs) { Legs = legs; } }
public sealed class Dog : Animal { public int Tail { get; } public Dog(int legs, int tail) : base(legs) { Tail = tail; } }
