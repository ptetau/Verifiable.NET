using System;
using System.Collections.Immutable;

namespace Verifiable.Shared;

/// <summary>
/// The one list of Verifiable generator output that the analyzers do not prove (#332). Everything else a Verifiable
/// generator writes (<see cref="ProvedHintSuffixes"/>) is analysed and proved like code the project wrote: the gatekeeper and
/// the prover check it, a <c>[Verifiable]</c> member there that does not prove fails the build, and its <c>Checked</c>
/// entry (which other assemblies believe) is written only because the build proved it. A generator is not trusted to be
/// right; its output is checked.
/// <para>
/// An entry here is a reviewed decision, enforced by <c>GeneratedCodeExemptionTests</c>, which fails when the list changes
/// or a generator writes a file the list does not classify. Exempt code is never recorded as <c>Checked</c> for other
/// assemblies (<c>ContractMetadataGenerator.ForGeneratedSource</c>), and verified code relies on it only where the analyzer
/// models it by its meaning (<see cref="ExemptionKind.ConstrainedStructTemplate"/>) or where it is a <c>[PureAxiom]</c>.
/// </para>
/// </summary>
internal static class GeneratedCodeExemptions
{
    /// <summary>Why a kind of generator output is left out of proof.</summary>
    internal enum ExemptionKind
    {
        /// <summary>
        /// The fixed members <c>RefinedStructEmitter</c> writes for a <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c>
        /// struct. The prover models them by their meaning, not their bodies (<c>From</c> builds the value under
        /// <c>IsValid</c>, the widening and the relational operators read <c>Value</c>, the positional constructor requires
        /// <c>IsValid</c>), and their bodies use what verified code may not: the run-time guard throws
        /// (<c>__CheckValid</c>), <c>ReadUnchecked</c> reads through <c>Unsafe.Add</c>, the nested JSON converter calls
        /// System.Text.Json. Only names, the underlying type and the project's own <c>IsValid</c> (which is proved where it
        /// is written) vary. Other assemblies rely on these members through their <c>Generated</c> entries, never <c>Checked</c>.
        /// </summary>
        ConstrainedStructTemplate,

        /// <summary>
        /// Shell-side code at the boundary: the <c>[InboundPort]</c> DTOs, gates and ports (mutable DTOs, a list of
        /// violations, untrusted input) and the <c>[Effects]</c> dispatch (I/O through the shell, async). It is not proved,
        /// and verified code may not rely on it: a call from verified code is refused unless the member is a
        /// <c>[PureAxiom]</c> (the effect factories).
        /// </summary>
        Boundary,
    }

    /// <summary>One kind of generator output left out of proof: the end of its hint name, who writes it, and why.</summary>
    internal sealed class Exemption
    {
        public Exemption(string hintSuffix, string generator, ExemptionKind kind)
        {
            HintSuffix = hintSuffix;
            Generator = generator;
            Kind = kind;
        }

        /// <summary>The end of the hint name of the files of this kind.</summary>
        public string HintSuffix { get; }

        /// <summary>The generator that writes them.</summary>
        public string Generator { get; }

        /// <summary>Why they are not proved (see <see cref="ExemptionKind"/>).</summary>
        public ExemptionKind Kind { get; }
    }

    /// <summary>The exempt output, by the end of its hint name. Keep it short: each entry widens what is trusted.</summary>
    internal static readonly ImmutableArray<Exemption> Exempt =
    [
        new(".Refined.g.cs", "TypeAliasGenerator (RefinedStructEmitter)", ExemptionKind.ConstrainedStructTemplate),
        new(".TypeAlias.g.cs", "TypeAliasGenerator (RefinedStructEmitter)", ExemptionKind.ConstrainedStructTemplate),
        new(".InboundPort.g.cs", "InboundPortGenerator", ExemptionKind.Boundary),
        new(".Gate.g.cs", "InboundPortGenerator", ExemptionKind.Boundary),
        new(".Effects.g.cs", "EffectsGenerator", ExemptionKind.Boundary),
    ];

    /// <summary>
    /// Generator output that is proved like the project's own code: the <c>[MapTo]</c> projections, the
    /// <c>[EffectiveFrom]</c> dispatchers and the <c>[ValueTable]</c> lookups.
    /// </summary>
    internal static readonly ImmutableArray<string> ProvedHintSuffixes = [".MapTo.g.cs", ".Dated.g.cs", ".ValueTable.g.cs"];

    /// <summary>Generator output that holds only <c>[assembly: VerifiableContractMetadata]</c> entries, no code.</summary>
    internal const string MetadataHintSuffix = ".ContractMetadata.g.cs";

    /// <summary>The end of every hint name a Verifiable generator gives a file.</summary>
    internal static readonly ImmutableArray<string> AllHintSuffixes =
        [.. ExemptHintSuffixes(), .. ProvedHintSuffixes, MetadataHintSuffix];

    /// <summary>The exemption of the generator file at <paramref name="path"/>, by the end of its name, or null when it is proved.</summary>
    internal static Exemption? Find(string? path)
    {
        if (string.IsNullOrEmpty(path) || path!.EndsWith(MetadataHintSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var exemption in Exempt)
        {
            if (path.EndsWith(exemption.HintSuffix, StringComparison.Ordinal))
            {
                return exemption;
            }
        }

        return null;
    }

    private static ImmutableArray<string> ExemptHintSuffixes()
    {
        var builder = ImmutableArray.CreateBuilder<string>(Exempt.Length);
        foreach (var exemption in Exempt)
        {
            builder.Add(exemption.HintSuffix);
        }

        return builder.ToImmutable();
    }
}
