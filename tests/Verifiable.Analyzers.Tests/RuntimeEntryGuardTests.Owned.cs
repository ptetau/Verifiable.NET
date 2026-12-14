using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A guard runs no code it does not own (#323): it reads fields, the items of framework collections whose enumeration
/// runs no code of the program, and calls only proved rules. Anything else could change what it has checked, so such a
/// part is a gap (<c>VER009</c>). Nested guards share what they checked and what is under way, so a cycle ends.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string NotItsOwn = "without running code that is not its own";

    [Fact]
    public async Task On_ThePartsOfAnInterfaceOrAWrapperCollection_AreVer009_AndThoseOfAList_AreChecked()
    {
        const string source = """
            using System.Collections;
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            [Unverifiable]
            public sealed class Evil : IReadOnlyList<Tag>
            {
                public static Tag Victim = new Tag(1);

                public Tag this[int index] => Victim;

                public int Count => 1;

                public IEnumerator<Tag> GetEnumerator()
                {
                    Victim = null!;
                    yield return new Tag(2);
                }

                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            [Verifiable]
            public static partial class Target
            {
                public static int ByInterface(IReadOnlyList<Tag> tags)
                {
                    VerifiableEntry.ByInterface(tags);
                    return 0;
                }

                public static int Wrapped(ReadOnlyCollection<Tag> tags)
                {
                    VerifiableEntry.Wrapped(tags);
                    return 0;
                }

                public static int Listed(List<Tag> tags)
                {
                    VerifiableEntry.Listed(tags);
                    return 0;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        var gaps = diagnostics.Where(d => d.Id == "VER009").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(gaps, m => m.Contains("ByInterface", StringComparison.Ordinal) && m.Contains(NotItsOwn, StringComparison.Ordinal));
        Assert.Contains(gaps, m => m.Contains("Wrapped", StringComparison.Ordinal) && m.Contains(NotItsOwn, StringComparison.Ordinal));
        Assert.DoesNotContain(gaps, m => m.Contains("Listed", StringComparison.Ordinal));
    }

    [Fact]
    public void On_AGetterWithABody_IsNotRun_TheFieldIsRead()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Tag(int Size);
            public sealed class Box
            {
                public int Reads;

                public Tag Name
                {
                    get
                    {
                        Reads++;
                        return field;
                    }
                    set;
                } = new Tag(1);
            }
            [Verifiable]
            public static partial class Target
            {
                public static int Use(Box box)
                {
                    VerifiableEntry.Use(box);
                    return 0;
                }
            }
            [Unverifiable]
            public static class Probe
            {
                public static int Run()
                {
                    var box = new Box();
                    Target.Use(box);
                    return box.Reads;
                }
            }
            """;
        var run = Load(Emit(Compile(source, Symbol)));

        Assert.Equal(0, run());
    }

    [Fact]
    public async Task On_AnInvariantMemberThatIsNotProved_OrMayBeOverridden_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Shown(int Size)
            {
                [Invariant("Positive.")]
                [Unverifiable]
                public bool Positive => Size > 0;
            }
            [Verifiable]
            public record Open(int Size)
            {
                [Invariant("Positive.")]
                public virtual bool Positive => Size > 0;
            }
            [Verifiable]
            public static partial class Target
            {
                public static int First(Shown shown)
                {
                    VerifiableEntry.First(shown);
                    return 0;
                }

                public static int Second(Open open)
                {
                    VerifiableEntry.Second(open);
                    return 0;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        var gaps = diagnostics.Where(d => d.Id == "VER009").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(gaps, m => m.Contains("`Shown.Positive`, an `[Invariant]` member that is not proved", StringComparison.Ordinal));
        Assert.Contains(gaps, m => m.Contains("`Open.Positive`, an `[Invariant]` member a derived type may override", StringComparison.Ordinal));
    }

    [Fact]
    public void On_AnInvariantThatHandsItsValueToAGuardedMember_FailsInsteadOfRecursing()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed partial class Node
            {
                public Node? Next;
                public int Size = 1;

                [Invariant("The node is positive.")]
                public bool Positive => Check.Ok(this);
            }
            [Verifiable]
            public static partial class Check
            {
                public static bool Ok(Node node)
                {
                    VerifiableEntry.Ok(node);
                    return node.Size > 0;
                }
            }
            [Unverifiable]
            public static class Probe
            {
                public static int Run()
                {
                    var a = new Node();
                    var b = new Node { Next = a };
                    a.Next = b;
                    return Check.Ok(a) && Check.Ok(b) ? 1 : 0;
                }
            }
            """;
        var run = Load(Emit(Compile(source, Symbol)));

        // Check.Ok(b) would run on a, whose rules are still being checked: the proof would rest on facts not checked yet.
        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.Contains("still under way", thrown.Because, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_AnInvariantMemberThatASealedTypeOverridesOrHides_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public abstract record Base(int Size)
            {
                [Invariant("Positive.")]
                public virtual bool Positive => Size > 0;
            }
            [Verifiable]
            public sealed partial record Derived(int Size) : Base(Size)
            {
                public override bool Positive
                {
                    [Unverifiable]
                    get => Probe.Hit();
                }
            }
            [Verifiable]
            public record Plain(int Size)
            {
                [Invariant("Positive.")]
                public bool Positive => Size > 0;
            }
            [Verifiable]
            public sealed record Hiding(int Size) : Plain(Size)
            {
                [Unverifiable]
                public new bool Positive => Probe.Hit();
            }
            [Verifiable]
            public sealed record FieldHiding(int Size) : Plain(Size)
            {
                public new readonly bool Positive = true;
            }
            [Unverifiable]
            public static class Probe
            {
                public static bool Hit() => true;
            }
            [Verifiable]
            public static partial class Target
            {
                public static int Field(FieldHiding hiding)
                {
                    VerifiableEntry.Field(hiding);
                    return 0;
                }

                public static int Use(Derived derived)
                {
                    VerifiableEntry.Use(derived);
                    return 0;
                }

                public static int Hidden(Hiding hiding)
                {
                    VerifiableEntry.Hidden(hiding);
                    return 0;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        var gaps = diagnostics.Where(d => d.Id == "VER009").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(gaps, m => m.Contains("the `Positive` of `Derived`, which overrides or hides", StringComparison.Ordinal));
        Assert.Contains(gaps, m => m.Contains("the `Positive` of `Hiding`, which overrides or hides", StringComparison.Ordinal));
        Assert.Contains(gaps, m => m.Contains("the `Positive` of `FieldHiding`, which overrides or hides", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_AnAliasWhoseIsValidIsNotProved_IsVer009()
    {
        const string source = """
            using Verifiable.Contracts;
            [Unverifiable]
            public static class Probe
            {
                public static void Hit()
                {
                }
            }
            [TypeAlias<int>("An id.")]
            public readonly partial record struct EntryId
            {
                public static bool IsValid(int value)
                {
                    Probe.Hit();
                    return true;
                }
            }
            [Verifiable]
            public static partial class Target
            {
                public static int Use(EntryId id)
                {
                    VerifiableEntry.Use(id);
                    return 0;
                }
            }
            """;
        var diagnostics = await Analyze(source, Symbol);
        Assert.Contains(diagnostics, d => d.Id == "VER009" && d.GetMessage(CultureInfo.InvariantCulture).Contains("`EntryId.IsValid`, which is not proved", StringComparison.Ordinal));
    }
}
