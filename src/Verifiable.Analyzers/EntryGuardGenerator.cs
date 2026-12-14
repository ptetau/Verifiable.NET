using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Writes the entry guards (#323): for each type with a member that calls <c>VerifiableEntry.&lt;Member&gt;(...)</c>, a
/// nested <c>VerifiableEntry</c> class whose guards check, in a build with <c>VerifiableRuntimeBoundaryChecks</c>, every
/// fact of the cage entry contract the member's proof assumes where it starts (<see cref="EntryGuardEmitter"/>).
/// </summary>
/// <remarks>
/// It ships in the analyzers' own assembly beside the prover, so the facts a guard checks are the ones the prover in the
/// same build assumes. <see cref="EntryGuardAnalyzer"/> writes each guard file again from what the analyzers see, and fails
/// the build (<c>VER009</c>) unless the file the compilation holds is exactly that: a guard another generator wrote or
/// changed, or one written from a compilation that differs from the proved one, does not count.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class EntryGuardGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var input = context.CompilationProvider.Combine(context.AnalyzerConfigOptionsProvider);
        context.RegisterSourceOutput(input, static (spc, pair) =>
        {
            var (compilation, options) = pair;
            foreach (var file in EntryGuardEmitter.Files(compilation, tree => CageEntryContract.SettingsFor(options, tree), spc.CancellationToken))
            {
                spc.AddSource(file.Hint, GeneratorOutputMarker.Stamp(file.Text));
            }
        });
    }
}
