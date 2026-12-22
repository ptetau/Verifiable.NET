using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #411: a static virtual or static abstract member called through a type parameter runs the type argument's member, which
/// nothing has checked. Each program here claims that <c>P.Use()</c> returns 7; none may be proved.
/// </summary>
public class StaticInterfaceDispatchTests
{
    private static string Program(string member, string implementer, string through, string use = "return G<S>();") => $$"""
        using Verifiable.Contracts;
        public interface I<T> where T : I<T>
        {
            {{member}}
        }
        {{implementer}}
        [Verifiable] public static class P
        {
            public static int G<T>() where T : struct, I<T> { Spec.Ensures<int>(r => r == 7, "g"); {{through}} }
            public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); {{use}} }
        }
        """;

    private const string Virtual = """[Verifiable] static virtual int Seven() { Spec.Ensures<int>(r => r == 7, "s"); return 7; }""";
    private const string Abstract = "[Verifiable] static abstract int Seven();";

    public static TheoryData<string, string> Unsound => new()
    {
        { "virtual, lying override", Program(Virtual, "public readonly record struct S : I<S> { public static int Seven() => 0; }", "return T.Seven();") },
        {
            "abstract, throwing static constructor",
            Program(Abstract, "public struct S : I<S> { static S() { throw new System.InvalidOperationException(); } public static int Seven() => 7; }", "T.Seven(); return 7;")
        },
        { "abstract, throwing body", Program(Abstract, "public struct S : I<S> { public static int Seven() => throw new System.InvalidOperationException(); }", "T.Seven(); return 7;") },
        {
            "virtual operator",
            Program(
                """[Verifiable] static virtual int operator +(T a, T b) { Spec.Ensures<int>(r => r == 7, "s"); return 7; }""",
                "public struct S : I<S> { static int I<S>.operator +(S a, S b) => 0; }",
                "return default(T) + default(T);")
        },
        {
            "reabstracted",
            """
            using Verifiable.Contracts;
            public interface I<T> where T : I<T> { [Verifiable] static virtual int Seven() { Spec.Ensures<int>(r => r == 7, "s"); return 7; } }
            public interface J<T> : I<T> where T : J<T> { static abstract int I<T>.Seven(); }
            public struct S : J<S> { static int I<S>.Seven() => 0; }
            [Verifiable] public static class P
            {
                public static int G<T>() where T : J<T> { Spec.Ensures<int>(r => r == 7, "g"); return T.Seven(); }
                public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); return G<S>(); }
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(Unsound))]
    public async Task ACallWhoseCalleeNothingChecked_IsNotProved(string name, string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("VER", StringComparison.Ordinal) && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)),
            string.Create(CultureInfo.InvariantCulture, $"Proved: {name}"));
    }

    /// <summary>The CLR witnesses: each program above returns something other than 7, or throws.</summary>
    [Theory]
    [MemberData(nameof(Unsound))]
    public void Witness(string name, string source)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness411", buildProperties: null, generators: [], extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("static-dispatch-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, assembly) => string.Equals(assembly.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var use = context.LoadFromStream(pe).GetType("P")!.GetMethod("Use")!;
        try
        {
            Assert.False(Equals(7, use.Invoke(obj: null, parameters: null)), name);
        }
        catch (TargetInvocationException)
        {
            // It threw, which a proved method may not do.
        }
    }
}
