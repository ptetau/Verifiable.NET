using System.Reflection;
using Xunit;

namespace Verifiable.Architecture.Tests;

/// <summary>Shape rules: immutability of the kernel, sealed Roslyn components, and no accidental public API.</summary>
public sealed class ShapeTests
{
    private static readonly string[] RoslynComponentBases =
    [
        "Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer",
        "Microsoft.CodeAnalysis.CodeFixes.CodeFixProvider",
        "Microsoft.CodeAnalysis.Diagnostics.DiagnosticSuppressor",
    ];

    private static readonly string[] GeneratorInterfaces =
    [
        "Microsoft.CodeAnalysis.IIncrementalGenerator",
        "Microsoft.CodeAnalysis.ISourceGenerator",
    ];

    [Fact]
    public void Kernel_classes_are_static_or_sealed()
    {
        var open = ArchitectureModel.Get("Verifiable.Core").GetTypes()
            .Where(t => t.IsClass && !IsCompilerGenerated(t) && !t.IsSealed) // a static class is abstract and sealed in IL
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(open.Length == 0, "Classes in the trusted kernel must be static or sealed: " + string.Join(", ", open));
    }

    [Fact]
    public void Kernel_has_no_mutable_state()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var mutable = ArchitectureModel.Get("Verifiable.Core").GetTypes()
            .Where(t => !t.IsEnum && !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))
            .SelectMany(t => t.GetFields(all)
                    .Where(f => !f.IsInitOnly && !f.IsLiteral && !f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))
                    .Select(f => $"{t.FullName}.{f.Name} (field)")
                .Concat(t.GetProperties(all)
                    .Where(p => p.SetMethod is { } set && !IsInitOnly(set))
                    .Select(p => $"{t.FullName}.{p.Name} (settable property)")))
            .ToArray();
        Assert.True(mutable.Length == 0, "The trusted kernel must hold no mutable state: " + string.Join(", ", mutable));
    }

    [Fact]
    public void Roslyn_components_are_sealed()
    {
        var open = ArchitectureModel.Assemblies
            .SelectMany(SafeTypes)
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsSealed && IsRoslynComponent(t))
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(open.Length == 0, "Analyzers, code fixes, suppressors and generators must be sealed: " + string.Join(", ", open));
    }

    /// <summary>
    /// Nothing outside the compiler loads the analyzer-side assemblies, so their only public types are the Roslyn
    /// components themselves (analyzers, suppressors, code fixes, generators). Any other type is internal.
    /// </summary>
    [Theory]
    [InlineData("Verifiable.Analyzers")]
    [InlineData("Verifiable.Generators")]
    [InlineData("Verifiable.CodeFixes")]
    public void Analyzer_assemblies_expose_only_Roslyn_components(string assembly)
    {
        var extra = ArchitectureModel.Get(assembly).GetExportedTypes()
            .Where(t => !IsRoslynComponent(t))
            .Select(t => t.FullName ?? t.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(extra.Length == 0, $"Public types in {assembly} that are not Roslyn components: {string.Join(", ", extra)}. Make them internal.");
    }

    private static bool IsRoslynComponent(Type t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType)
        {
            if (RoslynComponentBases.Contains(b.FullName, StringComparer.Ordinal))
                return true;
        }

        return t.GetInterfaces().Any(i => GeneratorInterfaces.Contains(i.FullName, StringComparer.Ordinal));
    }

    private static Type[] SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null).ToArray()!; }
    }

    private static bool IsCompilerGenerated(Type t) =>
        t.Name.Contains('<', StringComparison.Ordinal) || t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false);

    private static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => string.Equals(m.FullName, "System.Runtime.CompilerServices.IsExternalInit", StringComparison.Ordinal));
}
