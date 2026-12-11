// #271: the controls for indexer arguments. An indexer's contract and its expression body read its arguments, bound to
// the getter's parameters as a method's are, so what it returns is known at the read, and its precondition is a goal there.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record IpxSquare(int Size);

[Verifiable]
public sealed record IpxGrid(int Width)
{
    public int this[int row, int column]
    {
        get
        {
            Spec.Requires(row >= 0 && row < 100 && column >= 0 && column < 100, "Inside the grid.");
            Spec.Ensures<int>(r => r == row * 100 + column, "Cells are numbered row by row.");
            return row * 100 + column;
        }
    }

    public int this[IpxSquare s]
    {
        get
        {
            Spec.Ensures<int>(r => r == s.Size, "The size of the square.");
            return s.Size;
        }
    }

    public int this[short k] => k * 2;
}

[Verifiable]
public static class IpxApp
{
    public static int Cell(int row, int column)
    {
        Spec.Requires(row >= 0 && row < 100 && column >= 0 && column < 100, "Inside the grid.");
        Spec.Ensures<int>(r => r == row * 100 + column, "The cell's number.");
        return new IpxGrid(1)[row, column];
    }

    public static int Named()
    {
        Spec.Ensures<int>(r => r == 304, "Named arguments bind by name.");
        return new IpxGrid(1)[column: 4, row: 3];
    }

    public static int Size(int n)
    {
        Spec.Ensures<int>(r => r == n, "The size of a new square.");
        return new IpxGrid(1)[new IpxSquare(n)];
    }

    public static int Twice(short k)
    {
        Spec.Ensures<int>(r => r == k * 2, "The expression body reads its argument.");
        return new IpxGrid(1)[k];
    }
}
