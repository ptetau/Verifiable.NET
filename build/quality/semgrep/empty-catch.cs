namespace SemgrepTests;

public sealed class EmptyCatch
{
    public void M()
    {
        // ruleid: verifiable.empty-catch
        try { M(); } catch { }

        // ruleid: verifiable.empty-catch
        try { M(); } catch (System.Exception e) { }

        // ruleid: verifiable.empty-catch
        try { M(); } catch (System.InvalidOperationException) { /* ignored */ }

        // ok: verifiable.empty-catch
        try { M(); } catch (System.Exception e) { System.Console.Error.WriteLine(e); }

        // ok: verifiable.empty-catch
        try { M(); } catch (System.IO.IOException) { throw; }
    }
}
