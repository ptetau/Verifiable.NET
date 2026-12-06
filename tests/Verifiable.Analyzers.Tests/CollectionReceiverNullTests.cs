using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #131 (found by the BCL manifest, A1): a method called on a modelled immutable collection that may be null (its type is
/// annotated <c>?</c>) throws NullReferenceException. The collection branches of the lowerer returned before the receiver check that
/// property reads and the other calls had; the check is now made once, before any branch. An <c>ImmutableArray</c> is a struct:
/// its "null" is <c>default</c>, which each operation checks.
/// </summary>
public class CollectionReceiverNullTests
{
    private static async Task<Diagnostic[]> Analyze(string body)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class C
            {
                {{body}}
            }
            """;
        return (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
    }

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Select(x => $"{x.Id}: {x.GetMessage()}"));

    [Theory]
    [InlineData("ImmutableList<int>?", "l.Add(1)")]
    [InlineData("ImmutableList<int>?", "l.Insert(0, 1)")]
    [InlineData("ImmutableList<int>?", "l.RemoveAt(0)")]
    [InlineData("ImmutableList<int>?", "l.SetItem(0, 1)")]
    [InlineData("ImmutableDictionary<int, int>?", "l.Add(1, 1)")]
    [InlineData("ImmutableDictionary<int, int>?", "l.ContainsKey(1)")]
    [InlineData("ImmutableDictionary<int, int>?", "l.Remove(1)")]
    [InlineData("ImmutableDictionary<int, int>?", "l.SetItem(1, 1)")]
    [InlineData("ImmutableHashSet<int>?", "l.Add(1)")]
    [InlineData("ImmutableHashSet<int>?", "l.Contains(1)")]
    [InlineData("ImmutableHashSet<int>?", "l.Remove(1)")]
    public async Task AMethodCallOnAPossiblyNullCollection_NeedsTheReceiverToBeNonNull(string type, string call)
    {
        var diags = await Analyze($"public static void M({type} l) {{ var r = {call}; }}");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("Receiver must be non-null")), Show(diags));
    }

    // A lookup in a dictionary or set that came in also needs its comparer to be the default one (#267), checked here at run time too.
    [Theory]
    [InlineData("ImmutableList<int>?", "l.Add(1)", "")]
    [InlineData("ImmutableDictionary<int, int>?", "l.ContainsKey(1)", " || l.KeyComparer != EqualityComparer<int>.Default")]
    [InlineData("ImmutableHashSet<int>?", "l.Contains(1)", " || l.KeyComparer != EqualityComparer<int>.Default")]
    public async Task ARuntimeCheckOfTheReceiver_Satisfies_TheObligation(string type, string call, string comparerCheck)
    {
        var diags = await Analyze($"public static void M({type} l) {{ if (l is null{comparerCheck}) return; var r = {call}; }}");
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Theory]
    [InlineData("ImmutableList<int> l", "l.Add(1)", "")]
    [InlineData("ImmutableDictionary<int, int> l", "l.ContainsKey(1)", "Spec.Requires(l.KeyComparer == EqualityComparer<int>.Default, \"default comparer\"); ")]
    [InlineData("ImmutableHashSet<int> l", "l.Contains(1)", "Spec.Requires(l.KeyComparer == EqualityComparer<int>.Default, \"default comparer\"); ")]
    public async Task ANonNullableCollection_NeedsNoCheck(string parameter, string call, string comparer)
    {
        var diags = await Analyze($"public static void M({parameter}) {{ {comparer}var r = {call}; }}");
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Theory]
    [InlineData("a.Add(1)")]
    [InlineData("a.SetItem(0, 1)")]
    [InlineData("a.RemoveAt(0)")]
    [InlineData("a.Insert(0, 1)")]
    [InlineData("a.Where(x => x > 0).Any()")]
    public async Task AMethodCallOnADefaultImmutableArray_IsRejected(string call)
    {
        var diags = await Analyze($"public static void M() {{ var a = default(ImmutableArray<int>); var r = {call}; }}");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("must not be default")), Show(diags));
    }

    [Fact]
    public async Task AnImmutableArrayParameter_MayBeDefault_SoItsMethodsNeedAProof()
    {
        var diags = await Analyze("public static void M(ImmutableArray<int> a) { var r = a.Add(1); }");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("must not be default")), Show(diags));
    }
}
