namespace Canary;

public static class Grow
{
    public static int Classify(int a, int b, int c)
    {
        var r = 0;
        if (a > 0) { if (b > 0) { if (c > 0) { r = 1; } else if (c < -5) { r = 2; } } else if (b < -3) { r = 3; } }
        else if (a < -1) { if (b > 2 || c > 2) { r = 4; } else if (b < 0 && c < 0) { r = 5; } }
        if (r == 0 && (a == b || b == c)) { r = 6; }
        return r;
    }
}
