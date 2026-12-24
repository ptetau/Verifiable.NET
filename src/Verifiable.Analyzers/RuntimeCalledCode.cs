using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Code the runtime runs with no call in the source (#330): module initializers (in a project with <c>[Verifiable]</c>
/// code, or one recorded as a checked build), and the finalizers of <c>[Verifiable]</c> types. No call site can check it, so it is checked where it is declared.
/// </summary>
internal static class RuntimeCalledCode
{
    private const string TrustMarkAttribute = "Verifiable.Contracts.TrustedModuleInitializerAttribute";

    /// <summary>
    /// The module initializers of the types declared in source. By the attribute's name, as the compiler recognizes it
    /// (#250): it gives a type of this name the same meaning wherever it is declared.
    /// </summary>
    public static IEnumerable<IMethodSymbol> ModuleInitializers(Compilation compilation) =>
        SourceTypes(compilation.Assembly.GlobalNamespace)
            .SelectMany(t => t.GetMembers().OfType<IMethodSymbol>())
            .Where(m => m.GetAttributes().Any(a => string.Equals(
                a.AttributeClass?.ToDisplayString(), "System.Runtime.CompilerServices.ModuleInitializerAttribute", StringComparison.Ordinal)));

    /// <summary>
    /// Whether the module initializer <paramref name="method"/> is proved, or trusted by hand (<c>[PureAxiom]</c>, or an
    /// <c>[assembly: TrustedModuleInitializer]</c> that names it and says why). The one rule for both the error in this
    /// build and the <c>CheckedBuild</c> entry other assemblies read (<c>VerifiedBuildGenerator</c>).
    /// </summary>
    public static bool IsAccepted(Compilation compilation, IMethodSymbol method) =>
        IsProvedOrAxiom(Context(compilation), method) ||
        TrustMarks(compilation).Any(m => m.HasReason && string.Equals(m.Method, Name(method), StringComparison.Ordinal));

    // Only members and types declared in source are asked about, so no other assembly's record is read.
    private static TrustContext Context(Compilation compilation) =>
        TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);

    // An abstract or partial member with no code passes, as before (#363, tier 2); an extern one does not.
    private static bool IsProvedOrAxiom(TrustContext trust, ISymbol symbol) =>
        trust.Classify(symbol) switch
        {
            TrustClass.ProvedHere or TrustClass.CompilerWritten or TrustClass.Axiom => true,
            TrustClass.NoBody => IsInProvedScope(trust, symbol),
            TrustClass.ProvedElsewhere or TrustClass.ModelledFramework => false,
            TrustClass.UnlistedDotNet or TrustClass.Unrecorded or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };

    /// <summary>
    /// Whether <paramref name="symbol"/> is in the code this build proves, with a body or not: an abstract or unimplemented
    /// partial member counts, a native one does not.
    /// </summary>
    private static bool IsInProvedScope(TrustContext trust, ISymbol symbol) =>
        trust.Classify(symbol) switch
        {
            TrustClass.ProvedHere => true,
            TrustClass.NoBody => TrustClassifier.Resolve(symbol) is not IMethodSymbol method || !VerifiableSymbolHelpers.IsExternMethod(method),
            TrustClass.CompilerWritten or TrustClass.ProvedElsewhere or TrustClass.Axiom or TrustClass.ModelledFramework => false,
            TrustClass.UnlistedDotNet or TrustClass.Unrecorded or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };

    private static string Name(IMethodSymbol method) => method.ContainingType.ToDisplayString() + "." + method.Name;

    /// <summary>The <c>[assembly: TrustedModuleInitializer]</c> marks of <paramref name="compilation"/>.</summary>
    public static IEnumerable<(string Method, bool HasReason, SyntaxReference? At)> TrustMarks(Compilation compilation) =>
        compilation.Assembly.GetAttributes()
            .Where(a => string.Equals(CheckedCodeRules.ContractsName(a.AttributeClass), TrustMarkAttribute, StringComparison.Ordinal) &&
                        a.ConstructorArguments.Length == 2)
            .Select(a => (a.ConstructorArguments[0].Value as string ?? string.Empty,
                          !string.IsNullOrWhiteSpace(a.ConstructorArguments[1].Value as string),
                          a.ApplicationSyntaxReference));

    private static IEnumerable<INamedTypeSymbol> SourceTypes(INamespaceOrTypeSymbol container)
    {
        foreach (var member in container.GetMembers().OfType<INamespaceOrTypeSymbol>())
        {
            if (member is INamedTypeSymbol type)
            {
                if (!type.Locations.Any(l => l.IsInSource))
                {
                    continue;
                }

                yield return type;
            }

            foreach (var nested in SourceTypes(member))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Reports <c>VER006</c> for what runs with no call and is not checked, and for a trust mark that is wrong.</summary>
    public static void Report(CompilationAnalysisContext context)
    {
        var compilation = context.Compilation;
        var initializers = ModuleInitializers(compilation).ToList();
        ReportTrustMarks(context, initializers);

        var types = SourceTypes(compilation.Assembly.GlobalNamespace).ToList();
        var trust = Context(compilation);
        bool Proved(ISymbol symbol) => IsInProvedScope(trust, symbol);
        if (!types.Exists(t => Proved(t) || t.GetMembers().OfType<IMethodSymbol>().Any(m => !CheckedCodeRules.IsTrivialCompilerWritten(m) && Proved(m))) &&
            !RecordedAsChecked(compilation.Assembly))
        {
            return;
        }

        foreach (var method in initializers.Where(m => !IsAccepted(compilation, m)))
        {
            Report(context, "VER006_RuntimeCall", At(compilation, method), Name(method),
                "it is a module initializer that is not proved, and it runs before any other code of this assembly.");
        }

        foreach (var type in types.Where(t => t.TypeKind == TypeKind.Class && Proved(t)))
        {
            if (UncheckedFinalizer(compilation, type) is { } finalizer)
            {
                var declaring = finalizer.ContainingType;
                Report(context, "VER006_RuntimeCall", At(compilation, finalizer) ?? At(compilation, type),
                    $"{declaring.ToDisplayString()}.~{declaring.Name}",
                    $"it is a finalizer that is not proved, and it runs for every '{type.Name}' when the object is collected.");
            }
        }
    }

    /// <summary>
    /// Whether this build carries the positive <c>CheckedBuild</c> entry, which other assemblies believe.
    /// <c>VerifiedBuildGenerator</c> writes it without seeing what other generators add; only here, where the whole
    /// compilation is seen, can an initializer of theirs be refused.
    /// </summary>
    private static bool RecordedAsChecked(IAssemblySymbol assembly) => CheckedCodeRules.IsRecordBelieved(assembly);

    /// <summary>The first finalizer an object of <paramref name="type"/> runs (its own, or a base type's) that is not checked.</summary>
    private static IMethodSymbol? UncheckedFinalizer(Compilation compilation, INamedTypeSymbol type)
    {
        for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            var finalizer = current.GetMembers("Finalize").OfType<IMethodSymbol>()
                .FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0 && (m.MethodKind == MethodKind.Destructor || m.IsOverride));
            if (finalizer is null)
            {
                continue;
            }

            // A source finalizer is judged by its own marks; one of another assembly by what that assembly records.
            var isChecked = finalizer.DeclaringSyntaxReferences.Any(r => compilation.ContainsSyntaxTree(r.SyntaxTree))
                ? IsProvedOrAxiom(Context(compilation), finalizer)
                : CfgSsaLowerer.UncheckedCodeReason(compilation, finalizer) is null;
            if (!isChecked)
            {
                return finalizer;
            }
        }

        return null;
    }

    private static void ReportTrustMarks(CompilationAnalysisContext context, List<IMethodSymbol> initializers)
    {
        var names = initializers.Select(Name).ToImmutableHashSet(StringComparer.Ordinal);
        foreach (var (method, hasReason, at) in TrustMarks(context.Compilation))
        {
            var location = at is null ? null : Location.Create(at.SyntaxTree, at.Span);
            if (!names.Contains(method))
            {
                Report(context, "VER006_TrustMark", location, method, "names no module initializer of this project.");
            }
            else if (!hasReason)
            {
                Report(context, "VER006_TrustMark", location, method, "gives no reason.");
            }
        }
    }

    private static Location? At(Compilation compilation, ISymbol symbol) => VerifiableSymbolHelpers.DeclarationIn(symbol, compilation);

    // No location and not configurable: nothing in the file it is about (a pragma, [SuppressMessage], an
    // .editorconfig section, a generated-file marker) can hide it. The message names the file instead. An
    // [assembly: SuppressMessage] for VER006 still can, and VER110 reports that wherever it is written.
    private static void Report(CompilationAnalysisContext context, string fixKind, Location? location, string subject, string detail)
    {
        var line = location?.GetLineSpan();
        var where = line is { } span ? $" (at {System.IO.Path.GetFileName(span.Path)}:{(span.StartLinePosition.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)})" : string.Empty;
        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UncheckedRuntimeCall,
            Location.None,
            isCandidate: false,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", fixKind),
            subject,
            detail + where));
    }
}
