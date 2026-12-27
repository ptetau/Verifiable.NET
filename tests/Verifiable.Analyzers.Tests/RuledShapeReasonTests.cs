using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Which reasons only keep the entry walk, and which one day refuse the type (#366, S7a).</summary>
public partial class RuledShapeTests
{
    private const string Second = "[Invariant(\"Small.\")] public bool Small() => Value < 100;";

    /// <summary>One proved rule is not enough: the construction check is not proved for the other one.</summary>
    [Theory]
    [InlineData("[Unverifiable] ")]
    [InlineData("[VerifiableCandidate] ")]
    public void ASecondRuleThatIsNotProvedDoesNotPass(string mark)
    {
        var own = Compile(Class($"{Ctor} {Value} {Rule} {mark}{Second}"));

        Assert.Empty(own.Errors);
        Assert.False(ShapeOf(own.Compilation).Passes);
    }

    [Fact]
    public void AnInheritedRuleThatIsNotProvedIsNamed()
    {
        var inherited = Compile(
            "public abstract record Base { public int Cap => 1; [Invariant(\"Capped.\")] public bool Capped() => Cap > 0; }" +
            Class($"{Ctor} {Value} {Rule}", "public sealed partial record Amount : Base"));

        Assert.Empty(inherited.Errors);
        Assert.Contains("Capped", ShapeOf(inherited.Compilation).Reasons.Select(r => r.Text).Aggregate("", string.Concat), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAliasWhoseIsValidIsNotProvedDoesNotPass()
    {
        var alias = Compile("[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Amount { [Unverifiable] public static bool IsValid(int value) => value > 0; }");

        Assert.Empty(alias.Errors);
        Assert.False(ShapeOf(alias.Compilation).Passes);
    }

    [Fact]
    public void AnAliasWithAPartOfItsOwnSaysThatDefaultBreaksIt()
    {
        var alias = Compile(Alias("public Tag Tag { get; } = new Tag();") + " public sealed record Tag;");

        Assert.Empty(alias.Errors);
        Assert.True(ShapeOf(alias.Compilation).DefaultBreaksAPart);
        Assert.True(ShapeOf(alias.Written).DefaultBreaksAPart);
    }

    /// <summary>The generator marks an alias <c>[Verifiable]</c>, so both views judge it so.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("[VerifiableCandidate] ")]
    public void AnUnmarkedAliasRuleIsProvedInBothViews(string mark)
    {
        var alias = Compile(mark + Alias("[Invariant(\"Small.\")] public bool Small() => true;"));

        Assert.Empty(alias.Errors);
        Assert.Equal(ShapeOf(alias.Written).Reasons.ToArray(), ShapeOf(alias.Compilation).Reasons.ToArray());
        Assert.DoesNotContain(ShapeOf(alias.Written).Reasons, reason => reason.Text.Contains("is not proved", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatAnAliasHoldsThatCanChangeNeverRefuses()
    {
        var alias = Compile(Alias("", "int[]", "value.Length > 0"));

        var reason = Assert.Single(ShapeOf(alias.Compilation).Reasons);
        Assert.Equal((ShapeReasonKind.ContentCanChange, false), (reason.Kind, reason.Refuses));
    }

    [Fact]
    public void ANameofInARuleReadsNothing()
    {
        var named = Compile(Class($"{Ctor} {Value} public int Cap {{ get; init; }} [Invariant(\"Named.\")] public bool Positive => Value > 0 && nameof(Cap).Length > 0;"));

        Assert.Empty(named.Errors);
        Assert.Empty(ShapeOf(named.Compilation).Reasons);
    }

    /// <summary>A type argument that is not fixed yet may be anything, so the shape of the constructed type says so.</summary>
    [Theory]
    [InlineData("public class Use<TItem> { public Amount<TItem>? Held; }", "Use`1", true)]
    [InlineData("public class Use { public Amount<int>? Held; }", "Use", false)]
    public void ATypeArgumentThatIsATypeParameterMayChange(string use, string holder, bool said)
    {
        var compiled = Compile(
            $"[Verifiable] public sealed partial record Amount<T> {{ public Amount(T item) {{ Item = item; {Check} }} public T Item {{ get; }} " +
            "[Invariant(\"Any.\")] public bool Positive => true; } " + use);
        var held = compiled.Compilation.GetTypeByMetadataName(holder)!.GetMembers("Held").OfType<IFieldSymbol>().Single().Type;

        var reasons = RuledShape.Of(compiled.Compilation, (INamedTypeSymbol)held.WithNullableAnnotation(NullableAnnotation.NotAnnotated), CancellationToken.None).Reasons;

        Assert.Equal(said, reasons.Any(r => r.Kind == ShapeReasonKind.TypeArgumentCanChange));
    }

    private sealed record Kept(ShapeReasonKind Kind, bool Refuses, string Source, string? Referenced = null);

    private static readonly Dictionary<string, Kept> Kinds = BuildKinds();

    private static Dictionary<string, Kept> BuildKinds()
    {
        const string Unproved = "[Unverifiable] [Invariant(\"Small.\")] public bool Small() => Value < 100;";
        const string Init = "public int Value { get; init; }";
        const string Included = "[JsonInclude] public int Cap { get; private init; }";
        const string Cap = "public int Cap { get; init; }";
        // The rule takes the whole value, through a method the compiler wrote, and names no member.
        const string Whole = "[Invariant(\"Shown.\")] public bool Shown() => ToString().Length > 0;";
        const string Changed = "public event Action? Changed;";
        const string Box = "public sealed class Box { public int N { get; set; } }";
        const string Tag = "public sealed record Tag;";
        const string Poke = "public int Other { get => 0; [Unverifiable] init => _v = value; }";
        const string Stored = "private readonly int _v; public Amount(int value) { _v = value; VerifiableEntry.Built(this); } public int Value => _v;";

        var rows = new List<Kept>
        {
            new(ShapeReasonKind.NoCheckCanBeWritten, Refuses: true, Class($"public int VerifiableEntry => 0; {Value} {Rule}")),
            new(ShapeReasonKind.NoProvedRule, Refuses: false, Class($"{Ctor} {Value} {Unproved}")),
            new(ShapeReasonKind.UnprovedRule, Refuses: false, Class($"{Ctor} {Value} {Rule} {Unproved}")),
            new(ShapeReasonKind.AliasInvariantRule, Refuses: false, Alias("[Invariant(\"Small.\")] public bool Small() => Value < 100;")),
            new(ShapeReasonKind.UnrecordedLibrary, Refuses: false, "", Class($"public Amount(int value) {{ Value = value; }} {Value}")),
            new(ShapeReasonKind.StructWithoutJsonConstructor, Refuses: true, Struct($"public Amount(int value) {{ Value = value; {Check} }} {Value} {Rule}")),
            new(ShapeReasonKind.SerializerSkipsConstructors, Refuses: false, "[Serializable] " + Class($"{Ctor} {Value} {Rule}")),
            new(ShapeReasonKind.Finalizer, Refuses: true, Class($"{Ctor} {Value} ~Amount() {{ }} {Rule}")),
            new(ShapeReasonKind.StructNotReadOnly, Refuses: true, Struct($"{Ctor} {Value} {Rule}", "public partial record struct Amount")),
            new(ShapeReasonKind.NotSealed, Refuses: true, Class($"{Ctor} {Value} {Rule}", "public partial record Amount")),
            new(ShapeReasonKind.BaseClass, Refuses: true, "public abstract record Base { public int Seen { get; } }" + Class($"{Ctor} {Value} {Rule}", "public sealed partial record Amount : Base")),
            new(ShapeReasonKind.NoConstructor, Refuses: true, Class($"public int Value => 1; {Rule}")),
            new(ShapeReasonKind.UnreadableConstructor, Refuses: true, Class($"public extern Amount(int value); {Value} {Rule}")),
            new(ShapeReasonKind.PositionalConstructor, Refuses: true, Class(Rule, "public sealed partial record Amount(int Value)")),
            new(ShapeReasonKind.AliasConstructor, Refuses: false, Alias("public Amount(Amount other) : this(1) { Value = -1; }")),
            new(ShapeReasonKind.NoTrailingCheck, Refuses: true, Class($"public Amount(int value) {{ Value = value; }} {Value} {Rule}")),
            new(ShapeReasonKind.ReturnBeforeCheck, Refuses: true, Class($"public Amount(int value) {{ Value = value; if (value < 0) return; {Check} }} {Value} {Rule}")),
            new(ShapeReasonKind.ThisLetOut, Refuses: true, Class($"public Amount(int value) {{ Leak.Keep(this); Value = value; {Check} }} {Value} {Rule}") + Leak),
            new(ShapeReasonKind.MutableStatic, Refuses: false,
                Class($"{Ctor} {Value} [Invariant(\"Above.\")] public bool Positive => Value > Limits.Floor;") + "public static class Limits { public static int Floor; }"),
            new(ShapeReasonKind.UnfollowedCall, Refuses: false,
                Class($"public Amount(int value, ILimit limit) {{ Value = value; Limit = limit; {Check} }} {Value} public ILimit Limit {{ get; }} " +
                    "[Invariant(\"Above.\")] public bool Positive => Limit.Floor() < Value;") + "public interface ILimit { int Floor(); }"),
            new(ShapeReasonKind.UnfollowedCode, Refuses: false,
                Class($"{Ctor} {Value} [Invariant(\"Positive.\")] public bool Positive() {{ using var held = new System.IO.MemoryStream(); return Value > 0; }}")),
            new(ShapeReasonKind.ComparerLookup, Refuses: false,
                Class($"public Amount(ImmutableHashSet<int> set) {{ Set = set; {Check} }} public ImmutableHashSet<int> Set {{ get; }} " +
                    "[Invariant(\"Has one.\")] public bool Positive => Set.Contains(1);")),
            new(ShapeReasonKind.ReadMemberWithJsonInclude, Refuses: true, Class($"{Ctor} {Value} {Included} [Invariant(\"Below.\")] public bool Positive => Value < Cap;")),
            new(ShapeReasonKind.ReadMemberWithJsonInclude, Refuses: false, Class($"{Ctor} {Value} {Included} {Whole}")),
            new(ShapeReasonKind.ReadMemberSettable, Refuses: true, Class($"{Ctor} {Init} {Rule}")),
            new(ShapeReasonKind.ReadMemberSettable, Refuses: false, Class($"{Ctor} {Value} {Cap} {Whole}")),
            new(ShapeReasonKind.FreeStructMember, Refuses: false, Struct($"{Ctor} {Value} public string? Note {{ get; init; }} {Rule}")),
            new(ShapeReasonKind.FreeMemberWithFact, Refuses: false, Class($"{Ctor} {Value} public Tag Note {{ get; init; }} = new Tag(); {Rule}") + Tag),
            new(ShapeReasonKind.AliasWritesValue, Refuses: false, Alias("public Amount Changed() => this with { Value = -1 };")),
            new(ShapeReasonKind.AssignsThis, Refuses: true, Struct($"{Ctor} {Value} public int Other {{ get => 0; [Unverifiable] init => this = default; }} {Rule}")),
            new(ShapeReasonKind.ReadMemberWritten, Refuses: true, Class($"{Stored} {Poke} {Rule}")),
            new(ShapeReasonKind.ReadMemberWritten, Refuses: false, Class($"{Stored} {Poke} {Whole}")),
            new(ShapeReasonKind.FreeMemberWritten, Refuses: false,
                Class($"{Ctor} {Value} private Tag _tag = new Tag(); public void Drop() => _tag = null!; {Rule}") + Tag),
            new(ShapeReasonKind.Event, Refuses: true, Class($"{Ctor} {Value} {Changed} [Invariant(\"Quiet.\")] public bool Positive => Changed is null;")),
            new(ShapeReasonKind.Event, Refuses: false, Class($"{Ctor} {Value} {Changed} {Rule}")),
            new(ShapeReasonKind.RefField, Refuses: true,
                Struct($"public Amount(ref int value) {{ Value = ref value; {Check} }} public readonly ref int Value; {Rule}", "public readonly ref partial struct Amount")),
            new(ShapeReasonKind.RefField, Refuses: false,
                Struct($"public Amount(ref int value) {{ Value = value; Other = ref value; {Check} }} {Value} public readonly ref int Other; {Rule}",
                    "public readonly ref partial struct Amount")),
            new(ShapeReasonKind.ContentCanChange, Refuses: true,
                Class($"public Amount(Box box) {{ Box = box; {Check} }} public Box Box {{ get; }} [Invariant(\"Positive.\")] public bool Positive => Box.N > 0;") + Box),
            new(ShapeReasonKind.ContentCanChange, Refuses: false,
                Class($"public Amount(int value, Box box) {{ Value = value; Box = box; {Check} }} {Value} public Box Box {{ get; }} {Rule}") + Box),
            new(ShapeReasonKind.TypeArgumentCanChange, Refuses: false,
                $"[Verifiable] public sealed partial record Amount<T> {{ public Amount(T item) {{ Item = item; {Check} }} public T Item {{ get; }} " +
                "[Invariant(\"Any.\")] public bool Positive => true; } public class Use { public Amount<int[]>? Held; }"),
        };
        return rows.ToDictionary(row => $"{row.Kind}/{row.Refuses}", StringComparer.Ordinal);
    }

    public static TheoryData<string> KindNames() => [.. Kinds.Keys];

    private static INamedTypeSymbol Ruled(CSharpCompilation compilation) =>
        compilation.GetTypeByMetadataName("Use")?.GetMembers("Held").OfType<IFieldSymbol>().Single().Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) as INamedTypeSymbol
            ?? compilation.GetTypeByMetadataName("Amount")!;

    [Theory]
    [MemberData(nameof(KindNames))]
    public void EachKindOfReasonSaysWhetherItRefusesInBothViews(string name)
    {
        var row = Kinds[name];
        var compiled = row.Referenced is null ? Compile(row.Source) : Compile(row.Source, Library(row.Referenced, recorded: false));
        var written = RuledShape.Of(compiled.Written, Ruled(compiled.Written), CancellationToken.None);
        var built = RuledShape.Of(compiled.Compilation, Ruled(compiled.Compilation), CancellationToken.None);
        // The one reason `VER010` adds to the shape.
        var reasons = row.Kind == ShapeReasonKind.NoCheckCanBeWritten
            ? RuledFormAnalyzer.Reasons(compiled.Compilation, Ruled(compiled.Compilation), CancellationToken.None)
            : built.Reasons;

        Assert.Equal(written.Reasons.ToArray(), built.Reasons.ToArray());
        var found = reasons.Where(r => r.Kind == row.Kind).ToList();
        Assert.NotEmpty(found);
        Assert.All(found, reason => Assert.Equal(row.Refuses, reason.Refuses));
    }

    /// <summary>
    /// The kinds are read from the code: each is given at one place, with <see langword="true"/>, <see langword="false"/>,
    /// or an expression, which needs a row for each answer.
    /// </summary>
    [Fact]
    public void EveryReasonTheCodeGivesHasARow()
    {
        var sources = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "Verifiable.Analyzers"), "Rule*.cs");
        var given = sources.SelectMany(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), new CSharpParseOptions(LanguageVersion.Preview))
                .GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            // A target-typed `new(...)` shows no type, so it is known by the kind it gives.
            .Where(creation => creation is ObjectCreationExpressionSyntax typed
                ? typed.Type.ToString() == nameof(ShapeReason)
                : creation.ArgumentList!.Arguments.FirstOrDefault()?.ToString().StartsWith(nameof(ShapeReasonKind), StringComparison.Ordinal) == true)
            .Select(creation => creation.ArgumentList!.Arguments)
            .Select(arguments => (
                Kind: Enum.Parse<ShapeReasonKind>(((MemberAccessExpressionSyntax)arguments[0].Expression).Name.Identifier.ValueText),
                Refuses: arguments[^1].Expression.ToString()))
            .ToList();

        Assert.Equal(Enum.GetValues<ShapeReasonKind>(), given.Select(g => g.Kind).Order());
        var needed = given.SelectMany(g => (g.Refuses is "true" or "false" ? [bool.Parse(g.Refuses)] : new[] { true, false })
            .Select(refuses => $"{g.Kind}/{refuses}"));
        Assert.Equal(needed.Order(StringComparer.Ordinal), Kinds.Keys.Order(StringComparer.Ordinal));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    /// <summary>Only a member a rule reads loses <c>init</c> and <c>set</c>: these keep the walk and are never errors.</summary>
    [Theory]
    [InlineData("public Pos F { get; init; }", "[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }")]
    [InlineData("public Tag Note { get; init; } = new Tag();", "public sealed record Tag;")]
    [InlineData("public ImmutableArray<int> F { get; init; } = ImmutableArray<int>.Empty;", "")]
    [InlineData("public IReadOnlyList<int> Xs { get; } = new List<int>();", "")]
    [InlineData("public Cell Part { get; }", "public struct Cell { public int N; }")]
    public void AMemberNoRuleReadsNeverRefuses(string member, string types)
    {
        var compiled = Compile(Class($"{Ctor} {Value} {member} {Rule}") + types);
        var reasons = ShapeOf(compiled.Compilation).Reasons;

        Assert.Empty(compiled.Errors);
        Assert.NotEmpty(reasons);
        Assert.DoesNotContain(reasons, reason => reason.Refuses);
        Assert.Equal(ShapeOf(compiled.Written).Reasons.ToArray(), reasons.ToArray());
    }

    /// <summary>Every row of the shape tests, the accepted forms too: both views give one answer.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void BothViewsGiveTheSameAnswer(string name)
    {
        foreach (var source in new[] { Rows[name].Bad, Rows[name].Accepted })
        {
            var compiled = Compile(source);
            var written = ShapeOf(compiled.Written);
            var built = ShapeOf(compiled.Compilation);

            Assert.Equal(written.Reasons.ToArray(), built.Reasons.ToArray());
            Assert.Equal((written.DefaultSkipsTheCheck, written.DefaultBreaksAPart), (built.DefaultSkipsTheCheck, built.DefaultBreaksAPart));
        }
    }
}
