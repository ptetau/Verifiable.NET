namespace Canary;

public static class Search
{
    public static int CountShared(int[] left, int[] right)
    {
        var count = 0;
        foreach (var x in left)
        {
            if (x == right.Length)
            {
                count++;
            }
        }

        return count;
    }
}
