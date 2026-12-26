using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Reading a helper's definition may not lose a goal (#366): a type's static initialization is asked once in a method, so a goal
/// that is marked as included and then dropped is never asked again.
/// </summary>
public partial class RuledConstructionTests
{
    private const string Faulty = """
        using Verifiable.Contracts;
        public record U(int X) { static readonly int Zero = 0; public static readonly int Bad; static U() { Bad = 10 / Zero; } }
        """;

    [Fact]
    public async Task AStaticInitializationMetInAPreconditionsHelper_IsStillAsked()
    {
        var source = Faulty + """

            [Verifiable] public readonly partial record struct T
            {
                public T(int v) { Spec.Requires(Maps.Zero().V == 0, "r"); V = new U(v).X; }
                public int V { get; }
            }
            [Verifiable] public static class Maps { public static T Zero() => new T(0); }
            [Verifiable] public static class Caller { public static int Check() => Maps.Zero().V; }
            """ + Probe("return Caller.Check();");

        Assert.IsType<TypeInitializationException>(Run(source));
        Assert.Contains("in the static initialization of 'U'", await Errors(source), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStaticInitializationMetInAHelpersDefinition_IsStillAskedOfTheCaller()
    {
        var source = Faulty + """

            [Verifiable] public readonly partial record struct T { public T(int v) { V = new U(v).X; } public int V { get; } }
            [Verifiable] public static class Maps { public static T Map(int a) => new T(a); }
            [Verifiable] public static class Caller { public static int Check() { var t = Maps.Map(1); var u = new U(2); return u.X; } }
            """ + Probe("return Caller.Check();");

        Assert.IsType<TypeInitializationException>(Run(source));
        Assert.Contains("of Caller.Check", await Errors(source), StringComparison.Ordinal);
    }

    /// <summary>
    /// A static initialization that was refused inside a helper's definition is not left marked as included: the caller's own
    /// <c>new A(2)</c> would then ask nothing of it. Only <c>Caller.Check</c>'s errors count, as <c>check --target</c> gives them.
    /// </summary>
    [Fact]
    public async Task AStaticInitializationRefusedInAHelpersDefinition_IsStillRefusedToTheCaller()
    {
        var source = """
            using Verifiable.Contracts;
            public record A(int X) { public static readonly int F = (int)(object)1L; static A() { } }
            [Verifiable] public readonly partial record struct T { public T(int v) { V = new A(v).X; } public int V { get; } }
            [Verifiable] public static class Maps { public static T Map(int a) => new T(a); }
            [Verifiable] public static class Caller { public static int Check() { var t = Maps.Map(1); var u = new A(2); return 0; } }
            """ + Probe("return Caller.Check();");

        Assert.IsType<TypeInitializationException>(Run(source));
        Assert.Contains((await Errors(source)).Split('\n'), e => e.Contains("Caller.Check", StringComparison.Ordinal));
    }

    /// <summary>
    /// A new kind of goal that a <c>new</c> asks and a call of a helper that returns it does not is found here. Only what the
    /// constructor's own code must show may be missing: its <c>Spec.Requires</c>, and the rules checked where it ends.
    /// </summary>
    [Fact]
    public void AHelpersDefinition_AsksEveryGoalOfANewButTheConstructorsOwn()
    {
        var source = Faulty + """

            [Verifiable] public static class Rules { public static int Same(int x) { Spec.Requires(x > 0, "Callee."); return x; } }
            [Verifiable] public readonly partial record struct T
            {
                public T(int a) { Spec.Requires(a > 0, "Constructor."); V = new U(Rules.Same(a)).X + 100 / a; VerifiableEntry.Built(this); }
                public int V { get; }
                [Invariant("Rule.")] public bool Positive => V > 0;
            }
            [Verifiable] public static class Maps
            {
                public static T Map(int a) { Spec.Requires(a > 0, "Helper."); return new T(a); }
                public static int Local(int a, int b) { Spec.Requires(a > 0, "Entry."); var t = new T(a + 100 / b); return t.V; }
                public static int Through(int a, int b) { Spec.Requires(a > 0, "Entry."); var t = Map(a + 100 / b); return t.V; }
            }
            """;
        var compilation = AnalyzerTestHarness.LibraryCompilation(source, "Goals", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Goals.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);

        string[] Goals(string name)
        {
            var syntax = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => string.Equals(m.Identifier.Text, name, StringComparison.Ordinal));
            var body = (IMethodBodyOperation)model.GetOperation(syntax)!;
            var outcome = new CfgSsaLowerer(compilation, (IMethodSymbol)model.GetDeclaredSymbol(syntax)!)
                .Lower(ControlFlowGraph.Create(body), ImmutableArray.Create<IOperation>(body));
            Assert.Empty(outcome.Errors);
            // A goal is told apart by the code it is about, so that the constructor's own division is not the caller's. A static
            // initialization's goals are reported where the method relies on it, which differs between the two.
            return [.. outcome.Obligations.Select(o => (o.OfStaticInitialization
                ? "static " + o.Kind + ": " + o.ContractText
                : o.Kind + ": " + o.ContractText + " at " + o.Location.SourceTree!.GetText().ToString(o.Location.SourceSpan))).Distinct(StringComparer.Ordinal)];
        }

        var local = Goals("Local");
        var through = Goals("Through");

        Assert.Contains(local, g => g.StartsWith("static ", StringComparison.Ordinal));
        var missing = local.Except(through, StringComparer.Ordinal).ToList();
        // The caller's own goals about its argument are asked in both.
        Assert.Contains(through, g => g.EndsWith(" at 100 / b", StringComparison.Ordinal));
        Assert.Contains(through, g => g.EndsWith(" at a + 100 / b", StringComparison.Ordinal));
        string[] constructorsOwn = [" at 100 / a", " at new U(Rules.Same(a)).X + 100 / a"];
        var others = missing.Where(g => !g.Contains("\"Constructor.\"", StringComparison.Ordinal) && !g.Contains("T.Positive", StringComparison.Ordinal) &&
                                        !constructorsOwn.Any(own => g.EndsWith(own, StringComparison.Ordinal))).ToList();
        Assert.True(others.Count == 0, "Missing through the helper: " + string.Join("; ", others) + " ||| asked: " + string.Join("; ", through));
    }
}
