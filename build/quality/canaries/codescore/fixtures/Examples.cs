// One example for each metric rule in build/quality/codescore-metrics.md. expected.json holds the values, computed by
// hand. `codescore.sh --conform` (run by selftest.sh) fails when the scorer gives another value.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Codescore.Fixtures;

public class Examples
{
    public int CostNested(Order order, User user)
    {
        if (order != null)
        {
            if (user.Active)
            {
                if (order.Total > 100)
                {
                    return 0;
                }
                else
                {
                    return 5;
                }
            }
            else
            {
                return 10;
            }
        }
        return -1;
    }

    public int CostGuarded(Order order, User user)
    {
        if (order == null)
            return -1;
        if (!user.Active)
            return 10;
        if (order.Total > 100)
            return 0;
        return 5;
    }

    public bool MixedOperators(bool a, bool b, bool c, bool d)
    {
        return a && b || c && d;
    }

    public int OneOperatorRun(bool a, bool b, bool c)
    {
        if (a && b && c)
            return 1;
        return 0;
    }

    public string ElseIfChain(int x)
    {
        if (x == 1)
            return "one";
        else if (x == 2)
            return "two";
        else if (x == 3)
            return "three";
        else
            return "many";
    }

    public int Dispatch(string cmd)
    {
        int run;
        switch (cmd)
        {
            case "start":
                run = 1;
                break;
            case "stop":
                run = 0;
                break;
            default:
                run = -1;
                break;
        }
        return run;
    }

    public void NestedLoops(int[] xs)
    {
        foreach (var x in xs)
        {
            var y = x;
            while (y > 0)
                y--;
        }
    }

    public void Handlers()
    {
        try
        {
            Work();
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (KeyNotFoundException)
        {
            return;
        }
        finally
        {
            Cleanup();
        }
    }

    public IEnumerable<int> LambdaTernary(int[] xs)
    {
        return xs.OrderBy(x => x != 0 ? x : 0);
    }

    public int Factorial(int n)
    {
        if (n <= 1)
            return 1;
        return n * Factorial(n - 1);
    }

    public List<int> Outer(int[] items)
    {
        // A local function is its own function. Its body does not count for Outer.
        int Inner(int x)
        {
            if (x != 0)
                return x;
            return 0;
        }

        return items.Select(Inner).ToList();
    }

    private void Work() { }

    private void Cleanup() { }
}

public class Store
{
    private readonly Dictionary<string, int> data = new();

    public int Get(string key)
    {
        return data.GetValueOrDefault(key);
    }

    public void Put(string key, int value)
    {

        // blank and comment lines are not code lines
        data[key] = value;
    }
}

public class Extras
{
    private static readonly Func<int, int> Sign = x => x > 0 ? 1 : -1;

    private int count;
    private bool closed;

    // The body of `using` and of `lock` counts for NPath. Neither adds complexity or nesting.
    public int Wrapped(object gate, int x)
    {
        using (var r = Open())
        {
            if (x > 0) { x++; }
            if (x > 1) { x++; }
        }
        lock (gate)
        {
            if (x > 2) { x++; }
        }
        return x;
    }

    // A catch with a branch. NPath adds the paths of the catch body. The `when` filter is a decision.
    public int CatchBranches(int x)
    {
        try
        {
            x = Run(x);
        }
        catch (ArgumentException e) when (e.ParamName != null)
        {
            if (x > 0) { return 1; }
            return 2;
        }
        return x;
    }

    // A switch expression: one cognitive point, a decision for each arm after the first, a path for each arm.
    public string SwitchExpression(int x) => x switch
    {
        1 => "one",
        2 => "two",
        _ => "many",
    };

    // Labels that share a body are one path. Each label after the first is a decision. No default: one more path.
    public int SharedLabels(int x)
    {
        switch (x)
        {
            case 1:
            case 2:
                return 10;
            case 3:
                return 20;
        }
        return 0;
    }

    // `and` and `or` in a pattern count as boolean operators.
    public bool Patterns(int x)
    {
        if (x is > 0 and < 5 or 7) { return true; }
        return false;
    }

    // A lambda with statements: its paths multiply, and its code is one level deeper.
    public void StatementLambda(List<int> xs)
    {
        xs.ForEach(x =>
        {
            if (x > 0) { Run(x); }
        });
    }

    // A call to another overload is not recursion.
    public int Overload(int a) => Overload(a, 0);

    public int Overload(int a, int b) => a + b;

    // A call to the method itself is recursion: one cognitive point, and the call does not count for fan-out.
    public int Countdown(int n)
    {
        if (n <= 0) { return 0; }
        return this.Countdown(n - 1);
    }

    // `??` and `?.` are decisions for cyclomatic complexity only.
    public int NullOperators(string s) => s?.Length ?? 0;

    // An optional parameter and a `params` array are parameters.
    public int ManyParameters(int a, int b = 2, params int[] rest) => a + b + rest.Length;

    // Loop conditions: each boolean operator is a decision and a path.
    public int Loops(int a, int b)
    {
        for (var i = 0; i < a && i < b; i++) { a--; }
        do { b--; } while (a > 0 || b > 0);
        return a;
    }

    // An accessor with a body and an expression-bodied property are functions.
    public int Clamped
    {
        get { return count < 0 ? 0 : count; }
    }

    public bool IsEmpty => count == 0 || closed;

    private static IDisposable Open() => null;

    private static int Run(int x) => x;
}

public record Order(int Total);

public record User(bool Active);
