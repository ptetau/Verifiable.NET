using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Tests.Soundness;

/// <summary>
/// Builds the <c>@library</c> assemblies of a corpus program, with the harness that the other cross-assembly tests
/// use (<see cref="AnalyzerTestHarness.LibraryCompilation"/>): a checked library runs the library generators, an
/// unchecked one runs none, as an assembly built without Verifiable is.
/// </summary>
internal static class CorpusLibraries
{
    /// <summary>The compilation of one library, after its generators (if it is checked) ran.</summary>
    public static Compilation Compile(CorpusLibrary library) =>
        AnalyzerTestHarness.LibraryCompilation(
            library.Source, library.Name, buildProperties: null,
            generators: library.IsChecked ? null : [],
            extraReferences: null);

    /// <summary>The emitted assembly of one library.</summary>
    public static byte[] Image(CorpusLibrary library)
    {
        using var ms = new MemoryStream();
        var emit = Compile(library).Emit(ms);
        if (!emit.Success)
        {
            throw new System.InvalidOperationException($"@library {library.Name} does not compile: " +
                string.Join("; ", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return ms.ToArray();
    }

    /// <summary>How the program is analyzed against the library: its emitted assembly, or its compilation.</summary>
    public static MetadataReference Reference(CorpusLibrary library) =>
        library.AsSource
            ? Compile(library).ToMetadataReference()
            : MetadataReference.CreateFromImage(Image(library));

    public static List<MetadataReference> References(IEnumerable<CorpusLibrary> libraries) => libraries.Select(Reference).ToList();

    /// <summary>The emitted assemblies of the libraries, or <see langword="null"/> (with the reason in <paramref name="errors"/>) if one does not compile.</summary>
    public static List<(string Name, byte[] Image)>? Images(IEnumerable<CorpusLibrary> libraries, List<string> errors)
    {
        try
        {
            return [.. libraries.Select(l => (l.Name, Image(l)))];
        }
        catch (InvalidOperationException ex)
        {
            errors.Add(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Loads the library assemblies into <paramref name="context"/>, which will answer the program's reference to each of
    /// them by name.
    /// </summary>
    public static void LoadInto(AssemblyLoadContext context, IEnumerable<(string Name, byte[] Image)> images)
    {
        var loaded = images.ToDictionary(l => l.Name, l => context.LoadFromStream(new MemoryStream(l.Image)), StringComparer.Ordinal);
        context.Resolving += (_, name) => name.Name is not null && loaded.TryGetValue(name.Name, out var library) ? library : null;
    }
}
