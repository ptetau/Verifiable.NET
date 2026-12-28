using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The cage entry contract (#333): the prover assumes of a value that enters a <c>[Verifiable]</c> member only the facts
/// <see cref="CageEntryContract"/> lists, and each of them is enforced by <c>VER008</c> for callers that are not proved
/// (and proved by the prover for callers that are). The run-time half (#323) is in <c>RuntimeEntryGuardTests</c>.
/// </summary>
public class CageEntryContractTests
{
    /// <summary>Parameters and receivers of every kind of type the prover assumes something of.</summary>
    internal const string Corpus = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace CageCorpus;

        [TypeAlias<int>("Ids are positive.")]
        public readonly partial record struct Id
        {
            public static bool IsValid(int value) => value > 0;
        }

        [Refined<decimal>("Money has two places.")]
        public readonly partial record struct Money
        {
            public static bool IsValid(decimal value) => value >= 0m && value <= 1000m && decimal.Round(value, 2) == value;
        }

        [Verifiable]
        public enum Color { Red = 1, Green = 2 }

        public enum Open { A, B }

        [Verifiable]
        public sealed record Node(string Name, Node? Next, ImmutableArray<Id> Ids);

        [Verifiable]
        public sealed record Account(Money Balance)
        {
            [Invariant("Balances are small.")]
            public bool Small => Balance.Value <= 500m;
        }

        [Verifiable]
        public readonly record struct Pair(Account Left, Color Shade, int Count);

        [Verifiable]
        public sealed record Holder([NonDefault] ImmutableArray<int> Items, Color Shade);

        [Verifiable]
        public abstract record Shape(Id Key)
        {
            internal abstract int Kind { get; }
        }

        [Verifiable]
        public sealed record Round(Id Key, Account Owner, Color Shade) : Shape(Key)
        {
            [Invariant("Round shapes have a small key.")]
            public bool SmallKey => Key.Value < 100;

            internal override int Kind => 1;
        }

        public sealed record Flat(Id Key, Node Edge, [NonDefault] ImmutableArray<int> Sides) : Shape(Key)
        {
            internal override int Kind => 2;
        }

        [Verifiable]
        public sealed record Corpus(int Size)
        {
            [Invariant("Sizes are not negative.")]
            public bool SizeOk => Size >= 0;

            public int Instance(int k)
            {
                Spec.Requires(k > 0 && k < 100, "small");
                return Size > 1000 ? 0 : Size + k;
            }

            public static int Scalars(Id id, Money m, Color c, Open o, string s, Guid g, long l, byte b, int? ni, Color? nc, decimal d,
                DateTime when, DateOnly day, TimeSpan span, Index index, Range range)
            {
                Spec.Requires(d >= 0m && d <= 10m && decimal.Round(d, 2) == d, "money");
                return 0;
            }

            public static int Floats(double x, double lo, double hi)
            {
                Spec.Requires(!double.IsNaN(double.Clamp(x, lo, hi)), "the clamp is a number");
                return 0;
            }

            public static int Records(Node n, Node? maybe, Account a, Pair p, Holder h, (Account A, Color C) tuple, Result<Account, string> r) => 0;

            public static int Collections(ImmutableArray<Account> accounts, [NonDefault] ImmutableArray<int> items, ImmutableList<Node> list,
                ImmutableDictionary<string, Account> dict, ImmutableHashSet<Id> set) => 0;

            public static int Shapes(Shape one, ImmutableList<Shape> many) => one is Round r ? r.Owner.Balance.Value > 0m ? 1 : 0 : many.Count;

            public static T Generic<T>(T value) => value;

            public static int Reads(Node n, Pair p, Holder h) => n.Next is null ? h.Items.Length + p.Count : n.Ids.Length + (int)h.Shade;
        }
        """;

    /// <summary>
    /// Every kind of fact the prover assumes of a value that enters a member is one the contract lists, and the corpus
    /// meets each listed fact, so the list is neither too short nor stale.
    /// </summary>
    [Fact]
    public void EveryEntryAssumption_IsAFactTheContractLists()
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(Corpus, "CageCorpus", null, null, null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("CageCorpus.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        var lowered = 0;
        foreach (var syntax in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var method = (IMethodSymbol)model.GetDeclaredSymbol(syntax)!;
            if (!VerifiableSymbolHelpers.IsProved(method) || model.GetOperation(syntax) is not IMethodBodyOperation body)
            {
                continue;
            }

            foreach (var (closedEnums, nonDefault) in new[] { (false, false), (true, true) })
            {
                var lowerer = new CfgSsaLowerer(compilation, method, closedEnums: closedEnums, nonDefaultImmutableArrays: nonDefault);
                var outcome = lowerer.Lower(ControlFlowGraph.Create(body), ImmutableArray.Create<IOperation>(body));
                Assert.DoesNotContain(outcome.Errors, e => e.Error.Contains("cage entry contract", StringComparison.Ordinal));
                kinds.UnionWith(lowerer.EntryAssumptionKinds);
                lowered++;
            }
        }

        Assert.True(lowered >= 12, "only " + lowered.ToString(CultureInfo.InvariantCulture) + " lowerings");
        var unlisted = kinds.Where(k => !CageEntryContract.AssumptionKinds.ContainsKey(k)).ToList();
        Assert.True(unlisted.Count == 0, "Entry assumptions the contract does not list: " + string.Join(", ", unlisted));
        var factKinds = CageEntryContract.AssumptionKinds.Where(p => p.Value.HasValue).Select(p => p.Key).ToList();
        var unmet = factKinds.Where(k => !kinds.Contains(k)).ToList();
        Assert.True(unmet.Count == 0, "Contract facts the corpus never assumes: " + string.Join(", ", unmet) + "; seen: " + string.Join(", ", kinds.Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// For each fact: a proved member whose proof needs it, a proved caller that breaks it (the prover refuses the call,
    /// VER102), and a caller that is not proved and breaks it (VER008). The callee itself is proved.
    /// </summary>
    public static TheoryData<string, string, string, string> Facts() => new()
    {
        {
            nameof(CageEntryFact.Requires),
            """
            public static int Callee(int x)
            {
                Spec.Requires(x > 0, "positive");
                return 100 / x;
            }
            """,
            "Callee(0)",
            "Spec.Requires"
        },
        {
            nameof(CageEntryFact.NonNull),
            "public static int Callee(Box b) => b.Size;",
            "Callee(null!)",
            "`b` is not null"
        },
        {
            nameof(CageEntryFact.ClosedEnum),
            """
            public static int Callee(Color c)
            {
                Spec.Ensures<int>(r => r == 1 || r == 2, "a member");
                return (int)c;
            }
            """,
            "Callee((Color)7)",
            "`c` is a declared member of `Color`"
        },
        {
            nameof(CageEntryFact.NonDefaultArray),
            "public static int Callee([NonDefault] ImmutableArray<int> items) => items.Length;",
            "Callee(default)",
            "`items` is not a default ImmutableArray"
        },
        {
            nameof(CageEntryFact.TypeRule),
            """
            public static int Callee(Id id)
            {
                Spec.Ensures<int>(r => r > 0, "positive");
                return id.Value;
            }
            """,
            "Callee(default)",
            "`default` `Id`"
        },
        {
            nameof(CageEntryFact.Invariant),
            """
            public static int Callee(Account a)
            {
                Spec.Ensures<int>(r => r == 1, "never negative");
                return a.Balance >= 0m ? 1 : 0;
            }
            """,
            "Callee(new Account(-1m))",
            "`Account`"
        },
    };

    private const string FactDomain = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace App;

        [TypeAlias<int>("Ids are positive.")]
        public readonly partial record struct Id
        {
            public static bool IsValid(int value) => value > 0;
        }

        [Verifiable]
        public enum Color { Red = 1, Green = 2 }

        [Verifiable]
        public sealed record Box(int Size);

        [Verifiable]
        public sealed record Account(decimal Balance)
        {
            [Invariant("Balance cannot be negative.")]
            public bool NonNegative => Balance >= 0m;
        }

        """;

    [Theory]
    [MemberData(nameof(Facts))]
    public async Task EachFact_IsAssumedByTheProver_AndEnforcedForEveryCaller(string fact, string callee, string breakingCall, string expected)
    {
        var source = FactDomain + $$"""
            [Verifiable]
            public static class Cage
            {
                {{callee}}
            }

            [Verifiable]
            public static class ProvedCaller
            {
                public static int Bad() => Cage.{{breakingCall}}; // proved-bad
            }

            public static class Shell
            {
                public static int Bad() => Cage.{{breakingCall}}; // shell-bad
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            source, InboundBoundaryCrossingTests.EnforceOpts, new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer());
        var lines = source.Split('\n');
        int LineOf(string marker) => Array.FindIndex(lines, l => l.Contains(marker, StringComparison.Ordinal));
        static int LineOfDiagnostic(Diagnostic d) => d.Location.GetLineSpan().StartLinePosition.Line;
        string Show() => string.Join(Environment.NewLine, diags.Select(d => d.Id + " line " + LineOfDiagnostic(d).ToString(CultureInfo.InvariantCulture) + ": " + d.GetMessage(CultureInfo.InvariantCulture)));

        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "AD0001");

        // The prover assumes the fact: the callee is proved, and a proved caller that breaks it is refused.
        var refuted = diags.Where(d => d.Id == "VER102").ToList();
        Assert.True(refuted.Count > 0 && refuted.TrueForAll(d => LineOfDiagnostic(d) == LineOf("proved-bad")), $"{fact}:{Environment.NewLine}{Show()}");

        // A proved caller's `default` of an alias is VER008 in every build (#366); the TypeRule row writes one.
        var written = diags.Where(d => d.Id is "VER008" && d.Properties.ContainsKey("Way")).ToList();
        Assert.True((written.Count > 0) == (fact == nameof(CageEntryFact.TypeRule)) && written.TrueForAll(d => LineOfDiagnostic(d) == LineOf("proved-bad")), $"{fact}:{Environment.NewLine}{Show()}");

        // VER008 enforces it for the caller that is not proved, and only there.
        var ver008 = diags.Where(d => d.Id is "VER008" && !d.Properties.ContainsKey("Way")).ToList();
        Assert.True(ver008.Count > 0 && ver008.TrueForAll(d => LineOfDiagnostic(d) == LineOf("shell-bad")), $"{fact}:{Environment.NewLine}{Show()}");
        Assert.True(ver008.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains(expected, StringComparison.Ordinal)), $"{fact}:{Environment.NewLine}{Show()}");
    }

    /// <summary>The theory above covers every fact the contract lists.</summary>
    [Fact]
    public void TheFactTheory_CoversEveryContractFact()
    {
        var covered = Facts().Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);
        var missing = CageEntryContract.Facts.Select(f => f.ToString()).Where(f => !covered.Contains(f)).ToList();
        Assert.True(missing.Count == 0, "Facts with no end-to-end case: " + string.Join(", ", missing));
    }

    /// <summary>
    /// A type whose every value is made by checked code keeps its parts' rules by construction; one built by shell code does
    /// not, and neither does a struct whose default may break a fact, since generic code and .NET make defaults no rule sees.
    /// </summary>
    [Fact]
    public void EnforcedByConstruction_FollowsWhoMakesTheValues()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace App;
            [TypeAlias<int>("Ids are positive.")]
            public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }
            [Verifiable] public sealed record Proved(string Name);
            [Verifiable] public sealed record Escaped(string Name) { [Unverifiable] public Escaped() : this("x") { } }
            public sealed record Shell(string Name);
            public sealed record Ruled(int X) { [Invariant("x")] public bool Ok => X > 0; }
            public readonly record struct RuledValue(int X) { [Invariant("x")] public bool Ok => X > 0; }
            [Verifiable] public readonly record struct Count(int N);
            [Verifiable] public readonly record struct Named(Proved P);
            """;
        var compilation = AnalyzerTestHarness.LibraryCompilation(source, "Enforced", null, null, null);
        INamedTypeSymbol Type(string name) => compilation.GetTypeByMetadataName("App." + name)!;
        var settings = new CageEntrySettings(ClosedEnums: false, NonDefaultArrays: false);
        Assert.True(CageEntryContract.IsEnforcedByConstruction(Type("Proved"), settings));
        Assert.True(CageEntryContract.IsEnforcedByConstruction(Type("Ruled"), settings));
        Assert.True(CageEntryContract.IsEnforcedByConstruction(Type("Count"), settings));
        Assert.False(CageEntryContract.IsEnforcedByConstruction(Type("Escaped"), settings));
        Assert.False(CageEntryContract.IsEnforcedByConstruction(Type("Shell"), settings));

        // Made by checked code, but a default of it breaks a fact.
        foreach (var name in new[] { "Id", "RuledValue", "Named" })
        {
            Assert.True(CageEntryContract.IsMadeByCheckedCode(Type(name)), name);
            Assert.False(CageEntryContract.IsEnforcedByConstruction(Type(name), settings), name);
        }
    }
}
