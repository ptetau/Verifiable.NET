using System.Reflection;
using Assembly = System.Reflection.Assembly;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;

namespace Verifiable.Architecture.Tests;

/// <summary>The Verifiable assemblies, loaded once for every architecture test.</summary>
internal static class ArchitectureModel
{
    /// <summary>Every shipped Verifiable assembly that holds code. Verifiable.Z3 holds no types (it packs the solver).</summary>
    public static readonly string[] AssemblyNames =
    [
        "Verifiable.Contracts",
        "Verifiable.Core",
        "Verifiable.Analyzers",
        "Verifiable.Generators",
        "Verifiable.CodeFixes",
        "Verifiable.Query",
        "Verifiable.Testing",
    ];

    public static readonly Assembly[] Assemblies = AssemblyNames.Select(Assembly.Load).ToArray();

    public static readonly ArchUnitNET.Domain.Architecture Loaded = new ArchLoader().LoadAssemblies(Assemblies).Build();

    public static Assembly Get(string name) => Assemblies.Single(a => string.Equals(a.GetName().Name, name, StringComparison.Ordinal));

    /// <summary>The Verifiable assemblies that <paramref name="name"/> references, by name, sorted.</summary>
    public static string[] VerifiableReferences(string name) =>
        Get(name).GetReferencedAssemblies()
            .Select(r => r.Name ?? "")
            .Where(r => r.StartsWith("Verifiable.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
}
