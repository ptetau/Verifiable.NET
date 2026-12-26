using Microsoft.CodeAnalysis;

namespace Verifiable.Generators;

internal static class GeneratorDescriptors
{
    private const string Category = "Verifiable.Generators";

    public static readonly DiagnosticDescriptor RefinedMustBeReadOnlyPartialRecordStruct = new(
        id: "VER201",
        title: "Invalid constrained struct target declaration",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor MissingOrInvalidIsValidMethod = new(
        id: "VER202",
        title: "Missing or invalid IsValid method on constrained type",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidMapToDeclaration = new(
        id: "VER203",
        title: "Invalid [MapTo] projection declaration",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ValueTableGap = new(
        id: "VER204",
        title: "Dated value table leaves a gap between date ranges",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ValueTableOverlap = new(
        id: "VER205",
        title: "Dated value table has overlapping date ranges",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidValueTable = new(
        id: "VER206",
        title: "Dated value table cannot be read",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidDatedRule = new(
        id: "VER207",
        title: "Invalid dated rule versions",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidEffects = new(
        id: "VER208",
        title: "Invalid effects declaration",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedPortParameter = new(
        id: "VER210",
        title: "Inbound port cannot carry a parameter",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// A precondition of a member other assemblies can call (a method, constructor or property accessor), a rule of a
    /// type they can construct, or the value of a computed property could not be written into the contract metadata
    /// (#101, #104). A warning, not an error: the uses from other assemblies that would need it are refused (VER006)
    /// whatever this is set to, so lowering it hides nothing a proof relies on.
    /// </summary>
    public static readonly DiagnosticDescriptor PreconditionNotExported = new(
        id: "VER211",
        title: "Precondition or type rule cannot be exported to other assemblies",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>
    /// A postcondition, or a rule of a type other assemblies cannot construct, could not be exported; callers in other
    /// assemblies simply cannot rely on it (#101, #104).
    /// </summary>
    public static readonly DiagnosticDescriptor PostconditionNotExported = new(
        id: "VER212",
        title: "Postcondition or type rule cannot be exported to other assemblies",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);
}
