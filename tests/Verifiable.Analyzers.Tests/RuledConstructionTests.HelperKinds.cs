using System;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>A helper's explicit constructor under float, bit-vector and two-assembly builds (#366): no false fact.</summary>
public partial class RuledConstructionTests
{
    private static string Held(string marks, string type, string stored) => $$"""
        using Verifiable.Contracts;
        [Verifiable] {{marks}} public readonly partial struct T
        {
            public T({{type}} a) { Low = {{stored}}; }
            public {{type}} Low { get; }
        }
        """;

    private static string Claims(string marks, string type, string claim) => $$"""

        [Verifiable] {{marks}} public static class Maps { public static T Map({{type}} a) => new T(a); }
        [Verifiable] {{marks}} public static class Caller { public static bool Check() { Spec.Ensures<bool>(r => r); return {{claim}}; } }
        """ + Probe("return Caller.Check();");

    [Theory]
    [InlineData("", "double", "a / 2.0", "Maps.Map(3.0).Low == 1.5", true)]
    [InlineData("", "double", "a / 2.0", "Maps.Map(3.0).Low == 1.0", false)]
    [InlineData("", "double", "a + 0.2", "Maps.Map(0.1).Low == 0.3", false)]
    [InlineData("", "double", "a", "Maps.Map(0.0 / 0.0).Low == Maps.Map(0.0 / 0.0).Low", false)]
    [InlineData("", "float", "a * 10f", "Maps.Map(0.1f).Low == 1f", true)]
    [InlineData("[CheckedArithmetic]", "int", "a & 12", "Maps.Map(10).Low == 8", true)]
    [InlineData("[CheckedArithmetic]", "int", "a & 12", "Maps.Map(10).Low == 10", false)]
    [InlineData("[CheckedArithmetic]", "int", "a ^ -1", "Maps.Map(0).Low == -1", true)]
    public async Task AFloatOrBitVectorValue_IsWhatTheProgramComputes(string marks, string type, string stored, string claim, bool holds)
    {
        var source = Held(marks, type, stored) + Claims(marks, type, claim);
        Assert.Equal(holds, Run(source));
        var errors = await Errors(source);
        if (holds)
        {
            Assert.Equal("", errors);
        }
        else
        {
            Assert.Contains("VER", errors, StringComparison.Ordinal);
        }
    }

    /// <summary>A constructor under other arithmetic than its caller's is not read, so nothing false follows from it.</summary>
    [Theory]
    [InlineData("[CheckedArithmetic]", "")]
    [InlineData("", "[CheckedArithmetic]")]
    public async Task AConstructorUnderOtherArithmetic_GivesNoFalseFact(string constructorMarks, string callerMarks)
    {
        var source = Held(constructorMarks, "int", "a & 12") + Claims(callerMarks, "int", "Maps.Map(10).Low == 10");
        Assert.False(Assert.IsType<bool>(Run(source)));
        Assert.Contains("VER", await Errors(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public async Task AHelperAndConstructorOfAnotherAssembly_GiveNoFalseFact(int claimed, bool holds)
    {
        var library = Held("", "int", "a") + "\n[Verifiable] public static class Maps { public static T Map(int a) => new T(a); }";
        var (errors, compiled) = await Check(library, assembly: "Lib");
        Assert.Equal("", errors);
        using var image = new System.IO.MemoryStream();
        Assert.True(compiled.Emit(image).Success);

        var app = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class Caller { public static int Check() { Spec.Ensures<int>(r => r == {{claimed}}); return Maps.Map(3).Low; } }
            """;
        var outcome = (await Check(app, assembly: "App", libraries: MetadataReference.CreateFromImage(image.ToArray()))).Errors;
        if (holds)
        {
            Assert.Equal("", outcome);
        }
        else
        {
            Assert.Contains("VER102", outcome, StringComparison.Ordinal);
        }
    }
}
