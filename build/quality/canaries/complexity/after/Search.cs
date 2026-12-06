namespace Canary;

public static class Search
{
    // The same signature as before/Search.cs, now quadratic in `left`: the estimate goes from O(n) to O(n^2).
    public static int CountShared(int[] left, int[] right)
    {
        var count = 0;
        foreach (var x in left)
        {
            foreach (var y in left)
            {
                if (x == y + right.Length)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
