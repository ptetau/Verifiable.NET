namespace Canary;

public static class Nested
{
    // Cognitive complexity well above 15 (S3776), nesting deeper than 3 (S134).
    public static int Score(int[] xs, string mode)
    {
        var total = 0;
        foreach (var x in xs)
        {
            if (x > 0)
            {
                for (var i = 0; i < x; i++)
                {
                    if (i % 2 == 0 && x % 3 == 0 || i == 7)
                    {
                        while (total < 100 && i > 1)
                        {
                            total += i;
                        }
                    }
                    else if (i % 5 == 0)
                    {
                        total -= 1;
                    }
                }
            }
            else if (x < -10)
            {
                total += x > -20 ? 1 : 2;
            }
        }

        // String equality with == instead of string.Equals and a StringComparison (MA0006).
        if (mode == "double")
        {
            total *= 2;
        }

        return total;
    }
}
