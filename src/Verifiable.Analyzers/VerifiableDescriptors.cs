using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

internal static class VerifiableDescriptors
{
    private const string GatekeeperCategory = "Verifiable.Gatekeeper";
    private const string LinearCategory = "Verifiable.LinearTypes";
    private const string SmtCategory = "Verifiable.SMT";
    private const string SpecQualityCategory = "Verifiable.SpecQuality";
    private const string TraceabilityCategory = "Verifiable.Traceability";
    private const string OneAnswerCategory = "Verifiable.OneAnswer";

    /// <summary>
    /// The tags of <c>VER108</c> and <c>VER110</c> (#330): no setting or pragma (<c>NotConfigurable</c>) and no
    /// <c>[SuppressMessage]</c> (<c>Compiler</c>) applies. Both are needed: a <c>[SuppressMessage]</c> on a diagnostic that is
    /// only not configurable hides its text while the compiler still fails, or a rebuild passes on a stale assembly.
    /// </summary>
    private static readonly string[] Unhidable = [WellKnownDiagnosticTags.NotConfigurable, WellKnownDiagnosticTags.Compiler];

    public static readonly DiagnosticDescriptor HeapAliasingOrMutableState = new(
        id: "VER001",
        title: "Prohibited mutable state or heap aliasing in verifiable scope",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor MutableCollection = new(
        id: "VER002",
        title: "Prohibited mutable collection in verifiable scope",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UncheckedInitialization = new(
        id: "VER003",
        title: "Unchecked initialization of constrained type",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NondeterminismOrAmbientAuthority = new(
        id: "VER004",
        title: "Prohibited nondeterminism or ambient authority in verifiable scope",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DisallowedControlFlow = new(
        id: "VER005",
        title: "Prohibited control flow or exception in verifiable scope",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnverifiedCallOrDynamic = new(
        id: "VER006",
        title: "Unverified call or dynamic dispatch crosses verifiable boundary",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// <c>VER006</c> for code the runtime runs with no call (<c>RuntimeCalledCode</c>, #330). Not configurable: its file
    /// may be a generated one, where a bare <c>#pragma warning disable</c> is normal.
    /// </summary>
    public static readonly DiagnosticDescriptor UncheckedRuntimeCall = new(
        id: "VER006",
        title: "Unverified call or dynamic dispatch crosses verifiable boundary",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    public static readonly DiagnosticDescriptor LinearObligationViolation = new(
        id: "VER007",
        title: "Linear obligation token contract violated",
        messageFormat: "{0}",
        category: LinearCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UncheckedBoundaryCall = new(
        id: "VER008",
        title: "Unverified code bypasses inbound port or invariant boundary",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor EntryNotGuarded = new(
        id: "VER009",
        title: "The facts a proof assumes where a member starts are not checked at run time",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuleNotCheckedWhenBuilt = new(
        id: "VER010",
        title: "A type's rule is not checked when unproved code builds the value",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidContractExpression = new(
        id: "VER101",
        title: "Invalid or unsupported contract specification",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ProofObligationFailed = new(
        id: "VER102",
        title: "SMT verification obligation failed",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ContradictoryPremises = new(
        id: "VER105",
        title: "Contract premises contradict each other, so proofs would be vacuous",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor VacuityCheckUndecided = new(
        id: "VER106",
        title: "Z3 could not decide whether a method's premises can hold, so its proofs may be vacuous",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor HandWrittenContractMetadata = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "[VerifiableContractMetadata] is written only by the Verifiable generators; this one, written in source, would tell other assemblies what to believe about this one (#250)",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd, .. Unhidable]);

    /// <summary>
    /// <c>VER108</c> as <c>VerifiedBuildGenerator</c> reports it (#250): a file in the source at the path a Verifiable
    /// generator's output has. A generator sees no generator's output, so it was written by hand, to pass as generated
    /// code (which the analyzers leave out, and whose <c>[VerifiableContractMetadata]</c> they believe).
    /// </summary>
    public static readonly DiagnosticDescriptor FileAtGeneratorOutputPath = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "'{0}' is at the output path of a Verifiable generator, but no generator wrote it: a file written by hand that poses as generated code is not analyzed and may carry [VerifiableContractMetadata] other assemblies would believe (#250); move or rename it",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: Unhidable);

    /// <summary><c>VER108</c> for a hand-written file at the path of the Regex generator's output, whose bodies the prover does not read (#330).</summary>
    public static readonly DiagnosticDescriptor FileAtRegexGeneratorPath = new(
        id: "VER108",
        title: "A file poses as the Regex generator's output",
        messageFormat: "'{0}' is at the output path of the .NET Regex generator, but that generator did not write it: the prover would take a body in it for the generator's and not read it (#330); move or rename it",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: Unhidable);

    /// <summary>
    /// <c>VER108</c> as <c>VerifiedBuildGenerator</c> reports it (#250): an assembly built under the name of the
    /// <c>Verifiable.Contracts</c> library, whose types the analyzers give their meaning by that name. Its own
    /// <c>Spec</c>, <c>Result</c> or attributes would pass for the library's.
    /// </summary>
    public static readonly DiagnosticDescriptor AssemblyNamedLikeContracts = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "This assembly is named '{0}', the name of the Verifiable contracts library: the analyzers give the library's Spec, Result, Unit and attributes their meaning by that name, so this assembly's own types would pass for them (#250); rename the assembly",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: Unhidable);

    /// <summary>
    /// <c>VER108</c> as <c>ContractMetadataAuthorAnalyzer</c> reports it (#339): a <c>[TypeAlias]</c>/<c>[Refined]</c>
    /// struct with a part the Verifiable generator did not see, because another source generator added it. The generator
    /// decides from the parts it sees whether its template runs only its own code, and writes <c>[PureAxiom]</c>,
    /// <c>Generated</c> and <c>Equality</c> entries that other assemblies believe; an error keeps such a build from passing
    /// as checked (lowering it withholds <c>CheckedBuild</c>).
    /// </summary>
    public static readonly DiagnosticDescriptor ConstrainedStructPartNotSeenByGenerator = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "{0} (#339)",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: Unhidable);

    /// <summary>
    /// <c>VER108</c> (#348): an entry <c>ContractMetadataGenerator</c> wrote that the whole compilation does not give. That
    /// generator sees the project's source and no other generator's output; another generator's output can add a member
    /// or a constructor, or a type that changes what a name or an overload in the project's code binds to. The analyzer,
    /// which sees it all, recomputes the entries and reports each member whose entries differ. Other assemblies believe
    /// those entries; an error keeps such a build from passing as checked.
    /// </summary>
    public static readonly DiagnosticDescriptor ContractMetadataNotSeenByGenerator = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "The contract metadata the Verifiable generator wrote for '{0}' is not what the whole compilation gives ({1}): another source generator's output changes what the project's code means (a member, a constructor or a name it binds to), and other assemblies would rely on the generator's version; keep that generator from adding to or shadowing what the project's [Verifiable] code uses (#348)",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd, .. Unhidable]);

    /// <summary>
    /// <c>VER108</c> (#354, #355): a file at a Verifiable generator's output path that is not what the generator writes for
    /// the whole compilation. The analyzers replay the generators on the compilation without their output (what they saw,
    /// plus other generators' output): a file whose text differs was written from a view in which another generator's
    /// output did not change what it means, and a file none of them writes, or one whose path has an extra part (a hint
    /// name with <c>/</c>), was written by another generator to pass as theirs. The analyzers leave such files out of proof
    /// or prove them as the generator's, and other assemblies believe their entries; an error keeps the build from passing.
    /// </summary>
    public static readonly DiagnosticDescriptor GeneratorOutputNotReplayed = new(
        id: "VER108",
        title: "Contract metadata is written by hand",
        messageFormat: "The file '{0}' is at the output path of the Verifiable generator {1}, but {2}. The analyzers take that file for the generator's own, and other assemblies believe its entries, so it must be exactly what the generator writes for the whole compilation; keep other source generators from adding to or shadowing what the Verifiable generators use, and from writing files at their paths (#354, #355).",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd, .. Unhidable]);

    /// <summary>
    /// <c>VER109</c> (#306), reported by <c>VerifiedBuildGenerator</c> in the library's own build whenever it writes a
    /// withheld <c>CheckedBuild</c> entry: callers refuse every member of this assembly (<c>VER101</c> at each use) and
    /// nothing in this build would otherwise say so. A warning, so no existing build breaks.
    /// </summary>
    public static readonly DiagnosticDescriptor CheckedBuildWithheld = new(
        id: "VER109",
        title: "This build is not recorded as checked",
        messageFormat: "{0}",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>
    /// <c>VER110</c> (#358): a Verifiable diagnostic is suppressed or lowered somewhere in the compilation, also in a file
    /// another source generator added, which <c>VerifiedBuildGenerator</c> cannot see. Reported from the whole compilation
    /// and tagged <c>NotConfigurable</c> and <c>Compiler</c>, so no setting, pragma, <c>[SuppressMessage]</c> or diagnostic suppressor can hide it (#330); being an error, it
    /// keeps the build from producing an assembly that carries a positive <c>CheckedBuild</c> entry.
    /// </summary>
    public static readonly DiagnosticDescriptor VerifiableDiagnosticSuppressed = new(
        id: "VER110",
        title: "A Verifiable diagnostic is suppressed",
        messageFormat: "{0}. A build in which a Verifiable diagnostic can be hidden is not checked, whoever added the suppression (a generated file included); remove it (#358).",
        category: GatekeeperCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: null,
        helpLinkUri: null,
        WellKnownDiagnosticTags.CompilationEnd,
        WellKnownDiagnosticTags.NotConfigurable,
        WellKnownDiagnosticTags.Compiler);

    public static readonly DiagnosticDescriptor SmtSolverUnknown = new(
        id: "VER103",
        title: "SMT solver returned unknown or timed out",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor Z3SolverUnavailable = new(
        id: "VER104",
        title: "Z3 SMT solver executable not found",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor SpecTooComplex = new(
        id: "VER301",
        title: "Contract specification clause is overly complex",
        messageFormat: "{0}",
        category: SpecQualityCategory,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor MissingSpecExplanation = new(
        id: "VER302",
        title: "Contract specification is missing a plain-English 'because' explanation",
        messageFormat: "{0}",
        category: SpecQualityCategory,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnknownClause = new(
        id: "VER401",
        title: "Contract or type names a clause that is not in the clause manifest",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor UncoveredClause = new(
        id: "VER402",
        title: "Clause in the manifest has no contract or type in this project",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor MissingClause = new(
        id: "VER403",
        title: "Contract or constrained type has no clause ID",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor InvalidClause = new(
        id: "VER404",
        title: "Clause ID is not a usable constant string, or the clause manifest is malformed",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor InvalidMigration = new(
        id: "VER112",
        title: "Migration cannot be proved total",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor MigrationDropsUnnamedField = new(
        id: "VER113",
        title: "Migration drops a field without naming it",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor MigrationDropsListIsWrong = new(
        id: "VER114",
        title: "Migration Drops list names a field that is read or does not exist",
        messageFormat: "{0}",
        category: SmtCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor EffectsUnionNotClosed = new(
        id: "VER209",
        title: "Type derives from a closed effects union",
        messageFormat: "{0}",
        category: "Verifiable.Generators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor OpenContract = new(
        id: "VER410",
        title: "Contract allows more than one result",
        messageFormat: "{0}",
        category: OneAnswerCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor OneAnswerInconclusive = new(
        id: "VER411",
        title: "Could not decide whether the contract fixes one result",
        messageFormat: "{0}",
        category: OneAnswerCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor LockedContractChanged = new(
        id: "VER405",
        title: "A locked contract has changed",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor LockedMemberMissing = new(
        id: "VER406",
        title: "A locked member no longer exists",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor InvalidLockFile = new(
        id: "VER407",
        title: "The contract lock file is malformed",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);
    public static readonly DiagnosticDescriptor UnfilledHole = new(
        id: "VER408",
        title: "Spec.Hole marks a body that is not written yet",
        messageFormat: "{0}",
        category: TraceabilityCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static Diagnostic CreateScoped(
        DiagnosticDescriptor descriptor,
        Location location,
        bool isCandidate,
        ImmutableDictionary<string, string?>? properties = null,
        params object?[] args) =>
        CreateScopedWithContext(descriptor, location, isCandidate, properties, relatedLocation: null, relatedHeading: null, args);

    public static Diagnostic CreateScopedWithContext(
        DiagnosticDescriptor descriptor,
        Location location,
        bool isCandidate,
        ImmutableDictionary<string, string?>? properties,
        Location? relatedLocation,
        string? relatedHeading,
        params object?[] args)
    {
        var severity = isCandidate ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error;
        var warningLevel = isCandidate ? 1 : 0;
        var subject = args.Length > 0 ? args[0]?.ToString() ?? string.Empty : string.Empty;
        string? fixKind = null;
        properties?.TryGetValue("FixKind", out fixKind);

        var formatted = FormatGatekeeperOrFallback(
            descriptor.Id,
            location,
            subject,
            fixKind,
            relatedLocation,
            relatedHeading,
            args);

        var additionalLocations = relatedLocation is { } rel && rel != Location.None && rel.IsInSource
            ? new[] { rel }
            : null;

        return Diagnostic.Create(
            id: descriptor.Id,
            category: descriptor.Category,
            message: formatted,
            severity: severity,
            defaultSeverity: descriptor.DefaultSeverity,
            isEnabledByDefault: descriptor.IsEnabledByDefault,
            warningLevel: warningLevel,
            title: descriptor.Title,
            description: descriptor.Description,
            helpLink: descriptor.HelpLinkUri,
            location: location,
            additionalLocations: additionalLocations,
            customTags: descriptor.CustomTags,
            properties: properties);
    }

    private static string FormatGatekeeperOrFallback(
        string id,
        Location location,
        string subject,
        string? fixKind,
        Location? relatedLocation,
        string? relatedHeading,
        object?[] args)
    {
        return id switch
        {
            "VER001" => FormatVer001(location, subject, fixKind),
            "VER002" => FormatVer002(location, subject),
            "VER003" => FormatVer003(location, subject, fixKind),
            "VER004" => FormatVer004(location, subject, fixKind),
            "VER005" => FormatVer005(location, subject, fixKind),
            "VER006" when string.Equals(fixKind, OpenTypeRule.FixKind, StringComparison.Ordinal) => OpenTypeRule.Format(location, subject, args),
            "VER006" when string.Equals(fixKind, CheckedInterfaceRule.FixKind, StringComparison.Ordinal) => CheckedInterfaceRule.Format(location, args),
            "VER006" => FormatVer006(location, subject, fixKind, relatedLocation, relatedHeading,
                args.Length > 1 ? args[1]?.ToString() : null),
            "VER008" => FormatVer008(location, subject, fixKind, relatedLocation, relatedHeading,
                args.Length > 1 ? args[1]?.ToString() : null),
            _ => args.Length == 1 ? subject : string.Join(" ", args)
        };
    }

    private static string FormatVer008(
        Location location,
        string subject,
        string? fixKind,
        Location? relatedLocation,
        string? relatedHeading,
        string? secondary)
    {
        var (intro, spirit, fix) = fixKind switch
        {
            "VER008_UsePort" => (
                $"Unverified code calls `[InboundPort]` method `{subject}` directly instead of its generated boundary port `{secondary}`.",
                "Calling an `[InboundPort]` method directly skips the generated DTO validation, `[TypeAlias<T>]` checks, `[Invariant]` gates, and leading `Spec.Requires` checks.",
                $"Call `{secondary}` instead to marshal and validate untrusted inputs at the boundary."),
            "VER008_RequiresBypass" => (
                $"Unverified code calls `{subject}` directly, bypassing its `Spec.Requires` preconditions.",
                "Compile-time `Spec.Requires` contracts are only proved at verified call sites; unverified callers can violate them at run time unless marshaled at a boundary port. This holds for a `[PureAxiom]` or generated member too (such as `ReadUnchecked`, whose bounds check is its precondition).",
                "Expose this entry point with `[InboundPort]` and call the generated `*Port` wrapper, or invoke it from a `[Verifiable]` caller that satisfies its preconditions."),
            "VER008_EntryFacts" => (
                $"Unverified code passes values into verified `{subject}`, which assumes on entry that {secondary}, and nothing here guarantees it.",
                "The proof of a `[Verifiable]` member assumes the facts of the cage entry contract about every value that comes in: non-null references, declared enum members, non-default `[NonDefault]` arrays, and the rules of the parts of a value whose type is not built only by checked code. Verified callers prove them; unverified callers can break them at run time.",
                "Call it from `[Verifiable]` code, route the input through an `[InboundPort]` and its generated `*Port`, or pass a value that cannot break the fact (`new ...`, a literal, a declared enum member, or a non-null result of a verified member). No value unverified code makes meets a fact about the payload of a `Result` (not `Ok(new ...)`, nor what a verified member returns): only a `[Verifiable]` caller can pass one. Unverified code gets one there only through an `[InboundPort]`: its `*Port` takes the `Result` as a `RawResult` and checks the payload."),
            "VER008_Delegate" => (
                $"Unverified code makes a delegate from verified `{subject}`, which {secondary}.",
                "Whoever calls the delegate can pass any values, and nothing checks them against what the member assumes on entry.",
                "Make the delegate in `[Verifiable]` code, or call the member through an `[InboundPort]` and its generated `*Port`."),
            "VER008_AliasValueWrite" => (
                $"This writes `{subject}.Value`, which no `IsValid` check sees.",
                "`Value` is checked only when the constructor runs. A later write, also by the type's own constructor or `with`, can make a value that breaks the rule verified code assumes.",
                $"Make a new value with `new {subject}(...)`, `From(...)` or `TryFrom(...)`; a hand-written constructor passes the value to `: this(...)`."),
            "VER008_CheckedDefault" => (
                $"Verified code makes {secondary} of type `{subject}`, which holds a `default` alias value that no `IsValid` check saw.",
                "A `default` `[TypeAlias<T>]` / `[Refined<T>]` value skips its constructor, so it is refused even where the rule admits it.",
                "Make the value with `From(...)`, `TryFrom(...)` or the constructor, set every member that holds one, and give a fallback instead of `default`."),
            "VER008_DefaultValue" => (
                $"Unverified code makes {secondary} of type `{subject}`, and a `default` `{subject}` may break the rules verified code assumes of every `{subject}`.",
                "Verified code assumes every value of this type keeps its rules (`IsValid`, `[Invariant]`, declared enum members, non-null parts). A `default` value never went through the checks that make one.",
                $"Make each `{subject}` with its constructor, `TryFrom`/`*Gate.TryMarshal(...)` or a `[Verifiable]` factory, and give arrays an initializer."),
            "VER008_DefaultStorage" => (
                $"`{subject}`, of type `{secondary}`, can be read before anything sets it, so it holds a `default` `{secondary}`.",
                $"Verified code assumes every `{secondary}` keeps its rules, and a `default` one never went through the checks that make one.",
                "Give it an initializer, make it `required`, or set it in every constructor."),
            "VER008_InvariantBypass" => (
                $"Unverified code directly constructs or mutates `{subject}`, which declares `[Invariant]` rules.",
                "Records with `[Invariant]` attributes rely on verified construction or `[InboundPort]` gates; constructing or modifying them in unverified code does not enforce their invariants.",
                $"Use `{secondary}.TryMarshal(...)` or call a `[Verifiable]` factory / `[InboundPort]` instead."),
            _ => (
                $"Unverified code crosses into verified domain `{subject}` without an inbound boundary gate.",
                "Boundary gates ensure unverified inputs satisfy all domain preconditions and invariants before entering verified code.",
                "Route external inputs through a generated `[InboundPort]` wrapper or `*Gate.TryMarshal(...)`.")
        };

        return ElmDiagnosticFormatter.Format(
            "UNCHECKED BOUNDARY CALL",
            location,
            intro,
            spirit: spirit,
            fixHint: fix,
            relatedLocation: relatedLocation,
            relatedHeading: relatedHeading);
    }

    private static string FormatVer001(Location location, string subject, string? fixKind)
    {
        var (intro, spirit, fix) = fixKind switch
        {
            "VER001_MutableType" => (
                $"Inside a `[Verifiable]` scope, `{subject}` is a mutable reference type.",
                "Two references to the same mutable class can alias each other, making it impossible to prove locally what changed across a method call.",
                "Convert it to a `readonly record struct` or immutable `sealed record` with `init`-only properties."),
            "VER001_MutableStruct" => (
                $"Inside a `[Verifiable]` scope, `{subject}` is not marked `readonly`.",
                "Non-readonly structs can mutate fields in place (or trigger defensive copies), breaking value-equality reasoning.",
                "Mark the declaration `readonly struct` or `readonly record struct` and make all fields `readonly`."),
            "VER001_SettableProperty" => (
                $"Inside a `[Verifiable]` scope, `{subject}` has a mutable `set;` accessor.",
                "Settable properties allow state to change after construction, invalidating previously proved invariants.",
                "Change `set;` to `init;` and produce updated copies with `record with { ... }` expressions."),
            "VER001_MutableField" => (
                $"Inside a `[Verifiable]` scope, `{subject}` can be reassigned after construction.",
                "Mutable fields break local reasoning because any method with a reference could silently alter them.",
                "Mark the field `readonly` (or convert it to an `init`-only property on a `readonly record struct`)."),
            "VER001_RefOutParam" => (
                $"Inside a `[Verifiable]` scope, `{subject}` passes a mutable alias by reference.",
                "`ref` and `out` parameters allow two names to point at the same storage location, breaking local value proofs.",
                "Return multiple outputs as a value tuple `(T1, T2)` or a `readonly record struct` instead of using `ref`/`out`."),
            "VER001_MemberAssignment" => (
                $"Inside a `[Verifiable]` scope, `{subject}` mutates state in place.",
                "In-place property or field mutation invalidates value snapshots held elsewhere in the method.",
                "Return a new value using a non-destructive `with` expression (for example, `state = state with { Prop = newValue };`)."),
            "VER001_RefReturn" => (
                $"Inside a `[Verifiable]` scope, `{subject}` hands out an alias to existing storage.",
                "A `ref` return lets the caller read and write the storage it points at, so a write through it changes a value behind the prover's back.",
                "Return the value itself (no `ref`), and build updated copies with `with`."),
            "VER001_Unsafe" => (
                $"Inside a `[Verifiable]` scope, `{subject}` is unsafe code.",
                "Pointers, function pointers and `unsafe` blocks read and write memory directly, which the prover does not follow.",
                "Move the unsafe code to an `[Unverifiable]` shell and pass plain values into verified code."),
            "VER001_Event" => (
                $"Inside a `[Verifiable]` scope, `{subject}` is a field-like event: a hidden mutable delegate field.",
                "Subscribing to the event changes the object after construction, and a record's `Equals` compares the subscribers.",
                "Raise notifications from the outer shell: return the new state (or a list of what happened) from verified code instead."),
            "VER001_RefLocal" => (
                $"Inside a `[Verifiable]` scope, `{subject}` creates a mutable alias to existing storage.",
                "`ref` locals let writes through one variable silently alter another variable in the same scope.",
                "Bind a regular value local instead of `ref`, and compute a new value via `with`."),
            _ => (
                $"Inside a `[Verifiable]` scope, `{subject}` allows aliasing or in-place mutation.",
                "Two references to the same mutable object make it impossible to prove locally what changed across a method call.",
                "Use a `readonly record struct` or immutable `record` with `with` expressions instead of mutable heap state or ref/out aliasing.")
        };

        return ElmDiagnosticFormatter.Format("MUTABLE STATE", location, intro, spirit: spirit, fixHint: fix);
    }

    private static string FormatVer002(Location location, string subject)
    {
        var replacement = SuggestImmutableCollection(subject);
        var fix = replacement is not null
            ? $"Replace `{subject}` with `{replacement}` (from `System.Collections.Immutable`)."
            : "Replace with `ImmutableList<T>`, `ImmutableDictionary<K, V>`, `ImmutableHashSet<T>`, or `ImmutableArray<T>`.";

        return ElmDiagnosticFormatter.Format(
            "MUTABLE COLLECTION",
            location,
            $"Mutable collection `{subject}` cannot cross or live inside a `[Verifiable]` cage.",
            spirit: "Mutable lists, dictionaries, and arrays can be mutated through another reference after a contract or invariant check passes.",
            fixHint: fix);
    }

    private static string FormatVer003(Location location, string subject, string? fixKind)
    {
        var (intro, fix) = fixKind switch
        {
            "VER003_Default" => (
                $"Using `default({subject})` bypasses `{subject}`'s `[TypeAlias<T>]` / `[Invariant]` validation.",
                $"Construct `{subject}` through `{subject}.From(...)`, `{subject}.TryFrom(...)`, or an `[InboundPort]` gate instead of `default`."),
            "VER003_NewConstrained" => (
                $"Using parameterless `new {subject}()` bypasses `{subject}`'s `[TypeAlias<T>]` / `[Invariant]` validation.",
                $"Construct `{subject}` through `{subject}.From(...)`, `{subject}.TryFrom(...)`, or an `[InboundPort]` gate."),
            "VER003_NewInvariant" => (
                $"Using parameterless `new {subject}()` leaves `{subject}` zero-initialized without checking its `[Invariant]` rules.",
                $"Call `{subject}`'s parameterized constructor (or factory / `[InboundPort]` gate) with valid field values."),
            _ => (
                $"Using `default` or `new` on `{subject}` skips its `[TypeAlias<T>]` / `[Invariant]` validation.",
                $"Construct `{subject}` using `{subject}.From(...)`, `{subject}.TryFrom(...)`, or an `[InboundPort]` gate.")
        };

        return ElmDiagnosticFormatter.Format(
            "UNCHECKED INITIALIZATION",
            location,
            intro,
            spirit: "Unchecked struct defaults can smuggle an impossible value (like an empty ID or negative quantity) inside a verified cage.",
            fixHint: fix);
    }

    private static string FormatVer004(Location location, string subject, string? fixKind)
    {
        var (intro, fix) = ClassifyAmbientAuthority(subject, fixKind);
        return ElmDiagnosticFormatter.Format(
            "AMBIENT AUTHORITY",
            location,
            intro,
            spirit: "Verified code must always return the same output for the same inputs so Z3 proofs and GalaxyCheck replays remain 100% reproducible.",
            fixHint: fix);
    }

    private static string FormatVer005(Location location, string subject, string? fixKind)
    {
        var (intro, spirit, fix) = fixKind switch
        {
            "VER005_Throw" => (
                $"Throwing an exception (`{subject}`) is not allowed inside a `[Verifiable]` cage.",
                "Exceptions act as invisible, unchecked exit paths that bypass normal return types and postcondition reasoning.",
                "Return `Result<T, TError>.Fail(...)` (or a discriminated union) instead of throwing, and let the imperative shell handle failures."),
            "VER005_TryCatch" => (
                $"A `try`/`catch` block is not allowed inside a `[Verifiable]` cage.",
                "Exception handlers introduce non-local control flow that hides failure paths from straight-line proof verification.",
                "Return `Result<T, TError>` from pure verified logic and keep `try`/`catch` at the outer `[Unverifiable]` I/O shell."),
            "VER005_AsyncTask" => (
                $"Asynchronous `{subject}` cannot live directly inside a `[Verifiable]` cage.",
                "Async state machines interleave I/O suspension points with computation, breaking deterministic local reasoning.",
                "Split the pure calculation into a synchronous `[Verifiable]` helper and keep `async`/`await` in an outer imperative shell (Sandwich I/O)."),
            "VER005_Await" => (
                $"An `await` expression cannot appear inside a `[Verifiable]` cage.",
                "Awaiting asynchronous I/O suspends execution and introduces external nondeterminism mid-computation.",
                "Await your inputs first in the outer shell, pass immutable snapshots into a synchronous `[Verifiable]` method, then await the output side effects."),
            "VER005_Lock" => (
                $"A `lock` statement is not allowed inside a `[Verifiable]` cage.",
                "Locks imply shared mutable state and thread-interleaving schedules that cannot be verified locally.",
                "Read an immutable snapshot at the boundary, run the `[Verifiable]` transition on that value, and commit outside the cage."),
            "VER005_LocalFunction" => (
                $"The local function `{subject}` is not allowed inside a `[Verifiable]` cage.",
                "The prover does not look inside local functions: their bodies, loops and contracts would go unchecked, and their writes to captured variables would be lost.",
                "Make it a `static` method of the class (with its own `Spec.Requires`/`Spec.Ensures`) and pass what it needs as parameters."),
            "VER005_Goto" => (
                $"A `goto` statement is not allowed inside a `[Verifiable]` cage.",
                "Unstructured jumps obscure loop structure and make path-condition / termination proofs fragile.",
                "Replace `goto` with structured `if`/`else`, `switch`, early `return`, or a small helper method."),
            "VER005_UnannotatedLoop" => (
                $"This `{subject}` has no `Spec.LoopInvariant(...)` or `Spec.Decreases(...)` annotation.",
                "Without a loop invariant and termination measure, Z3 cannot inductively prove what holds after an arbitrary number of iterations or that the loop terminates.",
                "Add `Spec.LoopInvariant(...)` and `Spec.Decreases(...)` inside the loop body, or replace with a bounded `for` loop."),
            _ => (
                $"Control flow `{subject}` is not allowed inside a `[Verifiable]` cage.",
                "Hidden exceptions, async state machines, and unannotated loops break straight-line mathematical reasoning.",
                "Use bounded loops or `Spec.LoopInvariant`/`Spec.Decreases`, avoid async/lock/goto, and return `Result<T, TError>` instead of throwing exceptions.")
        };

        return ElmDiagnosticFormatter.Format("DISALLOWED CONTROL FLOW", location, intro, spirit: spirit, fixHint: fix);
    }

    private static string FormatVer006(
        Location location,
        string subject,
        string? fixKind,
        Location? relatedLocation,
        string? relatedHeading,
        string? detail = null)
    {
        var (intro, spirit, fix) = fixKind switch
        {
            "VER006_ContractNotExported" => (
                $"Call `{subject}` cannot be checked: its assembly could not export its preconditions ({detail ?? "no reason given"}).",
                "A call is proved against the callee's preconditions. When a precondition is missing from the callee assembly's contract metadata, the call would be proved against a weaker contract, so it is refused instead.",
                "In the callee's assembly, make the helpers its precondition uses public (or internal, with [InternalsVisibleTo] for this assembly), or write the condition inline; that build reports VER211 at each such precondition. Or move this call to an [Unverifiable] shell."),
            "VER006_RuleNotExported" => (
                $"`{subject}` cannot be checked: its assembly could not export the rules of the type ({detail ?? "no reason given"}).",
                "That assembly's methods assume every value of the type they receive keeps its rules (its `IsValid` or `[Invariant]`). A value made here could not be held to a rule the prover does not have, so making one is refused instead. Values received from that assembly can still be passed on.",
                "In the type's assembly, make the rule and the helpers it uses public (or internal, with [InternalsVisibleTo] for this assembly), or write it as one expression over public members; that build reports VER211 at the rule. Or make the value with one of that assembly's [Verifiable] methods, or move this code to an [Unverifiable] shell."),
            "VER006_PropertyNotExported" => (
                $"`{subject}` cannot be checked: its assembly could not export what using it requires ({detail ?? "no reason given"}).",
                "Reading or setting a property runs its accessor. When the accessor's precondition, or the property's value, is missing from the contract metadata, the access would be proved against less than the property really does, so it is refused instead.",
                "In the property's assembly, move an accessor precondition onto a method, and write a computed property as one expression over public members; that build reports VER211 there. Or move this code to an [Unverifiable] shell."),
            "VER006_CultureSensitiveParse" => (
                $"Call `{subject}` is culture-sensitive or may throw on invalid input, so it cannot be called inside a `[Verifiable]` cage.",
                "Locale-dependent parsing behaves differently across machines and throws exceptions on malformed strings.",
                "Verified code may call the integer `TryParse(s, CultureInfo.InvariantCulture, out var v)` (optionally with `NumberStyles.Integer`) and `bool.TryParse(s, out var v)`. Parse anything else at an `[InboundPort]` boundary or in an `[Unverifiable]` shell before passing typed values into verified code."),
            "VER006_Reflection" => (
                $"Reflection call `{subject}` crosses out of the verified closed world.",
                "Reflection inspects and invokes arbitrary runtime metadata that Z3 cannot reason about statically.",
                "Replace reflection with static generics, pattern matching, or move metadata inspection into an `[Unverifiable]` boundary."),
            "VER006_Dynamic" => (
                "`dynamic` dispatch crosses out of the verified closed world.",
                "Runtime dynamic binding defers method resolution and type checks until execution, making static proof impossible.",
                "Use the type itself, or a closed family of records, instead of `dynamic`."),
            "VER006_StaticConstructor" => (
                $"Reading `{subject}` first runs the static constructor (or the static initializers) of a type that is not `[Verifiable]`.",
                "That code runs once, on first use, and nothing has checked it: it may throw, read the clock or the environment, or change other state.",
                "Mark the type `[Verifiable]` so its static initialization is checked, make the member a `const`, or read it in an `[Unverifiable]` shell and pass the value in."),
            "VER006_Extern" => (
                $"The `extern` method `{subject}` (a `[DllImport]` P/Invoke or a runtime call) cannot live inside a `[Verifiable]` cage.",
                "An `extern` method runs native code the prover cannot see: it may read or change outside state, return a different value on each call, or fail to load.",
                "Move the native call to an `[Unverifiable]` shell and pass its result into verified code as a value, or mark it `[PureAxiom]` if it is a trusted pure primitive."),
            "VER006_DelegateType" => (
                $"A delegate type (`{subject}`) cannot be used as a parameter, field, property, return type or local in a `[Verifiable]` cage.",
                "A delegate holds code the prover cannot see, so nothing can be proved about what calling it does.",
                "Pass the data instead, call a concrete `[Verifiable]` method directly, or dispatch over a closed union / enum with `switch`."),
            "VER006_UnmodelledNumeric" => (
                $"The numeric type `{subject}` cannot be used in a `[Verifiable]` cage: the prover has no model of it.",
                "`BigInteger` is a library struct whose operators would otherwise be read as plain integer arithmetic, so a proof about it could be wrong.",
                "Use `int`, `long`, `uint`, `ulong`, `nint`, `nuint`, `Int128`, `UInt128` or `decimal` in verified code, and convert at an `[Unverifiable]` boundary."),
            "VER006_GhostCall" => (
                $"`{subject}` is a `[Ghost]` member, so verified code may use it only inside a contract, or call it as a lemma.",
                "A `[Ghost]` member exists for proofs. A lemma call is removed from the compiled code, so it costs nothing and cannot fail at run time; any other call would run proof-only code.",
                "Use it inside `Spec.Requires`, `Spec.Ensures` or `Spec.LoopInvariant`, or make it a lemma: a `static void` method of a `[Verifiable]` type marked `[Ghost, Conditional(\"VERIFIABLE_SPEC\")]`, whose fact is its `Spec.Ensures`."),
            "VER006_HiddenCall" => (
                $"`{subject}` runs here though no call to it is written: {detail ?? "the compiler calls it"}.",
                "The compiler adds calls the source does not show: the `Dispose()` of a `using`, the `ToString()` of a string concatenation, an `init` or `set` accessor, a constructor, the members a `foreach` calls, a `Deconstruct`. Each one runs code like a call written out, so a proof may rely on it only when that code was checked too (#250).",
                "Make that code `[Verifiable]` (a `[VerifiableCandidate]` member is not proved yet), seal the type so the member that runs is known, or move this code to an `[Unverifiable]` shell."),
            "VER006_RuntimeCall" => (
                $"`{subject}` runs with no call in the source: {detail}",
                "The runtime runs a module initializer before any other code of its assembly, and a finalizer on its own thread. No call site can check either one, and an exception from one stops a program whose methods were all proved (#330).",
                "Make the method `[Verifiable]` so that it is proved, or mark code you have checked yourself `[PureAxiom]`. For a module initializer you cannot edit, add `[assembly: TrustedModuleInitializer(\"Namespace.Type.Method\", \"why\")]`."),
            "VER006_TrustMark" => (
                $"`[assembly: TrustedModuleInitializer(\"{subject}\", ...)]` {detail}",
                "A trust mark takes the place of a proof, so it must name one method and say why it is safe.",
                "Name an existing module initializer as `Namespace.Type.Method` and give the reason, or remove the attribute."),
            "VER006_Delegate" => (
                "Invoking an opaque delegate crosses out of the verified closed world.",
                "Z3 cannot know what arbitrary side effects or return values an unanalyzed delegate might produce.",
                "Call a concrete `[Verifiable]` method directly, or dispatch over a closed union / enum with `switch`."),
            _ => (
                $"Call `{subject}` crosses out of the verified closed world.",
                "Z3 cannot prove invariants hold if a verified method calls unverified code whose behavior is unknown.",
                relatedLocation is { IsInSource: true }
                    ? $"Mark `{subject}` with `[Verifiable]` (if pure) or `[PureAxiom]` (if a trusted primitive), or move the I/O outside via Sandwich I/O splitting."
                    : "Mark the callee `[Verifiable]` or `[PureAxiom]`, or move the I/O outside via Sandwich I/O splitting.")
        };

        return ElmDiagnosticFormatter.Format(
            "UNVERIFIED CALL",
            location,
            intro,
            spirit: spirit,
            fixHint: fix,
            relatedLocation: relatedLocation,
            relatedHeading: relatedHeading);
    }

    internal static string? SuggestImmutableCollection(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
        var s = subject.Trim();

        if (s.EndsWith("[]", StringComparison.Ordinal) && s.Length > 2)
        {
            var elem = s.Substring(0, s.Length - 2);
            return $"ImmutableArray<{elem}>";
        }

        if (s.StartsWith("List<", StringComparison.Ordinal))
            return "ImmutableList" + s.Substring("List".Length);
        if (s.StartsWith("Dictionary<", StringComparison.Ordinal))
            return "ImmutableDictionary" + s.Substring("Dictionary".Length);
        if (s.StartsWith("HashSet<", StringComparison.Ordinal))
            return "ImmutableHashSet" + s.Substring("HashSet".Length);
        if (s.StartsWith("Queue<", StringComparison.Ordinal))
            return "ImmutableQueue" + s.Substring("Queue".Length);
        if (s.StartsWith("Stack<", StringComparison.Ordinal))
            return "ImmutableStack" + s.Substring("Stack".Length);
        if (s.StartsWith("SortedDictionary<", StringComparison.Ordinal))
            return "ImmutableSortedDictionary" + s.Substring("SortedDictionary".Length);
        if (s.StartsWith("SortedList<", StringComparison.Ordinal))
            return "ImmutableSortedDictionary" + s.Substring("SortedList".Length);
        if (s.StartsWith("SortedSet<", StringComparison.Ordinal))
            return "ImmutableSortedSet" + s.Substring("SortedSet".Length);
        if (s.StartsWith("LinkedList<", StringComparison.Ordinal))
            return "ImmutableList" + s.Substring("LinkedList".Length);

        return null;
    }

    private static (string Intro, string Fix) ClassifyAmbientAuthority(string subject, string? fixKind)
    {
        if (fixKind == "VER004_StaticField" || subject.Contains("static field"))
        {
            return (
                $"Mutable global state `{subject}` cannot live inside a `[Verifiable]` scope.",
                "Make the field `static readonly` / `const` if it is a constant, or pass the state explicitly as an immutable parameter.");
        }

        if (fixKind == "VER004_SharedState")
        {
            return (
                $"`{subject}` holds state shared between threads or set up on first use, so it cannot live inside a `[Verifiable]` scope.",
                "Keep locks, timers, `Lazy<T>`, `ThreadLocal<T>` and the like in the outer shell, and pass the values they hold into verified code.");
        }

        if (subject.IndexOf("DateTime", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("Stopwatch", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("Environment.TickCount", StringComparison.Ordinal) >= 0)
        {
            return (
                $"Clock read `{subject}` reads ambient wall-clock time inside a `[Verifiable]` scope.",
                "Hoist the timestamp into an explicit parameter such as `DateTimeOffset now` or `UnixTimestamp now` and pass it from the calling shell.");
        }

        if (subject.IndexOf("Guid.NewGuid", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("Guid.CreateVersion7", StringComparison.Ordinal) >= 0)
        {
            return (
                $"ID allocation `{subject}` generates a fresh nondeterministic value inside a `[Verifiable]` scope.",
                "Hoist the generated ID into an explicit parameter such as `Guid nextId` and allocate it once per item in the calling shell.");
        }

        if (subject.IndexOf("Random", StringComparison.Ordinal) >= 0)
        {
            return (
                $"Random source `{subject}` introduces nondeterminism inside a `[Verifiable]` scope.",
                "Sample the random value in the outer shell and pass it as an explicit deterministic parameter.");
        }

        if (subject.IndexOf("HttpClient", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("File", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("Console", StringComparison.Ordinal) >= 0 ||
            subject.IndexOf("Environment", StringComparison.Ordinal) >= 0)
        {
            return (
                $"External I/O or environment access `{subject}` cannot run inside a `[Verifiable]` scope.",
                "Read external I/O or environment values in an `[Unverifiable]` outer shell and pass immutable data into your `[Verifiable]` core (Sandwich I/O).");
        }

        return (
            $"Non-deterministic or ambient construct `{subject}` cannot be called inside a `[Verifiable]` scope.",
            "Hoist the time/ID/random value into an explicit parameter such as `DateTimeOffset now`, `UnixTimestamp now`, or `Guid nextId`.");
    }
}
