// Canary for the codescore gate: one method over every limit that the gate sets (cognitive complexity, nesting,
// NPath and parameters). build/quality/selftest.sh expects codescore.sh --canary to fail on it.
namespace Canary;

public static class Tangle
{
    public static int Route(int a, int b, int c, int d, int e, int f, int g, int h)
    {
        var total = 0;
        if (a > 0)
        {
            for (var i = 0; i < b; i++)
            {
                if (c > i)
                {
                    while (d > total)
                    {
                        if (e > 0 && f > 0 || g > 0)
                        {
                            total += h > 0 ? i : -i;
                        }
                        else
                        {
                            total++;
                        }
                    }
                }
            }
        }

        if (b > 0) { total++; }
        if (c > 0) { total++; }
        if (d > 0) { total++; }
        if (e > 0) { total++; }
        if (f > 0) { total++; }
        if (g > 0) { total++; }
        if (h > 0) { total++; }
        return total;
    }
}
