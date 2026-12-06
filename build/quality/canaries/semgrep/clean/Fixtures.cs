namespace Canary;

// A test that holds deliberately bad C# as text. Semgrep must not report anything here.
public sealed class Fixtures
{
    private const string Raw = """
        #pragma warning disable VER102
        [SuppressMessage("x", "y")]
        public void M() { try { } catch { } }
        """;

    private const string Plain = "#pragma warning disable VER102\n[Fact(Skip = \"x\")]";

    public void Handles()
    {
        try { Handles(); } catch (System.InvalidOperationException e) { System.Console.Error.WriteLine(e); }
    }
}
