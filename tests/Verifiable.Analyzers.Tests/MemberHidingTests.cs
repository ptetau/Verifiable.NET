using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #249: a member was looked up, or stored, by its name on the receiver's type, while C# binds it statically to the
/// member the compiler chose. A derived type that hides a member with <c>new</c> (or overrides an auto-property, or
/// declares a private field of the same name) then made false claims provable. Each member access is now resolved from
/// the bound symbol, and each stored member has a slot of its own. Every claim refuted here is false at run time (the
/// corpus entries <c>Soundness/Corpus/types/hidden-member-*.cs</c> run the same programs on the CLR).
/// </summary>
public class MemberHidingTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Msg(Diagnostic d) => d.GetMessage();

    private static string Show(Diagnostic[] diags) =>
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id}: {Msg(d)}"));

    private static void AssertProved(Diagnostic[] diags) =>
        Assert.False(
            diags.Any(d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "VER106"),
            Show(diags));

    /// <summary>The method's claim is refuted (VER102), and nothing went wrong on the way (a crash, a sort error).</summary>
    private static void AssertRefuted(Diagnostic[] diags, string method)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(diags.Any(d => d.Id == "VER102" && Msg(d).Contains(method, StringComparison.Ordinal)), Show(diags));
    }

    private static void AssertRefused(Diagnostic[] diags, string method, string reason)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error &&
                           Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));
    }

    // ----- The three programs of the issue ----------------------------------------------------------------------------

    [Fact]
    public async Task B_ANonVirtualBaseMethodReadsItsOwnProperty_NotTheHidingOne()
    {
        // NonVirt reads VMid.Q (= X = 1) on a VLeaf whose Q hides it; at run time NonVirtDirect returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record VBase(int X) { public virtual int Get() => 0; }
            [Verifiable] public record VMid(int X) : VBase(X) { public int Q => X; public int NonVirt() => Q; public override int Get() => Q; }
            [Verifiable] public sealed record VLeaf(int X) : VMid(X) { public new int Q => 100; }
            [Verifiable] public static class P
            {
                public static bool NonVirtDirect() { Spec.Ensures<bool>(r => r, "t"); var l = new VLeaf(1); return l.NonVirt() == 100; }
            }
            """);
        AssertRefuted(diags, "NonVirtDirect");
    }

    [Fact]
    public async Task C_GenericCodeReadsTheConstraintsMember_NotTheTypeArgumentsHidingOne()
    {
        // `x.Area` binds Shape.Area (= Size = 1); at run time Gen returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record Shape(int Size) { public int Area => Size; }
            [Verifiable] public sealed record Square(int Size) : Shape(Size) { public new int Area => 0; }
            [Verifiable] public static class P
            {
                private static int AreaOf<TT>(TT x) where TT : Shape => x.Area;
                internal static bool Gen() { Spec.Ensures<bool>(r => r, "t"); return AreaOf(new Square(1)) == 0; }
            }
            """);
        AssertRefuted(diags, "Gen");
    }

    [Fact]
    public async Task D_AnInitializerStoresTheHidingProperty_AndTheHiddenOneKeepsItsDefault()
    {
        // `new HD { Size = 5 }` sets HD.Size; HB.Size stays 0, so Pre returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record HB { public int Size { get; init; } public int BaseSize() => Size; }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } }
            [Verifiable] public static class P
            {
                public static bool Pre() { Spec.Ensures<bool>(r => r, "t"); var d = new HD { Size = 5 }; return d.BaseSize() == 5; }
            }
            """);
        AssertRefuted(diags, "Pre");
    }

    // ----- More of the same family -------------------------------------------------------------------------------------

    [Fact]
    public async Task HidingAcrossThreeLevels_IsReadFromTheBoundMember()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record A(int X) { public int Q => 1; public int AQ() => Q; }
            [Verifiable] public record B(int X) : A(X) { public new int Q => 2; public int BQ() => Q; }
            [Verifiable] public sealed record C(int X) : B(X) { public new int Q => 3; }
            [Verifiable] public record SA { public int Size { get; init; } public int ASize() => Size; }
            [Verifiable] public record SB : SA { public new int Size { get; init; } public int BSize() => Size; }
            [Verifiable] public sealed record SC : SB { }
            [Verifiable] public static class P
            {
                public static bool AQ() { Spec.Ensures<bool>(r => r, "t"); return new C(0).AQ() == 3; }
                public static bool BQ() { Spec.Ensures<bool>(r => r, "t"); return new C(0).BQ() == 3; }
                public static bool ASize() { Spec.Ensures<bool>(r => r, "t"); return new SC { Size = 5 }.ASize() == 5; }
                public static bool BSize() { Spec.Ensures<bool>(r => r, "t"); return new SC { Size = 5 }.BSize() == 5 && new C(0).BQ() == 2; }
            }
            """);
        AssertRefuted(diags, "AQ");
        AssertRefuted(diags, "BQ");
        AssertRefuted(diags, "ASize");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("P.BSize", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BaseAccess_ReadsTheBaseTypesMember()
    {
        // An overridden auto-property has two backing fields; `base.X` reads the base's, which the derived init never sets.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record OB { public virtual int X { get; init; } }
            [Verifiable] public sealed record OD : OB { public override int X { get; init; } public int BaseX() => base.X; }
            [Verifiable] public record NB { public int X { get; init; } }
            [Verifiable] public sealed record ND : NB { public new int X { get; init; } public int BaseX() => base.X; }
            [Verifiable] public static class P
            {
                public static bool OBase() { Spec.Ensures<bool>(r => r, "t"); return new OD { X = 5 }.BaseX() == 5; }
                public static bool NBase() { Spec.Ensures<bool>(r => r, "t"); return new ND { X = 5 }.BaseX() == 5; }
                public static bool OWith() { Spec.Ensures<bool>(r => r, "t"); return (new OD { X = 5 } with { X = 6 }).BaseX() == 6; }
            }
            """);
        AssertRefuted(diags, "OBase");
        AssertRefuted(diags, "NBase");
        AssertRefuted(diags, "OWith");
    }

    [Fact]
    public async Task WithOnAHiddenInitProperty_SetsTheHidingOne()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record HB { public int Size { get; init; } public int BaseSize() => Size; }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } }
            [Verifiable] public static class P
            {
                public static bool With() { Spec.Ensures<bool>(r => r, "t"); var d = new HD() with { Size = 5 }; return d.BaseSize() == 5; }
            }
            """);
        AssertRefuted(diags, "With");
    }

    [Fact]
    public async Task InterfaceReimplementation_BaseMethodReadsTheBasesMember()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            public interface IV { int V { get; } }
            [Verifiable] public record VB(int X) : IV { public int V => 1; public int ReadV() => V; }
            [Verifiable] public sealed record VD(int X) : VB(X), IV { public new int V => 2; }
            [Verifiable] public static class P
            {
                private static int Get<T>(T x) where T : IV => x.V;
                public static bool ReadV() { Spec.Ensures<bool>(r => r, "t"); return new VD(0).ReadV() == 2; }
                public static bool ViaInterface() { Spec.Ensures<bool>(r => r, "t"); return Get(new VD(0)) == 2 && new VD(0).ReadV() == 1; }
            }
            """);
        AssertRefuted(diags, "ReadV");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("ViaInterface", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PropertyPatternInABaseMethod_TestsTheBasesMember()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record HB { public int Size { get; init; } public bool BaseIs5() => this is { Size: 5 }; }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } }
            [Verifiable] public static class P
            {
                public static bool Pat() { Spec.Ensures<bool>(r => r, "t"); return new HD { Size = 5 }.BaseIs5(); }
                public static bool PatOk() { Spec.Ensures<bool>(r => r, "t"); var d = new HD { Size = 5 }; return d is { Size: 5 }; }
            }
            """);
        AssertRefuted(diags, "Pat");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("PatOk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EqualityComparesTheHiddenField_Too()
    {
        // The compiler's Equals compares both backing fields; the constructor sets them to different values.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record HB { public int Size { get; init; } }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } public HD(int b, int d) { base.Size = b; Size = d; } }
            [Verifiable] public static class P
            {
                public static bool Eq() { Spec.Ensures<bool>(r => r, "t"); return new HD(1, 5) == new HD(2, 5); }
                public static bool Ne() { Spec.Ensures<bool>(r => r, "t"); return new HD(1, 5) != new HD(2, 5) && new HD(1, 5) == new HD(1, 5); }
            }
            """);
        AssertRefuted(diags, "Eq");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("P.Ne", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABaseInvariant_IsAboutTheBasesMember()
    {
        // Uses was proved from HB's invariant read as HD.Size; a HD built elsewhere with Size = -1 meets HB's invariant.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record HB { public int Size { get; init; } [Invariant("pos")] public bool Pos => Size >= 0; }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } }
            [Verifiable] public static class P
            {
                public static bool Uses(HD d) { Spec.Requires(d is not null, "d"); Spec.Ensures<bool>(r => r, "t"); return d.Size >= 0; }
            }
            """);
        AssertRefuted(diags, "Uses");
    }

    [Fact]
    public async Task PrivateFieldsOfOneName_AreTwoFields()
    {
        // No `new` is needed: the base's private field is not visible. The constructor sets PD._n only.
        var diags = await Run("""
            using Verifiable.Contracts;
            #pragma warning disable CS0649
            [Verifiable] public record PB { private readonly int _n; public int BaseN() => _n; }
            [Verifiable] public sealed record PD : PB { private readonly int _n; public PD(int n) { _n = n; } public int DerivedN() => _n; }
            [Verifiable] public static class P
            {
                public static bool Base() { Spec.Ensures<bool>(r => r, "t"); return new PD(5).BaseN() == 5; }
                public static bool Derived() { Spec.Ensures<bool>(r => r, "t"); return new PD(5).DerivedN() == 5 && new PD(5).BaseN() == 0; }
            }
            """);
        AssertRefuted(diags, "Base");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("P.Derived", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APositionalParameter_SetsOnlyThePropertyOfItsExactName()
    {
        // Constructor arguments were matched to fields ignoring case, so the field `size` got the argument too.
        var diags = await Run("""
            using Verifiable.Contracts;
            #pragma warning disable CS0649
            [Verifiable] public sealed record R(int Size) { private readonly int size; public int Lower() => size; }
            [Verifiable] public static class P
            {
                public static bool Case() { Spec.Ensures<bool>(r => r, "t"); return new R(5).Lower() == 5; }
            }
            """);
        AssertRefuted(diags, "Case");
    }

    [Fact]
    public async Task AGetterOnlyOverride_IsReadAndTheBaseSetterStores()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record GB { public virtual int X { get; init; } }
            [Verifiable] public sealed record GD : GB { public override int X => 7; }
            [Verifiable] public static class P
            {
                public static bool Wrong() { Spec.Ensures<bool>(r => r, "t"); return new GD { X = 5 }.X == 5; }
                public static bool Right() { Spec.Ensures<bool>(r => r, "t"); return new GD { X = 5 }.X == 7; }
            }
            """);
        AssertRefuted(diags, "Wrong");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("P.Right", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deconstructing_ReadsTheHidingStoredMember()
    {
        // The compiler's Deconstruct reads QD.Size, the hiding property (#251 review: found by symbol, no longer refused as
        // a shared name). `new QD(5, 1)` deconstructs to (5, 1), so First's claim is false and Second's is true.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record QB(int Size, int Y);
            [Verifiable] public sealed record QD(int Size, int Y) : QB(0, Y) { public new int Size { get; init; } = Size; }
            [Verifiable] public static class P
            {
                public static int First(QD d)
                {
                    Spec.Requires(d is not null, "d");
                    Spec.Ensures<int>(r => r == 0, "t");
                    var (s, _) = d;
                    return s;
                }

                public static int Second(QD d)
                {
                    Spec.Requires(d is not null, "d");
                    Spec.Ensures<int>(r => r == d.Size, "t");
                    var (s, _) = d;
                    return s;
                }
            }
            """);
        AssertRefuted(diags, "First");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("P.Second", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeconstructingAComputedHidingMember_IsRefused()
    {
        // #251 review (already on main): the compiler's Deconstruct reads D.X, a computed property (9) that hides the
        // stored B.X (5). The pattern and the deconstruction read the slot named X; at run time both return False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record B(int X, int Y) { public int BX() => X; }
            [Verifiable] public sealed record D(int X, int Y) : B(X, Y) { public new int X => 9; }
            [Verifiable] public static class T
            {
                public static bool Pat(D d) { Spec.Requires(d != null, "nn"); Spec.Ensures<bool>(r => r, "t"); return d is D(var a, _) && a == d.BX(); }
                public static bool Dec(D d) { Spec.Requires(d != null, "nn"); Spec.Ensures<bool>(r => r, "t"); var (a, b) = d; return a == d.BX(); }
            }
            """);
        AssertRefused(diags, "Pat", "not a stored field");
        AssertRefused(diags, "Dec", "not a stored field");
    }

    [Fact]
    public async Task DeconstructReadsAPrivateMemberOfTheEnclosingType_IsRefused()
    {
        // #251 re-review (already on main): D is nested in B, so B's private X is accessible to D's positional X, which the
        // compiler binds to it (9). The model skipped private inherited members and read A.X; at run time Pat(new B.D(5))
        // returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record A { public int X { get; init; } public int AX() => X; }
            [Verifiable] public record B : A
            {
                private new int X => 9;
                [Verifiable] public sealed record D(int X) : B;
            }
            [Verifiable] public static class T
            {
                public static bool Pat(B.D d) { Spec.Requires(d != null, "nn"); Spec.Ensures<bool>(r => r, "t"); return d is B.D(var a) && a == d.AX(); }
            }
            """);
        AssertRefused(diags, "Pat", "not a stored field");
    }

    [Fact]
    public async Task DeconstructPassingOverAnInternalMemberOfAnotherAssembly_ReadsTheVisibleOne()
    {
        // The cross-assembly mirror: B.X is internal to the library, so neither the compiler nor the model sees it here
        // (a referenced assembly's internal members are not imported), and D's X is A.X. At run time Pat returns True.
        var library = AnalyzerTestHarness.CompileLibraryReference("""
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable] public record A { public int X { get; init; } public int AX() => X; }
            [Verifiable] public record B : A { internal new int X => 9; }
            """, "HidingLib");
        var diags = (await AnalyzerTestHarness.AnalyzeWithReferencesAsync("""
            using Verifiable.Contracts;
            using Lib;
            [Verifiable] public sealed record D(int X) : B;
            [Verifiable] public static class T
            {
                public static bool Pat(D d) { Spec.Requires(d != null, "nn"); Spec.Ensures<bool>(r => r, "t"); return d is D(var a) && a == d.AX(); }
            }
            """, [library], null, null, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();
        AssertProved(diags);
    }

    [Fact]
    public async Task BaseAssignmentInAConstructor_StoresTheBasesField()
    {
        // #251 review: `base.X = v` calls B's init without dispatch, so it sets B's backing field and D's override keeps 0.
        // At run time Derived and Base both return False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record B { public virtual int X { get; init; } }
            [Verifiable] public sealed record D : B
            {
                public override int X { get; init; }
                public D(int v) { base.X = v; }
                public int BaseX() => base.X;
            }
            [Verifiable] public static class T
            {
                public static bool Derived() { Spec.Ensures<bool>(r => r, "t"); return new D(5).X == 5; }
                public static bool Base() { Spec.Ensures<bool>(r => r, "t"); return new D(5).BaseX() == 0; }
                public static bool Right() { Spec.Ensures<bool>(r => r, "t"); var d = new D(5); return d.X == 0 && d.BaseX() == 5; }
            }
            """);
        AssertRefuted(diags, "Derived");
        AssertRefuted(diags, "Base");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("T.Right", StringComparison.Ordinal));
    }

    // ----- Controls: what C# does is still proved ----------------------------------------------------------------------

    [Fact]
    public async Task OrdinaryInheritanceAndVirtualOverrides_AreStillProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record Shape(int Size) { public int Area => Size; public virtual int Sides() => 0; }
            [Verifiable] public record Mid(int Size, int Extra) : Shape(Size) { public int More => Extra; }
            [Verifiable] public sealed record Leaf(int Size, int Extra) : Mid(Size, Extra) { public override int Sides() => 4; }
            [Verifiable] public record VB { public virtual int X { get; init; } public int ViaBase() => X; }
            [Verifiable] public sealed record VD : VB { public override int X { get; init; } }
            [Verifiable] public static class P
            {
                public static int Inherited(Leaf l)
                {
                    Spec.Requires(l is not null && l.Size >= 0 && l.Size <= 100 && l.Extra >= 0 && l.Extra <= 100, "small");
                    Spec.Ensures<int>(r => r == l.Size + l.Extra + 4, "an inherited computed property reads the base's field");
                    return l.Area + l.More + l.Sides();
                }

                public static bool Override()
                {
                    Spec.Ensures<bool>(r => r, "the override's init and get run");
                    var d = new VD { X = 5 };
                    return d.X == 5 && d.ViaBase() == 5 && (d with { X = 6 }).X == 6;
                }
            }
            """);
        // Since #250 VB.ViaBase itself is refused: it reads the virtual X on `this` of an unsealed type, where a subclass
        // elsewhere may override X with code nobody checked. Run on a VD, as P.Override does, it reads VD's X, which is
        // proved.
        var viaBase = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("VER101", viaBase.Id);
        Assert.Contains("VB.ViaBase", Msg(viaBase), StringComparison.Ordinal);
        Assert.Contains("Virtual property read of 'VB.X'", Msg(viaBase), StringComparison.Ordinal);
        AssertProved(diags.Where(d => !ReferenceEquals(d, viaBase)).ToArray());
    }

    [Fact]
    public async Task WhatCSharpDoesWithHiddenMembers_IsProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record Shape(int Size) { public int Area => Size; }
            [Verifiable] public sealed record Square(int Size) : Shape(Size) { public new int Area => 0; }
            [Verifiable] public record HB { public int Size { get; init; } public int BaseSize() => Size; }
            [Verifiable] public sealed record HD : HB { public new int Size { get; init; } public bool Differ() => base.Size != Size; }
            [Verifiable] public static class P
            {
                private static int AreaOf<TT>(TT x) where TT : Shape => x.Area;

                public static bool Generic() { Spec.Ensures<bool>(r => r, "t"); return AreaOf(new Square(3)) == 3 && new Square(3).Area == 0; }

                public static bool Stored()
                {
                    Spec.Ensures<bool>(r => r, "t");
                    var d = new HD { Size = 5 };
                    var e = d with { Size = 6 };
                    return d.Size == 5 && d.BaseSize() == 0 && d.Differ() && e.Size == 6 && e.BaseSize() == 0;
                }
            }
            """);
        AssertProved(diags);
    }
}
