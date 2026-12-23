using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#409: the searches of a type's parts follow each type once, and what a path cut short is not reused on another.</summary>
public class CageTypeSearchTests
{
    private static readonly CageEntrySettings Settings = new(ClosedEnums: false, NonDefaultArrays: false);

    private static INamedTypeSymbol Type(string declarations, string name) =>
        CSharpCompilation.Create("Types", [CSharpSyntaxTree.ParseText("#nullable enable\n" + declarations)],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)])
            .GetTypeByMetadataName(name)!;

    private static string Dag(int levels, string parameters)
    {
        var source = new StringBuilder();
        for (var i = 1; i < levels; i++) source.AppendLine(CultureInfo.InvariantCulture, $"public record R{i}{parameters}(R{i + 1}{parameters} A, R{i + 1}{parameters} B);");
        var leaf = parameters.Length == 0 ? "int" : "T";
        source.AppendLine(CultureInfo.InvariantCulture, $"public record R{levels}{parameters}({leaf} V);");
        return source.ToString();
    }

    [Fact]
    public void ATypeThatNamesNoTypeParameter_IsNotFollowed()
    {
        var search = new CageTypeSearch.TypeParameters(Settings);
        Assert.Equal(-1, search.Depth(Type(Dag(24, ""), "R1")));
        Assert.Equal(0, search.Visits);
    }

    [Fact]
    public void ATypeMetByManyRoutes_IsFollowedOnce()
    {
        var search = new CageTypeSearch.TypeParameters(Settings);
        Assert.Equal(24, search.Depth(Type(Dag(24, "<T>"), "R1`1")));
        Assert.Equal(24, search.Visits);

        var facts = new CageTypeSearch.ReferenceFacts(Settings);
        facts.Below(Type(Dag(24, ""), "R1"), CageEntryContract.MaxDepth);
        Assert.Equal(CageEntryContract.MaxDepth, facts.Visits);
    }

    [Fact]
    public void WhatATypeHigherOnThePathCutShort_IsNotReusedOnAnotherPath()
    {
        var root = Type("""
            public sealed record Square(int Size);
            public sealed record A(X X, Square S);
            public sealed record X(A? Back);
            public sealed record B(X X);
            public sealed record Root(A A, B B);
            """, "Root");

        // Root, B, X, Back, S.
        Assert.Equal(4, CageEntryContract.DeepestReferenceFact(root, Settings, CageEntryContract.MaxDepth));
    }
}
