using System.Diagnostics.CodeAnalysis;

// ruleid: verifiable.new-suppress-message
[assembly: SuppressMessage("Style", "IDE0001")]

namespace SemgrepTests;

// ruleid: verifiable.new-pragma-warning-disable
#pragma warning disable CS0168
#pragma warning restore CS0168

public sealed class Suppressions
{
    // ruleid: verifiable.new-suppress-message
    [SuppressMessage("Design", "CA1000")]
    public void A() { }

    // ruleid: verifiable.new-suppress-message
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute("Design", "CA1000")]
    public void B() { }

    // ruleid: verifiable.new-unverifiable
    [Unverifiable]
    public void C() { }

    // ruleid: verifiable.new-unverifiable
    [Verifiable.Contracts.Unverifiable("reads the clock")]
    public void D() { }

    // Fixtures inside strings are not findings.
    // ok: verifiable.new-pragma-warning-disable
    private const string Raw = """
        #pragma warning disable VER102
        [SuppressMessage("x", "y")]
        [Unverifiable]
        """;

    // ok: verifiable.new-pragma-warning-disable
    private const string Plain = "#pragma warning disable VER102\n[Unverifiable]";

    // ok: verifiable.new-unverifiable
    [Verifiable]
    public void E() { }
}
