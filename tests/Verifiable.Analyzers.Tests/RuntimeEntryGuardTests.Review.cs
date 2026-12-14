using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Regressions from the review of the run-time entry checks (#323): a guard call anywhere but first is refused, a file
/// cannot change the symbol, code that runs before the guard is refused, and nested guards share what they checked.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string SneakSource = """
        using Verifiable.Contracts;
        [Verifiable]
        public static partial class Target
        {
            public static int Same(int value)
            {
                VerifiableEntry.Same(value);
                return value;
            }

            public static int Sneak()
            {
                Spec.Ensures<int>(r => r == 0, "It is zero.");
                int y = 0;
                VerifiableEntry.Same(y = 5);
                return y;
            }
        }
        """;

    [Fact]
    public async Task AGuardCallThatIsNotFirst_IsRefused_ByTheProverAndVer009_InEveryBuild()
    {
        foreach (var symbols in new[] { Array.Empty<string>(), new[] { Symbol } })
        {
            var diagnostics = await Analyze(SneakSource, symbols);
            Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("not as the first statement", StringComparison.Ordinal));
            Assert.Contains(diagnostics, d => d.Id != "VER009" && d.Severity == DiagnosticSeverity.Error &&
                d.GetMessage(CultureInfo.InvariantCulture).Contains("calls an entry guard", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task TheArgumentsOfAGuardCallThatIsNotFirst_AreWalkedForObligations()
    {
        const string source = """
            using Verifiable.Contracts;
            [MustConsume]
            public readonly record struct Command(int Id);
            [Verifiable]
            public static partial class Target
            {
                public static int Same(int value)
                {
                    VerifiableEntry.Same(value);
                    return value;
                }

                [ConsumesObligation]
                public static int Send(Command command) => 1;

                public static int Twice(Command command)
                {
                    var sent = 0;
                    VerifiableEntry.Same(Send(command));
                    return Send(command) + sent;
                }
            }
            """;

        // With the checks on, the guard call's argument sends the command a first time: the walk must see it.
        var diagnostics = await Analyze(source, Symbol);
        Assert.Contains(diagnostics, d => d.Id == "VER007");
    }

    [Theory]
    [InlineData("#undef VERIFIABLE_RUNTIME_CHECKS")]
    [InlineData("#define VERIFIABLE_RUNTIME_CHECKS")]
    public async Task ADirectiveThatChangesTheSymbol_IsVer009(string directive)
    {
        var source = directive + "\n" + Scenarios[CageEntryFact.Invariant].Source;
        foreach (var symbols in new[] { Array.Empty<string>(), new[] { Symbol } })
        {
            var diagnostics = await Analyze(source, symbols);
            Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("changes `VERIFIABLE_RUNTIME_CHECKS` in this file", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task On_AConstructorInitializerThatComputesWithTheParameters_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public partial class Shape
            {
                public Shape(int size)
                {
                    Size = size;
                }

                public int Size { get; }
            }
            [Verifiable]
            public sealed partial class Square : Shape
            {
                public Square(Tag tag) : base(tag.Size)
                {
                    VerifiableEntry.Constructor(tag);
                }
            }
            [Verifiable]
            public sealed partial class Plain : Shape
            {
                public Plain(int size, Tag tag) : base(size)
                {
                    VerifiableEntry.Constructor(size, tag);
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        var ver009 = diagnostics.Where(d => d.Id == "VER009").ToList();
        Assert.Single(ver009);
        Assert.Contains("The argument `tag.Size` of the `base(...)` call", ver009[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_AnIterator_IsVer009()
    {
        const string source = """
            using System.Collections.Generic;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Verifiable]
            public static partial class Target
            {
                public static IEnumerable<int> Sizes(Tag tag)
                {
                    VerifiableEntry.Sizes(tag);
                    yield return tag.Size;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("is an iterator", StringComparison.Ordinal));
    }

    [Fact]
    public void NestedGuards_ShareWhatTheyChecked_AndFailOnWhatIsUnderWay()
    {
        var shared = new object();
        var outer = new EntryCheck("Outer.Member", typeof(string));
        try
        {
            Assert.True(outer.Enter(shared, 1));
            outer.Exit(shared, 1);

            // A guard that runs inside the first (an [Invariant] member's) does not check the same object again.
            var inner = new EntryCheck("Inner.Member", typeof(string));
            try
            {
                Assert.False(inner.Enter(shared, 1));
                Assert.True(inner.Enter(shared, 2));
                inner.Exit(shared, 2);
            }
            finally
            {
                inner.End();
            }

            // Another checker of another generated class is another check.
            Assert.False(outer.Enter(shared, 2));
            var other = new EntryCheck("Other.Member", typeof(int));
            try
            {
                Assert.True(other.Enter(shared, 1));
                other.Exit(shared, 1);
            }
            finally
            {
                other.End();
            }

            // a -> b -> a: b's checks reached a while a's were under way, so b is not taken for checked by another guard.
            var a = new object();
            var b = new object();
            Assert.True(outer.Enter(a, 3));
            Assert.True(outer.Enter(b, 3));
            Assert.False(outer.Enter(a, 3));
            outer.Exit(b, 3);
            var during = new EntryCheck("During.Member", typeof(string));
            try
            {
                // A rule of a hands a, or a value that reaches it, to a guarded member, whose proof would rest on a: it fails.
                Assert.Throws<PreconditionViolationException>(() => during.Enter(a, 3));
                Assert.True(during.Enter(b, 3));
                Assert.Throws<PreconditionViolationException>(() => during.Enter(a, 3));
            }
            finally
            {
                during.End();
            }

            // What the failed guard left under way is dropped: b is neither under way nor taken for checked.
            var after = new EntryCheck("After.Member", typeof(string));
            try
            {
                Assert.True(after.Enter(b, 3));
                after.Exit(b, 3);
            }
            finally
            {
                after.End();
            }

            outer.Exit(a, 3);
            Assert.False(outer.Enter(a, 3));
            Assert.False(outer.Enter(b, 3));
        }
        finally
        {
            outer.End();
        }

        // Once the outermost guard ends, nothing is remembered.
        var later = new EntryCheck("Later.Member", typeof(string));
        try
        {
            Assert.True(later.Enter(shared, 1));
            later.Exit(shared, 1);
        }
        finally
        {
            later.End();
        }
    }
}
