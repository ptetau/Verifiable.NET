using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #363 (S1): <see cref="TrustClassifier"/> against the matrix of symbol kinds, and against the predicates it will replace.
/// No caller uses it yet. Each row names the class it expects and pins what the old predicates say today, as four letters:
/// <c>IsProved</c>, <c>IsTrustedPureMethod</c> (<c>IsTrustedPropertyGetter</c> for a property), <c>CfgSsaLowerer.IsCheckedHere</c>,
/// the generator's <c>IsVerifiedScope</c> (T true, F false). A row that carries a <c>Differs</c> note is one where the old
/// predicates disagree with each other: the classifier follows the scope and <c>IsTrustedPureMethod</c>, and the note says why.
/// </summary>
public class TrustClassifierTests
{
    private const string AppSource = """
        using System;
        using Verifiable.Contracts;
        namespace N;

        public class Bare { public int Plain() => 1; public int Auto { get; } }
        [Verifiable] public class Proved
        {
            public int Plain() => 1;
            [Unverifiable] public int Off() => 1;
            [Effects] public int Fx() => 1;
            [PureAxiom] public int Ax() => 1;
            public static extern int Ext();
            public int Auto { get; }
            public int Mixed { [Unverifiable] get => 1; }
            public int Computed => 1;
            [Unverifiable] public int OffAuto { get; }
            public int OffAccessor { [Unverifiable] get; }
            public virtual int Virt() => 1;
        }
        [VerifiableCandidate] public class Cand { public int Plain() => 1; }
        [Verifiable] public abstract class Abs { public abstract int Run(); }
        [Verifiable] public partial class Part
        {
            public partial int Impl();
            public partial int Impl() => 1;
            public partial int Lone();
        }
        [Verifiable] public partial class PartP
        {
            public partial int Pp { get; }
            public partial int Pp { get => 1; }
        }
        public partial class PartU
        {
            public partial int Pu { get; }
            public partial int Pu { get => 1; }
        }
        [Unverifiable] public class Derived : Proved { public override int Virt() => 2; public new int Plain() => 2; }
        [Verifiable] public class Proved2 : Proved { public override int Virt() => 3; }
        [Verifiable] public interface IProvedRun { int Go(); }
        [Unverifiable] public class Base { public int Go() => 1; }
        [Verifiable] public class Inherits : Base, IProvedRun { }
        [Verifiable] public class Declares : IProvedRun { public int Go() => 2; }
        [Verifiable] public interface IAllProved { int Go(); }
        [Verifiable] public class OnlyProved : IAllProved { public int Go() => 3; }
        [Verifiable] public interface IDim { int Go() => 1; }
        [Unverifiable] public interface IDim2 : IDim { int IDim.Go() => 2; }
        [Verifiable] public interface IRunV { int Go(); }
        [Verifiable] public class RunV1 : IRunV { public int Go() => 1; }
        [Unverifiable] public class RunV2 : IRunV { public int Go() => 2; }
        public interface IRun { int Go(); }
        [Verifiable] public class RunA : IRun { public int Go() => 1; }
        [Unverifiable] public class RunB : IRun { public int Go() => 2; }
        [TypeAlias<int>("positive")]
        public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }
        """;

    private const string LibSource = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public static class Lib { public static int F() => 1; [Unverifiable] public static int G() => 1; }
        public static class Bare { public static int H() => 1; }
        """;

    private static readonly Lazy<Fixture> Shared = new(() => new Fixture());

    private sealed class Fixture
    {
        public Compilation Checked { get; }
        public Compilation Withheld { get; }

        public Fixture()
        {
            Checked = Build(AnalyzerTestHarness.CompileLibraryReference(LibSource, assemblyName: "LibChecked"));
            Withheld = Build(AnalyzerTestHarness.CompileLibraryReference(
                LibSource, "LibChecked", buildProperties: new Dictionary<string, string>(StringComparer.Ordinal), generators: null));
        }

        private static Compilation Build(MetadataReference library) =>
            AnalyzerTestHarness.LibraryCompilation(AppSource, "App", buildProperties: null, generators: null, extraReferences: [library]);
    }

    private static TrustContext Context(Compilation compilation) => TrustContext.ForBuild(
        compilation.Assembly,
        static (assembly, id) => CheckedCodeRules.RecordedIds(assembly, CheckedCodeRules.CheckedKind).Contains(id),
        static method => VerifiableSymbolHelpers.IsGeneratedConstrainedMember(method),
        static method => VerifiableSymbolHelpers.IsUnprovedTemplateMember(method));

    private static INamedTypeSymbol Type(Compilation compilation, string name) => compilation.GetTypeByMetadataName(name)!;

    private static ISymbol Member(Compilation compilation, string type, string name, int index = 0) =>
        Type(compilation, type).GetMembers(name).ElementAt(index);

    private static ISymbol FrameworkMember(Compilation compilation, string type, string name, int parameters) =>
        Type(compilation, type).GetMembers(name).OfType<IMethodSymbol>().First(m => m.Parameters.Length == parameters &&
            (parameters == 0 || m.Parameters[0].Type.SpecialType == SpecialType.System_Int32));

    private sealed record Row(string Name, Func<Compilation, ISymbol> Pick, TrustClass Expected, string Old, string? Differs = null);

    private static readonly Row[] Matrix =
    [
        new("[Verifiable] member", c => Member(c, "N.Proved", "Plain"), TrustClass.ProvedHere, "TTTT"),
        new("[Unverifiable] member of a [Verifiable] type", c => Member(c, "N.Proved", "Off"), TrustClass.Unproved, "FFFF"),
        new("[Effects] member", c => Member(c, "N.Proved", "Fx"), TrustClass.Unproved, "FFFF"),
        new("member of an unmarked type", c => Member(c, "N.Bare", "Plain"), TrustClass.Unproved, "FFFF"),
        new("member of a [VerifiableCandidate] type", c => Member(c, "N.Cand", "Plain"), TrustClass.Unproved, "FFFF"),
        new("[PureAxiom] member", c => Member(c, "N.Proved", "Ax"), TrustClass.Axiom, "TTTT",
            "a [PureAxiom] member of a [Verifiable] type is in scope, so IsCheckedHere and the generator count it checked; the classifier says assumed"),
        new("extern member of a [Verifiable] type", c => Member(c, "N.Proved", "Ext"), TrustClass.NoBody, "TFTT",
            "IsCheckedHere and the generator's scope look at the attribute only, not at the body"),
        new("override in an [Unverifiable] type", c => Member(c, "N.Derived", "Virt"), TrustClass.Unproved, "FFFF"),
        new("override in a [Verifiable] type", c => Member(c, "N.Proved2", "Virt"), TrustClass.ProvedHere, "TTTT"),
        new("the base member an override replaces", c => Member(c, "N.Proved", "Virt"), TrustClass.ProvedHere, "TTTT"),
        new("`new` member hiding a base member", c => Member(c, "N.Derived", "Plain"), TrustClass.Unproved, "FFFF"),
        new("partial method definition", c => Member(c, "N.Part", "Impl"), TrustClass.ProvedHere, "TTTT"),
        new("partial method implementation", c => ((IMethodSymbol)Member(c, "N.Part", "Impl")).PartialImplementationPart!, TrustClass.ProvedHere, "TTTT"),
        new("partial method definition with no implementation", c => Member(c, "N.Part", "Lone"), TrustClass.NoBody, "TTTT",
            "IsCheckedByThisBuild (the generator) refuses it; IsProved and IsTrustedPureMethod accept it (tier-2 slice S10)"),
        new("partial property in a [Verifiable] type", c => Member(c, "N.PartP", "Pp"), TrustClass.ProvedHere, "TTTT",
            "no PartialImplementationPart for properties in this Roslyn: Resolve takes the getter of the symbol it is given, as the old predicates do"),
        new("partial property in an unmarked type", c => Member(c, "N.PartU", "Pu"), TrustClass.Unproved, "FFFF"),
        new("abstract member of a [Verifiable] type", c => Member(c, "N.Abs", "Run"), TrustClass.NoBody, "TTFT",
            "IsCheckedHere rejects abstract; IsTrustedPureMethod accepts it (tier-2 slice S10)"),
        new("property with a proved getter", c => Member(c, "N.Proved", "Computed"), TrustClass.ProvedHere, "TTTT"),
        new("getter of that property", c => ((IPropertySymbol)Member(c, "N.Proved", "Computed")).GetMethod!, TrustClass.ProvedHere, "TTTT"),
        new("property whose getter is [Unverifiable]", c => Member(c, "N.Proved", "Mixed"), TrustClass.Unproved, "TFFT",
            "IsProved(property) and the generator's scope do not see the accessor's [Unverifiable]; the classifier resolves to the getter (as IsTrustedPropertyGetter does)"),
        new("[Unverifiable] getter itself", c => ((IPropertySymbol)Member(c, "N.Proved", "Mixed")).GetMethod!, TrustClass.Unproved, "FFFF"),
        new("auto-property of a [Verifiable] type", c => Member(c, "N.Proved", "Auto"), TrustClass.ProvedHere, "TTTT"),
        new("[Unverifiable] auto-property of a [Verifiable] type", c => Member(c, "N.Proved", "OffAuto"), TrustClass.ProvedHere, "FTTF",
            "a getter the compiler wrote runs no code, so the attribute on the property changes nothing for IsTrustedPropertyGetter and IsCheckedHere"),
        new("[Unverifiable] accessor of an auto-property", c => Member(c, "N.Proved", "OffAccessor"), TrustClass.Unproved, "TTTT",
            "an accessor's own [Unverifiable] is not seen by IsProved(property), and a getter the compiler wrote passes IsTrustedPropertyGetter and IsCheckedHere whatever it carries; the classifier honours the attribute"),
        new("auto-property of an unmarked type", c => Member(c, "N.Bare", "Auto"), TrustClass.CompilerWritten, "FTTF",
            "a getter the compiler wrote runs no code: IsTrustedPropertyGetter and IsCheckedHere accept it out of scope; IsProved and the generator's scope do not"),
        new("getter of an unmarked type's auto-property", c => ((IPropertySymbol)Member(c, "N.Bare", "Auto")).GetMethod!, TrustClass.CompilerWritten, "FFTF",
            "IsTrustedPureMethod(getter) says no; only IsTrustedPropertyGetter, which asks the property, says yes"),
        new("interface member", c => Member(c, "N.IRun", "Go"), TrustClass.Unproved, "FFFF"),
    ];

    private static bool Letter(char c) => c == 'T';

    /// <summary>What the old predicates say about <paramref name="symbol"/>, as the four letters of <see cref="Row"/>.</summary>
    private static string OldPredicates(ISymbol symbol)
    {
        var method = symbol as IMethodSymbol ?? (symbol as IPropertySymbol)?.GetMethod;
        var trusted = symbol is IPropertySymbol property
            ? VerifiableSymbolHelpers.IsTrustedPropertyGetter(property)
            : VerifiableSymbolHelpers.IsTrustedPureMethod((IMethodSymbol)symbol);
        var checkedHere = (bool)typeof(CfgSsaLowerer).GetMethod("IsCheckedHere", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [method])!;
        var generator = (bool)typeof(Verifiable.Generators.ContractMetadataGenerator)
            .GetMethod("IsVerifiedScope", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [symbol])!;
        return string.Concat(Flag(VerifiableSymbolHelpers.IsProved(symbol)), Flag(trusted), Flag(checkedHere), Flag(generator));
    }

    private static char Flag(bool value) => value ? 'T' : 'F';

    [Fact]
    public void EachMatrixSymbol_HasItsClass_AndTheOldPredicatesSayWhatTheRowPins()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var failures = new List<string>();
        foreach (var row in Matrix)
        {
            var symbol = row.Pick(compilation);
            var actual = TrustClassifier.Classify(symbol, context);
            var old = OldPredicates(symbol);
            if (actual != row.Expected || !string.Equals(old, row.Old, StringComparison.Ordinal))
            {
                failures.Add($"{row.Name}: class {actual} (expected {row.Expected}), old predicates {old} (pinned {row.Old})");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// The oracle, against the live predicates (not the pinned letters): where a row names no difference, the classifier is
    /// <see cref="TrustClass.ProvedHere"/> exactly when <c>IsProved</c> holds, and trusted exactly when
    /// <c>IsTrustedPureMethod</c> (<c>IsTrustedPropertyGetter</c> for a property) holds.
    /// </summary>
    [Fact]
    public void WhereTheOldPredicatesAgree_TheClassifierAgreesWithThem()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        foreach (var row in Matrix.Where(r => r.Differs is null))
        {
            var symbol = row.Pick(compilation);
            var actual = TrustClassifier.Classify(symbol, context);
            var old = OldPredicates(symbol);
            Assert.True(
                Letter(old[1]) == (actual is not (TrustClass.Unproved or TrustClass.UnlistedDotNet or TrustClass.NoBody or TrustClass.Unrecorded)) && Letter(old[0]) == (actual == TrustClass.ProvedHere),
                $"{row.Name}: {actual} against {old}");
        }
    }

    [Fact]
    public void ATemplateMember_OfAConstrainedStruct_IsModelled_AndUserCodeInIt_IsNot()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var pos = Type(compilation, "N.Pos");
        var template = pos.GetMembers().OfType<IMethodSymbol>().Where(m => VerifiableSymbolHelpers.IsGeneratedConstrainedMember(m)).ToList();
        Assert.NotEmpty(template);
        Assert.All(template, m => Assert.True(
            TrustClassifier.Classify(m, context) is TrustClass.ModelledFramework or TrustClass.Axiom,
            m.ToDisplayString()));
        var isValid = (IMethodSymbol)pos.GetMembers("IsValid").Single();
        // The project's own IsValid: the generator marks the struct's part [Verifiable], so it is proved code, not template.
        Assert.Equal(TrustClass.ProvedHere, TrustClassifier.Classify(isValid, context));
        Assert.True(VerifiableSymbolHelpers.IsTrustedPureMethod(isValid));
    }

    [Fact]
    public void AMetadataMember_IsProvedElsewhere_OnlyWhenItsAssemblyRecordsItInACheckedBuild()
    {
        var recorded = Context(Shared.Value.Checked);
        var withheld = Context(Shared.Value.Withheld);
        var f = Member(Shared.Value.Checked, "L.Lib", "F");
        var g = Member(Shared.Value.Checked, "L.Lib", "G");
        var h = Member(Shared.Value.Checked, "L.Bare", "H");
        Assert.Equal(TrustClass.ProvedElsewhere, TrustClassifier.Classify(f, recorded));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.Classify(g, recorded));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.Classify(h, recorded));
        Assert.Equal(TrustClass.Unrecorded, TrustClassifier.Classify(Member(Shared.Value.Withheld, "L.Lib", "F"), withheld));
    }

    [Fact]
    public void AFrameworkMember_IsModelled_OnlyWhenTheManifestListsIt()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var abs = FrameworkMember(compilation, "System.Math", "Abs", 1);
        var collect = FrameworkMember(compilation, "System.GC", "Collect", 0);
        Assert.True(Analyzers.Bcl.BclTrust.IsListed(abs, Analyzers.Bcl.BclUse.Code));
        Assert.Equal(TrustClass.ModelledFramework, TrustClassifier.Classify(abs, context));
        Assert.Equal(TrustClass.UnlistedDotNet, TrustClassifier.Classify(collect, context));
        // #391: the generator's IsCheckedOrTrusted asks the same classifier, so it no longer trusts an unlisted .NET member.
        var generator = typeof(Verifiable.Generators.ContractMetadataGenerator);
        var checkContext = Activator.CreateInstance(generator.GetNestedType("CheckContext", BindingFlags.NonPublic)!, compilation.Assembly, null)!;
        Assert.False((bool)generator.GetMethod("IsCheckedOrTrusted", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [collect, checkContext])!);
        Assert.False(VerifiableSymbolHelpers.IsTrustedPureMethod((IMethodSymbol)collect));
    }

    [Fact]
    public void AnOpenCall_IsAsWeakAsTheWeakestOverride_AndAnExactOneIsTheMemberItself()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var virt = (IMethodSymbol)Member(compilation, "N.Proved", "Virt");
        var go = (IMethodSymbol)Member(compilation, "N.IRunV", "Go");
        Assert.Equal(TrustClass.NoBody, TrustClassifier.Classify(go, context));
        Assert.Equal(TrustClass.ProvedHere, TrustClassifier.ClassifyDispatch(virt, exactReceiver: true, context));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.ClassifyDispatch(virt, exactReceiver: false, context));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.ClassifyDispatch(go, exactReceiver: false, context));
        Assert.Equal(TrustClass.ProvedHere, TrustClassifier.ClassifyDispatch(
            (IMethodSymbol)Member(compilation, "N.Proved", "Plain"), exactReceiver: false, context));
    }

    /// <summary>A proved default interface method that a derived interface overrides in unproved code.</summary>
    [Fact]
    public void ADefaultInterfaceMethod_IsAsWeakAsAnOverrideInADerivedInterface()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var go = (IMethodSymbol)Member(compilation, "N.IDim", "Go");
        Assert.Equal(TrustClass.ProvedHere, TrustClassifier.ClassifyDispatch(go, exactReceiver: true, context));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.ClassifyDispatch(go, exactReceiver: false, context));
    }

    /// <summary>A proved interface member, one unproved implementation: <c>Inherits</c> runs <c>Base.Go</c>, which it does not declare.</summary>
    [Fact]
    public void AnInterfaceCall_IsAsWeakAsAnImplementationItsTypeInherits()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var go = (IMethodSymbol)Member(compilation, "N.IProvedRun", "Go");
        Assert.Equal(TrustClass.NoBody, TrustClassifier.Classify(go, context));
        Assert.Equal(TrustClass.NoBody, TrustClassifier.ClassifyDispatch(go, exactReceiver: true, context));
        Assert.Equal(TrustClass.Unproved, TrustClassifier.ClassifyDispatch(go, exactReceiver: false, context));
        Assert.Equal(TrustClass.ProvedHere, TrustClassifier.ClassifyDispatch(
            (IMethodSymbol)Member(compilation, "N.IAllProved", "Go"), exactReceiver: false, context));
    }

    /// <summary>One row for each <see cref="TrustClass"/>: a class that is added with no symbol of that kind fails here.</summary>
    [Fact]
    public void EveryTrustClass_HasASymbolOfThatKind()
    {
        var compilation = Shared.Value.Checked;
        var context = Context(compilation);
        var rows = new Dictionary<TrustClass, ISymbol>
        {
            [TrustClass.ProvedHere] = Member(compilation, "N.Proved", "Plain"),
            [TrustClass.CompilerWritten] = Member(compilation, "N.Bare", "Auto"),
            [TrustClass.ProvedElsewhere] = Member(compilation, "L.Lib", "F"),
            [TrustClass.Axiom] = Member(compilation, "N.Proved", "Ax"),
            [TrustClass.ModelledFramework] = FrameworkMember(compilation, "System.Math", "Abs", 1),
            [TrustClass.UnlistedDotNet] = FrameworkMember(compilation, "System.GC", "Collect", 0),
            [TrustClass.NoBody] = Member(compilation, "N.Abs", "Run"),
            [TrustClass.Unrecorded] = Member(Shared.Value.Withheld, "L.Lib", "F"),
            [TrustClass.Unproved] = Member(compilation, "N.Bare", "Plain"),
        };
        Assert.Equal(Enum.GetValues<TrustClass>().Order(), rows.Keys.Order());
        foreach (var (expected, symbol) in rows)
        {
            var asked = expected == TrustClass.Unrecorded ? Context(Shared.Value.Withheld) : context;
            Assert.Equal(expected, asked.Classify(symbol));
        }
    }

    [Fact]
    public void Resolve_FollowsAPropertyToItsGetter_AndAPartialDefinitionToItsImplementation()
    {
        var compilation = Shared.Value.Checked;
        var computed = (IPropertySymbol)Member(compilation, "N.Proved", "Computed");
        Assert.True(SymbolEqualityComparer.Default.Equals(computed.GetMethod, TrustClassifier.Resolve(computed)));
        var definition = Type(compilation, "N.Part").GetMembers("Impl").OfType<IMethodSymbol>().Single(m => m.IsPartialDefinition);
        var resolved = TrustClassifier.Resolve(definition) as IMethodSymbol;
        Assert.NotNull(resolved);
        Assert.False(resolved.IsPartialDefinition);
        Assert.True(SymbolEqualityComparer.Default.Equals(definition.PartialImplementationPart, resolved));
    }
    /// <summary>
    /// A look-alike of a <c>Verifiable.Contracts</c> attribute the classifier reads, declared in the project's own source,
    /// gives its member the class it has with no attribute. <c>nested</c> declares it in a class named
    /// <c>Verifiable.Contracts</c>, which only the attributes that add trust can show.
    /// </summary>
    [Theory]
    [InlineData("PureAxiom", "", nameof(TrustClass.Unproved), false)]
    [InlineData("PureAxiom", "", nameof(TrustClass.Unproved), true)]
    [InlineData("Verifiable", "", nameof(TrustClass.Unproved), false)]
    [InlineData("Verifiable", "", nameof(TrustClass.Unproved), true)]
    [InlineData("Unverifiable", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.ProvedHere), false)]
    [InlineData("Effects", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.ProvedHere), false)]
    [InlineData("VerifiableCandidate", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.ProvedHere), false)]
    public void ALookAlikeAttribute_InOwnSource_GivesNoTrustAndTakesNone(string attribute, string assembly, string expected, bool nested)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(
            assembly + LookAlike(attribute, nested) + Marked(attribute), "Own", buildProperties: null, generators: null, extraReferences: null);
        Assert.Equal(expected, Context(compilation).Classify(Member(compilation, "N.Marked", "Go")).ToString());
    }

    /// <summary>The same look-alikes, declared and used in a referenced library that no build recorded.</summary>
    [Theory]
    [InlineData("PureAxiom", "", nameof(TrustClass.Unproved))]
    [InlineData("Verifiable", "", nameof(TrustClass.Unproved))]
    [InlineData("Unverifiable", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.Unrecorded))]
    [InlineData("Effects", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.Unrecorded))]
    [InlineData("VerifiableCandidate", "[assembly: Verifiable.Contracts.Verifiable]", nameof(TrustClass.Unrecorded))]
    public void ALookAlikeAttribute_InALibrary_GivesNoTrustAndTakesNone(string attribute, string assembly, string expected)
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(
            assembly + LookAlike(attribute, nested: false) + Marked(attribute), "Fakes",
            buildProperties: new Dictionary<string, string>(StringComparer.Ordinal), generators: null);
        var compilation = AnalyzerTestHarness.LibraryCompilation("class App { }", "App", buildProperties: null, generators: null, extraReferences: [library]);
        Assert.Equal(expected, Context(compilation).Classify(Member(compilation, "N.Marked", "Go")).ToString());
    }

    [Theory]
    [InlineData("PureAxiom")]
    [InlineData("Verifiable")]
    public void ASameNamedAttribute_InAnotherNamespace_IsNotTheContractsOne(string attribute)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(
            "namespace N { public sealed class " + attribute + "Attribute : System.Attribute { } public class Marked { [" + attribute + "] public int Go() => 1; } }",
            "Own", buildProperties: null, generators: null, extraReferences: null);
        Assert.Equal(TrustClass.Unproved, Context(compilation).Classify(Member(compilation, "N.Marked", "Go")));
    }

    private static string LookAlike(string attribute, bool nested) => nested
        ? "\nnamespace Verifiable { public static class Contracts { public sealed class " + attribute + "Attribute : System.Attribute { } } }"
        : "\nnamespace Verifiable.Contracts { public sealed class " + attribute + "Attribute : System.Attribute { } }";

    private static string Marked(string attribute) =>
        "\nnamespace N { public class Marked { [Verifiable.Contracts." + attribute + "] public int Go() => 1; } }";

}
