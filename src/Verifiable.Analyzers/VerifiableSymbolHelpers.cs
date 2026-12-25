using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

internal enum VerificationScope
{
    None = 0,
    Candidate = 1,
    Verifiable = 2
}

internal static class VerifiableSymbolHelpers
{
    public const string VerifiableAttr = "Verifiable.Contracts.VerifiableAttribute";
    public const string UnverifiableAttr = "Verifiable.Contracts.UnverifiableAttribute";
    public const string VerifiableCandidateAttr = "Verifiable.Contracts.VerifiableCandidateAttribute";
    public const string InvariantAttr = "Verifiable.Contracts.InvariantAttribute";
    public const string MustConsumeAttr = "Verifiable.Contracts.MustConsumeAttribute";
    public const string ConsumesObligationAttr = "Verifiable.Contracts.ConsumesObligationAttribute";
    public const string InboundPortAttr = "Verifiable.Contracts.InboundPortAttribute";
    public const string EffectsAttr = "Verifiable.Contracts.EffectsAttribute";
    public const string GhostAttr = "Verifiable.Contracts.GhostAttribute";
    public const string PureAxiomAttr = "Verifiable.Contracts.PureAxiomAttribute";
    public const string CheckedArithmeticAttr = "Verifiable.Contracts.CheckedArithmeticAttribute";
    public const string UncheckedArithmeticAttr = "Verifiable.Contracts.UncheckedArithmeticAttribute";
    public const string NonDefaultAttr = "Verifiable.Contracts.NonDefaultAttribute";
    public const string GeneratedCodeAttr = "System.CodeDom.Compiler.GeneratedCodeAttribute";
    public const string SpecTypeName = "Verifiable.Contracts.Spec";

    /// <summary>
    /// Whether <paramref name="symbol"/> has the attribute. An attribute of namespace <c>Verifiable.Contracts</c> counts only
    /// when the <c>Verifiable.Contracts</c> assembly declares it (#250): a look-alike declared in source or in another
    /// assembly is no <c>[Verifiable]</c>, <c>[Unverifiable]</c>, <c>[PureAxiom]</c>, <c>[Ghost]</c> or <c>[Invariant]</c>.
    /// </summary>
    public static bool HasAttribute(ISymbol symbol, string metadataFullName) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.BelievedAttributeName(a.AttributeClass), metadataFullName, StringComparison.Ordinal));

    public static bool IsSpecCall(IMethodSymbol method, string specMethodName) => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(method.ContainingType), SpecTypeName, StringComparison.Ordinal) && string.Equals(method.Name, specMethodName, StringComparison.Ordinal);

    /// <summary>True if <paramref name="call"/> binds to a <c>Verifiable.Contracts.Spec</c> method.</summary>
    public static bool BindsToSpec(SemanticModel model, InvocationExpressionSyntax call) =>
        model.SyntaxTree == call.SyntaxTree &&
        model.GetSymbolInfo(call).Symbol is IMethodSymbol { ContainingType: { } type } &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(type), SpecTypeName, StringComparison.Ordinal);

    /// <summary>
    /// True if this <c>Spec.Requires</c> / <c>Spec.RequiresWhen</c> call is a precondition: it sits in its member's
    /// leading contract block (see <see cref="LeadingContractBlock"/>).
    /// </summary>
    public static bool IsPrecondition(SemanticModel model, SyntaxNode call) =>
        call is InvocationExpressionSyntax inv &&
        LeadingContractBlock.Classify(inv, c => BindsToSpec(model, c), out _) == ContractPlacement.Leading;

    public static bool IsImmutableArrayType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named &&
        named.IsGenericType &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal);

    public static bool IsNonDefaultParameter(IParameterSymbol param, bool globalNonDefault) =>
        IsImmutableArrayType(param.Type) && (globalNonDefault || HasAttribute(param, NonDefaultAttr));

    public static bool IsNonDefaultReturn(IMethodSymbol method, bool globalNonDefault) =>
        IsImmutableArrayType(method.ReturnType) &&
        (globalNonDefault || method.GetReturnTypeAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), NonDefaultAttr, StringComparison.Ordinal)));

    public static bool IsNonDefaultMember(ISymbol member, INamedTypeSymbol? containingType, bool globalNonDefault)
    {
        var type = member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => null
        };
        if (!IsImmutableArrayType(type))
        {
            return false;
        }

        if (globalNonDefault || HasAttribute(member, NonDefaultAttr))
        {
            return true;
        }

        // Positional record parameters place [NonDefault] on the primary constructor parameter
        // (unless `[property: NonDefault]` was written explicitly).
        if (containingType is not null)
        {
            foreach (var ctor in containingType.InstanceConstructors)
            {
                foreach (var p in ctor.Parameters)
                {
                    if (string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase) &&
                        HasAttribute(p, NonDefaultAttr))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static bool IsConstrainedStruct(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        foreach (var attr in named.GetAttributes())
        {
            if (attr.AttributeClass is { IsGenericType: true } ac)
            {
                var defName = Verifiable.Shared.CheckedCodeRules.ContractsName(ac.ConstructedFrom);
                if (defName is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>")
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool HasInvariantOrRefinedContract(ITypeSymbol type)
    {
        if (IsConstrainedStruct(type))
        {
            return true;
        }

        for (var cur = type as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
        {
            if (HasAttribute(cur, InvariantAttr))
            {
                return true;
            }

            foreach (var member in cur.GetMembers())
            {
                if (member is IMethodSymbol or IPropertySymbol && HasAttribute(member, InvariantAttr))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool IsMustConsumeType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named && named.IsValueType && HasAttribute(named, MustConsumeAttr);

    /// <summary>
    /// Whether a value of <paramref name="type"/> is or holds a <c>[MustConsume]</c> token: the token type itself, or a
    /// type built from it, at any depth: <c>Nullable&lt;T&gt;</c>, tuples, arrays, and any generic type with a token in
    /// its type arguments (<c>Result&lt;Token, E&gt;</c>, <c>Task&lt;Token&gt;</c>, <c>List&lt;Token&gt;</c>, a user
    /// <c>Box&lt;Token&gt;</c>). Delegate types (<c>Func&lt;Token&gt;</c>) do not hold a token, they make or take one.
    /// </summary>
    public static bool ContainsMustConsumeElement(ITypeSymbol? type, out ITypeSymbol? foundType)
    {
        foundType = FindMustConsumeElement(type, depth: 0);
        return foundType is not null;
    }

    // Same cap as the type-argument walks in the SMT lowering (#319). A type is a finite tree, so this is only a guard
    // against a hostile or generated type: past it the walk refuses (#327), it never answers "holds no token".
    private const int MaxTypeWalkDepth = 64;

    private static ITypeSymbol? FindMustConsumeElement(ITypeSymbol? type, int depth)
    {
        if (type is null)
        {
            return null;
        }

        // Before the cap check: a token past the cap is still a token (#327).
        if (IsMustConsumeType(type))
        {
            return type;
        }

        if (depth > MaxTypeWalkDepth)
        {
            // The walk cannot look further: a type with something left to look into may hold a token (#327).
            return HasTypeLeftToWalk(type) ? type : null;
        }

        switch (type)
        {
            case IArrayTypeSymbol array:
                return FindMustConsumeElement(array.ElementType, depth + 1);
            case IPointerTypeSymbol pointer:
                return FindMustConsumeElement(pointer.PointedAtType, depth + 1);
            case INamedTypeSymbol named when named.TypeKind != TypeKind.Delegate:
                return FindInNamedType(named, depth);
            default:
                return null;
        }
    }

    private static ITypeSymbol? FindInNamedType(INamedTypeSymbol named, int depth)
    {
        if (named.IsTupleType)
        {
            return named.TupleElements
                .Select(elem => FindMustConsumeElement(elem.Type, depth + 1))
                .FirstOrDefault(found => found is not null);
        }

        for (var cur = named; cur is not null; cur = cur.ContainingType)
        {
            foreach (var arg in cur.TypeArguments)
            {
                if (FindMustConsumeElement(arg, depth + 1) is { } inArg)
                {
                    return inArg;
                }
            }
        }

        return null;
    }

    private static bool HasTypeArgumentsInChain(INamedTypeSymbol named)
    {
        for (var cur = named; cur is not null; cur = cur.ContainingType)
        {
            if (cur.TypeArguments.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTypeLeftToWalk(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol or IPointerTypeSymbol => true,
        INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named =>
            named.IsTupleType || HasTypeArgumentsInChain(named),
        _ => false,
    };

    /// <summary>
    /// A <c>[Ghost]</c> lemma (#203): a static void method of a <c>[Verifiable]</c> type, proved where it is declared, whose
    /// postconditions a call assumes once its preconditions hold. Called from code it must also be
    /// <c>[Conditional("VERIFIABLE_SPEC")]</c> (<paramref name="strippedAtRunTime"/>), so the compiler removes the call.
    /// A generic lemma (#228) is proved once for every type argument, a value of a type parameter being opaque there,
    /// and is instantiated at each call for the call's type arguments.
    /// </summary>
    public static bool IsGhostLemma(IMethodSymbol method, bool strippedAtRunTime)
    {
        method = method.ReducedFrom ?? method;
        if (method is not { MethodKind: MethodKind.Ordinary, IsStatic: true, ReturnsVoid: true } ||
            !HasAttribute(method, GhostAttr) || !IsProved(method) ||
            method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            return false;
        }

        // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
        return !strippedAtRunTime || method.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Diagnostics.ConditionalAttribute" &&
            a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is "VERIFIABLE_SPEC");
    }

    /// <summary>
    /// Whether the prover checks <paramref name="symbol"/> (<c>[Verifiable]</c>, directly or by an enclosing type or assembly).
    /// This is the only scope question code outside the gatekeeper may ask: <c>[VerifiableCandidate]</c> code is not proved,
    /// so nothing may trust it, exempt it or assume it holds (#334). Only the gatekeeper tells Candidate from None.
    /// </summary>
    public static bool IsProved(ISymbol symbol) => GetScope(symbol) == VerificationScope.Verifiable;

    /// <summary>
    /// Where <paramref name="symbol"/> is declared in <paramref name="compilation"/>, or null: the only location of a symbol a
    /// diagnostic of that compilation may point at. A symbol of a source reference is in another one's source, and reporting
    /// that location throws, which loses the diagnostic (#413).
    /// </summary>
    internal static Location? DeclarationIn(ISymbol symbol, Compilation compilation) =>
        symbol.Locations.FirstOrDefault(l => l.IsInSource && compilation.ContainsSyntaxTree(l.SourceTree));

    /// <summary>Whether <paramref name="symbol"/> resolves to <c>[VerifiableCandidate]</c> scope: not proved, warnings only. Only for diagnostics that candidate code is spared; never for trusting anything.</summary>
    public static bool IsCandidate(ISymbol symbol) => GetScope(symbol) == VerificationScope.Candidate;

    /// <summary>Whether <paramref name="symbol"/> or a symbol that contains it is marked <c>[VerifiableCandidate]</c> (or <c>[Unverifiable]</c>), whatever a nearer attribute says.</summary>
    public static bool IsMarkedUnprovedInChain(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, UnverifiableAttr) || HasAttribute(cur, VerifiableCandidateAttr))
            {
                return true;
            }
        }

        return false;
    }

    public static VerificationScope GetScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null; cur = cur.ContainingSymbol)
        {
            if (cur is INamespaceSymbol or IModuleSymbol)
            {
                break;
            }

            if (HasAttribute(cur, UnverifiableAttr) || HasAttribute(cur, EffectsAttr))
            {
                return VerificationScope.None;
            }

            if (HasAttribute(cur, VerifiableAttr))
            {
                return VerificationScope.Verifiable;
            }

            if (HasAttribute(cur, VerifiableCandidateAttr))
            {
                return VerificationScope.Candidate;
            }

            if (cur is IAssemblySymbol)
            {
                return VerificationScope.None;
            }
        }

        // `[assembly: Verifiable]` does not pull in code a tool marked `[GeneratedCode]` (the output of the Regex and
        // System.Text.Json generators, a test SDK's entry point): it stays unverified, so verified code cannot call it
        // (VER006) and nothing claims it was proved. `[Verifiable]` written on it or on a containing type still wins.
        if (IsMarkedGeneratedCode(symbol))
        {
            return VerificationScope.None;
        }

        if (symbol.ContainingAssembly is { } asm)
        {
            if (HasAttribute(asm, VerifiableAttr))
            {
                return VerificationScope.Verifiable;
            }

            if (HasAttribute(asm, VerifiableCandidateAttr))
            {
                return VerificationScope.Candidate;
            }
        }

        return VerificationScope.None;
    }

    /// <summary>Whether <paramref name="symbol"/> or a type that contains it carries <c>[GeneratedCode]</c>.</summary>
    public static bool IsMarkedGeneratedCode(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol and not IAssemblySymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, GeneratedCodeAttr))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the analyzers leave <paramref name="symbol"/> out of proof as generated code: every declaration of it is in
    /// Verifiable generator output that the one exempt list names (<see cref="Verifiable.Shared.GeneratedCodeExemptions"/>,
    /// #332), or it is a <c>[GeneratedRegex]</c> member, whose body the Regex generator writes (a hand-written body does not
    /// compile) and which the prover models as the regex. Other generator output (<c>[MapTo]</c>, <c>[EffectiveFrom]</c>,
    /// <c>[ValueTable]</c>) is proved like the project's code; a type with a part the project wrote is analysed too.
    /// </summary>
    public static bool IsExemptGeneratedCode(ISymbol symbol)
    {
        if (GeneratedExemption(symbol) is not null)
        {
            return true;
        }

        var target = symbol is IMethodSymbol { AssociatedSymbol: IPropertySymbol property } ? property : symbol;
        return TryGetGeneratedRegexAttribute(target, out _, out _);
    }

    /// <summary>
    /// The exemption (<see cref="Verifiable.Shared.GeneratedCodeExemptions"/>) of the generator output that declares
    /// <paramref name="symbol"/>: every declaration of it is in a stamped Verifiable generator file of one exempt kind.
    /// Null for a symbol with no source, one the project declares (in part), or one in generator output that is proved.
    /// </summary>
    internal static Verifiable.Shared.GeneratedCodeExemptions.Exemption? GeneratedExemption(ISymbol symbol)
    {
        Verifiable.Shared.GeneratedCodeExemptions.Exemption? found = null;
        foreach (var loc in symbol.Locations)
        {
            if (!loc.IsInSource)
            {
                continue;
            }

            if (!IsVerifiableGeneratorOutput(loc.SourceTree) ||
                Verifiable.Shared.GeneratedCodeExemptions.Find(loc.SourceTree?.FilePath) is not { } exemption ||
                found is not null && found.Kind != exemption.Kind)
            {
                return null;
            }

            found = exemption;
        }

        return found;
    }

    /// <summary>
    /// Whether <paramref name="tree"/> is the <c>RefinedStructEmitter</c>'s output for a <c>[TypeAlias&lt;T&gt;]</c> or
    /// <c>[Refined&lt;T&gt;]</c> struct (a stamped file of the exempt kind
    /// <see cref="Verifiable.Shared.GeneratedCodeExemptions.ExemptionKind.ConstrainedStructTemplate"/>): the members the
    /// prover models by their meaning are those declared there, never ones the project wrote, nor other generators' output.
    /// </summary>
    internal static bool IsConstrainedStructTemplateOutput(SyntaxTree? tree) =>
        tree is not null && IsVerifiableGeneratorOutput(tree) &&
        Verifiable.Shared.GeneratedCodeExemptions.Find(tree.FilePath) is { Kind: Verifiable.Shared.GeneratedCodeExemptions.ExemptionKind.ConstrainedStructTemplate };

    /// <summary>
    /// Whether <paramref name="member"/> of a <c>[TypeAlias&lt;T&gt;]</c> or <c>[Refined&lt;T&gt;]</c> struct is one of the
    /// fixed members the Verifiable generator writes for it (#305, #332), which the prover models by their meaning:
    /// in this compilation, it is declared only in that generator's output
    /// (<see cref="IsConstrainedStructTemplateOutput"/>); from metadata, its assembly records it as the generator's
    /// (<c>Generated</c>), believed only in a checked build. The attribute alone decides nothing: a member the project
    /// wrote, or one of an assembly built without the generators, is code like any other.
    /// </summary>
    internal static bool IsGeneratedConstrainedMember(IMethodSymbol member)
    {
        // The generator completes no generic type, nor one nested in a generic type: such a member is not its.
        if (member.ContainingType is not { } type || !IsConstrainedStruct(type))
        {
            return false;
        }

        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.IsGenericType)
            {
                return false;
            }
        }

        // A template member the template does not vouch for (a ToString that may throw, #343) is not the generator's
        // fixed template, wherever it is declared and whatever its assembly records.
        if (TemplateMemberReason(member) is not null)
        {
            return false;
        }

        if (!member.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            return member.DeclaringSyntaxReferences.All(r => IsConstrainedStructTemplateOutput(r.SyntaxTree)) &&
                ConstrainedTemplateUserCodeReason(type) is null;
        }

        return !member.Locations.Any(l => l.IsInSource) && Verifiable.Shared.CheckedCodeRules.IsRecordedGenerated(member);
    }

    /// <summary>
    /// Whether <paramref name="method"/> is a member of a constrained struct written by its generator that is not the fixed
    /// template (<see cref="IsGeneratedConstrainedMember"/>, #332): in this compilation, one in template output whose code
    /// runs other code; from metadata, a <c>[PureAxiom]</c> member its assembly does not record as the generator's.
    /// </summary>
    internal static bool IsUnprovedTemplateMember(IMethodSymbol method)
    {
        if (method.ContainingType is not { } type || !IsConstrainedStruct(type) || IsGeneratedConstrainedMember(method))
        {
            return false;
        }

        return GeneratedExemption(method) is { Kind: Verifiable.Shared.GeneratedCodeExemptions.ExemptionKind.ConstrainedStructTemplate } ||
            !method.Locations.Any(l => l.IsInSource) && HasAttribute(method, PureAxiomAttr);
    }

    /// <summary>
    /// Why <paramref name="member"/> of a constrained struct, though the generator writes it, is not one its template
    /// vouches for (<see cref="Verifiable.Shared.GeneratedCodeExemptions.UntrustedTemplateMemberReason"/>, #343), or null.
    /// </summary>
    internal static string? TemplateMemberReason(IMethodSymbol member) =>
        member.ContainingType is { } type && ConstrainedUnderlyingType(type) is { } underlying
            ? Verifiable.Shared.GeneratedCodeExemptions.UntrustedTemplateMemberReason(member, underlying)
            : null;

    private static readonly ConditionalWeakTable<INamedTypeSymbol, StrongBox<string?>> TemplateUserCodeReasons = new();

    /// <summary>
    /// For a constrained struct declared in this compilation: why code that is not the generator's template runs inside
    /// its template members (<see cref="Verifiable.Shared.GeneratedCodeExemptions.TemplateUserCodeReason"/>, #332), so
    /// that they are not modelled by their meaning, or null when none does. Its generator withholds the <c>Generated</c>
    /// entries and <c>[PureAxiom]</c> for the same reasons, so another assembly decides the same from metadata.
    /// </summary>
    internal static string? ConstrainedTemplateUserCodeReason(INamedTypeSymbol type) =>
        TemplateUserCodeReasons.GetValue(type, static t => new StrongBox<string?>(ComputeTemplateUserCodeReason(t))).Value;

    private static string? ComputeTemplateUserCodeReason(INamedTypeSymbol type) =>
        ConstrainedUnderlyingType(type) is { } underlying
            ? Verifiable.Shared.GeneratedCodeExemptions.UnseenPartsReason(type, IsConstrainedStructTemplateOutput) ??
              Verifiable.Shared.GeneratedCodeExemptions.TemplateUserCodeReason(type, underlying, IsConstrainedStructTemplateOutput, IsProved)
            : "it has no underlying type";

    /// <summary>The <c>T</c> of a <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c> struct, or null.</summary>
    internal static ITypeSymbol? ConstrainedUnderlyingType(INamedTypeSymbol type)
    {
        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } ac &&
                Verifiable.Shared.CheckedCodeRules.ContractsName(ac.ConstructedFrom) is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>")
            {
                return ac.TypeArguments[0];
            }
        }

        return null;
    }

    /// <summary>The name Roslyn gives the folder of the Verifiable generators' output: the generator assembly's name.</summary>
    internal const string GeneratorAssemblyName = "Verifiable.Generators";

    /// <summary>
    /// The Verifiable generators (the type names Roslyn gives the folders of their output, after
    /// <see cref="GeneratorAssemblyName"/> and a dot) and the ends of the hint names each gives its files
    /// (<see cref="Verifiable.Shared.GeneratedCodeExemptions"/>), each starting with a dot. The contract metadata generator
    /// writes one file, named in full. A file at any other generator's folder, or with another end, is not theirs (#355).
    /// </summary>
    internal static readonly System.Collections.Immutable.ImmutableArray<(string Generator, System.Collections.Immutable.ImmutableArray<string> HintEnds)> GeneratorHintEnds =
    [
        ("TypeAliasGenerator", [".Refined.g.cs", ".TypeAlias.g.cs"]),
        ("InboundPortGenerator", [".InboundPort.g.cs", ".Gate.g.cs"]),
        ("EffectsGenerator", [".Effects.g.cs"]),
        ("MapToGenerator", [".MapTo.g.cs"]),
        ("DatedRulesGenerator", [".Dated.g.cs", ".ValueTable.g.cs", ".Dated" + Verifiable.Shared.GeneratedCodeExemptions.MetadataHintSuffix, ".ValueTable" + Verifiable.Shared.GeneratedCodeExemptions.MetadataHintSuffix]),
        ("ContractMetadataGenerator", [Verifiable.Analyzers.GeneratorReplay.ContractMetadataGenerator.HintName]),
    ];

    /// <summary>
    /// Whether <paramref name="tree"/> is a file one of the Verifiable generators added to the compilation. Roslyn
    /// names a generated file <c>&lt;base&gt;/Verifiable.Generators/Verifiable.Generators.&lt;Generator&gt;/&lt;hint name&gt;</c>,
    /// and each generator's hint names end in a known suffix (<see cref="GeneratorHintEnds"/>). A path
    /// can be chosen by hand, so the file must also start with the marker the generators write
    /// (<see cref="GeneratorOutputMarker"/>), whose hash matches the file's own text (#146). Only such files are left out
    /// of analysis; any other file is analysed, even one named <c>*.g.cs</c>, headed <c>// &lt;auto-generated/&gt;</c>,
    /// placed at a generator's path, or copied from generated code and edited.
    /// The path and the marker only say what a file claims to be: another generator can add a file whose hint name has
    /// <c>/</c> in it, so that its path ends like this, and compute the marker. <c>ContractMetadataAuthorAnalyzer</c>
    /// replays the Verifiable generators and fails the build (<c>VER108</c>) unless every such file is exactly what they
    /// write, at the same root as the others (<see cref="GeneratorOutputReplay"/>, #355).
    /// </summary>
    public static bool IsVerifiableGeneratorOutput(SyntaxTree? tree)
    {
        if (tree is null || !HasVerifiableGeneratorPath(tree.FilePath))
        {
            return false;
        }

        return StampChecks.GetValue(tree, t => new StrongBox<bool>(GeneratorOutputMarker.HasValidStamp(t.GetText().ToString()))).Value;
    }

    private static readonly ConditionalWeakTable<SyntaxTree, StrongBox<bool>> StampChecks = new();

    /// <summary>Whether <paramref name="path"/> has the shape of a path Roslyn gives a Verifiable generator's file.</summary>
    internal static bool HasVerifiableGeneratorPath(string? path) => VerifiableGeneratorOf(path) is not null;

    /// <summary>
    /// The Verifiable generator (its type name, without the namespace) whose file <paramref name="path"/> is shaped like:
    /// <c>Verifiable.Generators/Verifiable.Generators.&lt;Generator&gt;/&lt;hint name&gt;</c> at its end, with a hint name
    /// that generator gives (<see cref="GeneratorHintEnds"/>). Null for any other path.
    /// </summary>
    internal static string? VerifiableGeneratorOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var parts = path!.Split('/', '\\');
        if (parts.Length < 3 || !string.Equals(parts[parts.Length - 3], GeneratorAssemblyName, StringComparison.Ordinal))
        {
            return null;
        }

        var file = parts[parts.Length - 1];
        foreach (var (generator, ends) in GeneratorHintEnds)
        {
            if (string.Equals(parts[parts.Length - 2], GeneratorAssemblyName + "." + generator, StringComparison.Ordinal) &&
                ends.Any(end => end[0] == '.' ? file.EndsWith(end, StringComparison.Ordinal) : string.Equals(file, end, StringComparison.Ordinal)))
            {
                return generator;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="tree"/> is the file <c>VerifiedBuildGenerator</c> (in the analyzers' assembly, or its
    /// bootstrap copy that proves Verifiable.Core) added:
    /// <c>&lt;base&gt;/Verifiable.Analyzers/Verifiable.Analyzers.VerifiedBuildGenerator/VerifiableCheckedBuild.g.cs</c>,
    /// with a valid marker.
    /// </summary>
    internal static bool IsVerifiedBuildOutput(SyntaxTree? tree)
    {
        if (tree is null)
        {
            return false;
        }

        var parts = tree.FilePath.Split('/', '\\');
        if (parts.Length < 3 ||
            !string.Equals(parts[parts.Length - 1], VerifiedBuildGenerator.HintName, StringComparison.Ordinal) ||
            !string.Equals(parts[parts.Length - 2], "Verifiable.Analyzers." + nameof(VerifiedBuildGenerator), StringComparison.Ordinal))
        {
            return false;
        }

        return parts[parts.Length - 3] is "Verifiable.Analyzers" or "Verifiable.Analyzers.Bootstrap" &&
            StampChecks.GetValue(tree, t => new StrongBox<bool>(GeneratorOutputMarker.HasValidStamp(t.GetText().ToString()))).Value;
    }

    /// <summary>
    /// Whether <paramref name="tree"/> has the path and the valid marker of a file <c>EntryGuardGenerator</c> (in the analyzers'
    /// assembly, or its bootstrap copy) adds, the entry guards of one type (#323):
    /// <c>&lt;base&gt;/Verifiable.Analyzers/Verifiable.Analyzers.EntryGuardGenerator/&lt;type&gt;.EntryGuard.g.cs</c>. That a file
    /// claims this is not enough to trust it: <c>EntryGuardAnalyzer</c> fails the build (<c>VER009</c>) unless its text is
    /// exactly what the generator writes for the compilation.
    /// </summary>
    internal static bool IsEntryGuardOutput(SyntaxTree? tree)
    {
        if (tree is null)
        {
            return false;
        }

        var parts = tree.FilePath.Split('/', '\\');
        if (parts.Length < 3 ||
            !parts[parts.Length - 1].EndsWith(EntryGuardEmitter.HintSuffix, StringComparison.Ordinal) ||
            !string.Equals(parts[parts.Length - 2], "Verifiable.Analyzers." + nameof(EntryGuardGenerator), StringComparison.Ordinal))
        {
            return false;
        }

        return parts[parts.Length - 3] is "Verifiable.Analyzers" or "Verifiable.Analyzers.Bootstrap" &&
            StampChecks.GetValue(tree, t => new StrongBox<bool>(GeneratorOutputMarker.HasValidStamp(t.GetText().ToString()))).Value;
    }

    /// <summary>Whether <paramref name="symbol"/> (or the member a lambda in it belongs to) is declared only in entry guard files (<see cref="IsEntryGuardOutput"/>).</summary>
    internal static bool IsEntryGuardCode(ISymbol? symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
        {
            if (cur is INamedTypeSymbol { Name: EntryGuardEmitter.ClassName } type)
            {
                return type.Locations.Length > 0 && type.Locations.All(l => l.IsInSource && IsEntryGuardOutput(l.SourceTree));
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="method"/> is a generated construction check (#366): <c>VerifiableEntry.Built</c>, which every build keeps.</summary>
    internal static bool IsConstructionCheck(IMethodSymbol method) =>
        string.Equals(method.Name, EntryGuardEmitter.BuiltName, StringComparison.Ordinal) && IsEntryGuardCode(method) &&
        !method.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "ConditionalAttribute", StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="call"/> is a construction check where it counts: the last statement of a constructor of the
    /// checked type, given <see langword="this"/>, in a body no <see langword="return"/> leaves before it.
    /// </summary>
    internal static bool IsPlacedConstructionCheck(IInvocationOperation call, SemanticModel? model) =>
        IsCheckOfThis(call) &&
        ConstructorEndingWith(call.Syntax) is { } constructor &&
        model?.GetDeclaredSymbol(constructor) is { IsStatic: false } declared &&
        SymbolEqualityComparer.Default.Equals(declared.ContainingType.OriginalDefinition, call.TargetMethod.ContainingType.ContainingType?.OriginalDefinition);

    private static bool IsCheckOfThis(IInvocationOperation call) =>
        IsConstructionCheck(call.TargetMethod) && call.Arguments.Length == 1 && call.Arguments[0].Value is IInstanceReferenceOperation;

    /// <summary>The constructor whose body <paramref name="call"/> is the last statement of, with no <see langword="return"/> before it.</summary>
    private static ConstructorDeclarationSyntax? ConstructorEndingWith(SyntaxNode call) =>
        call is InvocationExpressionSyntax
        {
            Parent: ExpressionStatementSyntax { Parent: BlockSyntax { Parent: ConstructorDeclarationSyntax constructor } body } statement,
        } &&
        body.Statements.Last() == statement &&
        !body.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>().Any()
            ? constructor
            : null;

    /// <summary>Whether the constructor <paramref name="ctor"/>, declared in <paramref name="compilation"/>, ends with its construction check.</summary>
    internal static bool EndsWithConstructionCheck(Compilation compilation, IMethodSymbol ctor) =>
        ctor.OriginalDefinition.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<ConstructorDeclarationSyntax>()
            .Any(c => c.Body?.Statements.LastOrDefault() is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } &&
                compilation.ContainsSyntaxTree(c.SyntaxTree) &&
                compilation.GetSemanticModel(c.SyntaxTree).GetOperation(invocation) is IInvocationOperation call &&
                IsPlacedConstructionCheck(call, compilation.GetSemanticModel(c.SyntaxTree)));

    /// <summary>
    /// Whether <paramref name="invocation"/> is the one call of entry guard code the prover and the obligation walk skip (#323):
    /// the first statement of a member's block body, given nothing but the member's receiver and parameters as they are, so
    /// skipping it skips no effect (<c>VER009</c> holds it to the guard generated for that member). A guard call anywhere else,
    /// or with any other argument, is not skipped: it is refused (<c>VER009</c>, and the prover).
    /// </summary>
    internal static bool IsLeadingEntryGuardCall(IInvocationOperation invocation) =>
        IsEntryGuardCode(invocation.TargetMethod) &&
        invocation.Syntax is InvocationExpressionSyntax syntax &&
        LeadingContractBlock.IsMemberLeadingEntryGuard(syntax) &&
        invocation.Arguments.All(IsPlainEntryArgument);

    private static bool IsPlainEntryArgument(IArgumentOperation argument) =>
        argument.ArgumentKind == ArgumentKind.Explicit &&
        argument.Value is IParameterReferenceOperation or IInstanceReferenceOperation;

    /// <summary>Whether <paramref name="symbol"/> is declared in a file the Verifiable generators added (see <see cref="IsVerifiableGeneratorOutput"/>).</summary>
    public static bool IsGeneratedByVerifiableGenerators(ISymbol symbol)
    {
        foreach (var loc in symbol.Locations)
        {
            if (loc.IsInSource && IsVerifiableGeneratorOutput(loc.SourceTree))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the compiler wrote <paramref name="symbol"/> (a record's <c>Equals</c>, <c>ToString</c>, <c>&lt;Clone&gt;$</c>,
    /// an accessor of a positional property, ...), so there is no user code in it to check. Only
    /// <see cref="ISymbol.IsImplicitlyDeclared"/> decides: a method someone wrote is checked whatever its name, so a
    /// hand-written <c>Equals</c>, <c>ToString</c> or <c>Deconstruct</c> on a record is proved like any other (#146).
    /// (The entry point of top-level statements, <c>&lt;Main&gt;$</c>, is not implicitly declared, so it is checked.)
    /// </summary>
    public static bool IsSynthesizedRecordMember(ISymbol symbol) => symbol.IsImplicitlyDeclared;

    public static bool IsMutableCollectionType(ITypeSymbol type, out string displayName)
    {
        if (type is IArrayTypeSymbol arr)
        {
            displayName = arr.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
            // these names is refused too, which is only stricter; .NET's own types are matched either way.
            var full = named.OriginalDefinition.ToDisplayString();
            if (full is
                "System.Collections.Generic.List<T>" or
                "System.Collections.Generic.Dictionary<TKey, TValue>" or
                "System.Collections.Generic.HashSet<T>" or
                "System.Collections.Generic.Queue<T>" or
                "System.Collections.Generic.Stack<T>" or
                "System.Collections.Generic.LinkedList<T>" or
                "System.Collections.Generic.SortedDictionary<TKey, TValue>" or
                "System.Collections.Generic.SortedList<TKey, TValue>" or
                "System.Collections.Generic.SortedSet<T>" or
                // Interfaces with mutators, buffers and views that write through (#146).
                "System.Collections.Generic.IList<T>" or
                "System.Collections.Generic.ICollection<T>" or
                "System.Collections.Generic.IDictionary<TKey, TValue>" or
                "System.Collections.Generic.ISet<T>" or
                "System.Collections.Generic.PriorityQueue<TElement, TPriority>" or
                "System.Collections.ObjectModel.Collection<T>" or
                "System.Collections.ObjectModel.ObservableCollection<T>" or
                "System.Collections.ArrayList" or
                "System.Collections.Hashtable" or
                "System.Collections.BitArray" or
                "System.Collections.Queue" or
                "System.Collections.Stack" or
                "System.Collections.SortedList" or
                "System.Collections.IList" or
                "System.Collections.IDictionary" or
                "System.Span<T>" or
                "System.Memory<T>" or
                "System.Text.StringBuilder" ||
                named.ContainingNamespace?.ToDisplayString() == "System.Collections.Concurrent")
            {
                displayName = named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="type"/> holds state shared with other threads or set up on first use: <c>Lazy&lt;T&gt;</c>
    /// (runs its factory once, whenever first read), <c>ThreadLocal&lt;T&gt;</c>, <c>AsyncLocal&lt;T&gt;</c> and the other
    /// <c>System.Threading</c> and <c>System.Threading.Channels</c> types (locks, timers, signals, channels) (#146).
    /// </summary>
    public static bool IsSharedStateType(ITypeSymbol? type, out string displayName)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (type is INamedTypeSymbol named)
        {
            // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
            // these names is refused too, which is only stricter; .NET's own types are matched either way.
            var ns = named.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            var full = named.OriginalDefinition.ToDisplayString();
            if (full is "System.Lazy<T>" or "System.Lazy<T, TMetadata>" ||
                ns is "System.Threading" or "System.Threading.Channels")
            {
                displayName = named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    /// <summary>A pointer or function pointer (<c>int*</c>, <c>delegate*&lt;int, int&gt;</c>): memory the prover cannot follow.</summary>
    public static bool IsUnsafeType(ITypeSymbol? type) =>
        type is IPointerTypeSymbol or IFunctionPointerTypeSymbol ||
        type is IArrayTypeSymbol { ElementType: var element } && IsUnsafeType(element);

    /// <summary>
    /// The first operation in <paramref name="root"/> (an argument of a <c>Spec.*</c> call or a <c>[Ghost]</c> lemma call,
    /// lambdas included) that changes state, or null (#266). The compiler removes the conditional ones with their arguments,
    /// and a specification is read as a fact, not run, so its arguments must change nothing: an assignment of any form
    /// (simple, compound, <c>??=</c>, deconstruction), <c>++</c>/<c>--</c>, an <c>out var</c> declaration, a <see langword="ref"/> or
    /// <see langword="out"/> argument, or a call that is not known to be pure (<see cref="IsEffectfulCall"/>). <paramref name="root"/> must be from the
    /// operation tree as written, not from a control-flow graph, where <c>i ??= 1</c> becomes branches and captures.
    /// </summary>
    public static IOperation? FirstStateChange(IOperation root) =>
        root.DescendantsAndSelf().FirstOrDefault(op => op switch
        {
            // A member initializer of the object being built (`new R { X = 1 }`, `r with { X = 1 }`, `new { X = 1 }`)
            // sets a field of a new value: nothing that exists changes.
            IAssignmentOperation assignment when InitializesNewObject(assignment) => false,
            IAssignmentOperation or ICoalesceAssignmentOperation or IIncrementOrDecrementOperation or IDeclarationExpressionOperation => true,
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } => true,
            IInvocationOperation call => !string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(call.TargetMethod.ContainingType), SpecTypeName, StringComparison.Ordinal) && IsEffectfulCall(call.TargetMethod),
            _ => false,
        });

    private static bool InitializesNewObject(IAssignmentOperation assignment) =>
        assignment.Parent is IObjectOrCollectionInitializerOperation or IAnonymousObjectCreationOperation &&
        assignment.Target is IMemberReferenceOperation { Instance: null or IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } };

    /// <summary>
    /// A call that is not known to be pure: a <see langword="void"/> method (it is called for what it does), or one marked
    /// <c>[Unverifiable]</c> or <c>[Effects]</c> (it, or a type it is in). Any other call a contract may make is checked
    /// by the gatekeeper's rules for specifications.
    /// </summary>
    private static bool IsEffectfulCall(IMethodSymbol method)
    {
        method = method.ReducedFrom ?? method;
        if (method.ReturnsVoid)
        {
            return true;
        }

        for (ISymbol? cur = method; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, UnverifiableAttr) || HasAttribute(cur, EffectsAttr))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="member"/> (a property, indexer, event, method or constructor, or an accessor of one) is
    /// declared <see langword="partial"/> (#252). A use binds to the defining declaration, which has no body: <c>int X { get; init; }</c>
    /// looks like an auto-property, while the implementing declaration (<c>get =&gt; 7; init { }</c>) is the code that
    /// runs. Whatever is decided from the shape of the declaration (stored or computed, assignable by storing the value)
    /// must not be decided from the defining part. Decided from the syntax, because the Roslyn this analyzer is built
    /// against predates partial properties (<c>IPropertySymbol.PartialImplementationPart</c>).
    /// </summary>
    public static bool IsPartialMember(ISymbol member) => Verifiable.Shared.CheckedCodeRules.IsPartialMember(member);

    /// <summary>
    /// The implementing declaration of a partial method that <paramref name="method"/> (a call's target, which binds to
    /// the defining declaration) stands for, or null when it is not a partial definition with an implementation. Its
    /// body, contract and parameters are the ones that run and are proved; the defining part has none.
    /// </summary>
    public static IMethodSymbol? PartialImplementation(IMethodSymbol method)
    {
        var impl = method.PartialImplementationPart ?? method.OriginalDefinition.PartialImplementationPart;
        return impl is null || SymbolEqualityComparer.Default.Equals(impl, method) ? null : impl;
    }

    /// <summary>
    /// True for a call target that is a partial method with no implementing declaration: the compiler removes every call
    /// of it, the evaluation of its arguments included (<c>Log(i++)</c> leaves <c>i</c> as it was).
    /// </summary>
    public static bool IsUnimplementedPartialMethod(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary &&
        method.OriginalDefinition is { IsPartialDefinition: true, PartialImplementationPart: null };

    /// <summary>
    /// The declarations of <paramref name="method"/>'s code: its own, and for a partial definition the implementing
    /// declaration's too, which holds the body and the contract.
    /// </summary>
    public static IEnumerable<SyntaxReference> CodeSyntaxReferences(IMethodSymbol method) =>
        PartialImplementation(method) is { } impl
            ? method.DeclaringSyntaxReferences.Concat(impl.DeclaringSyntaxReferences)
            : method.DeclaringSyntaxReferences;

    public const string GeneratedRegexAttr = "System.Text.RegularExpressions.GeneratedRegexAttribute";

    public static bool TryGetGeneratedRegexAttribute(ISymbol symbol, out string pattern, out int options)
    {
        if (TryGetGeneratedRegexAttributeDirect(symbol, out pattern, out options))
        {
            return true;
        }

        // For partial methods, the attribute may be on the defining or implementing part.
        if (symbol is IMethodSymbol m)
        {
            if (m.PartialDefinitionPart is not null && !SymbolEqualityComparer.Default.Equals(m.PartialDefinitionPart, m) &&
                TryGetGeneratedRegexAttributeDirect(m.PartialDefinitionPart, out pattern, out options))
            {
                return true;
            }
            if (m.PartialImplementationPart is not null && !SymbolEqualityComparer.Default.Equals(m.PartialImplementationPart, m) &&
                TryGetGeneratedRegexAttributeDirect(m.PartialImplementationPart, out pattern, out options))
            {
                return true;
            }
        }

        pattern = string.Empty;
        options = 0;
        return false;
    }

    /// <summary>
    /// The <c>matchTimeoutMilliseconds</c> a <c>[GeneratedRegex]</c> member was given, when it is not infinite (-1). A
    /// finite timeout lets <c>IsMatch</c> throw <c>RegexMatchTimeoutException</c>, which the regex model does not
    /// represent, so the caller must reject it.
    /// </summary>
    public static bool HasFiniteGeneratedRegexTimeout(ISymbol symbol, out int timeoutMs)
    {
        timeoutMs = -1;
        var candidates = new List<ISymbol> { symbol };
        if (symbol is IMethodSymbol m)
        {
            if (m.PartialDefinitionPart is not null) candidates.Add(m.PartialDefinitionPart);
            if (m.PartialImplementationPart is not null) candidates.Add(m.PartialImplementationPart);
        }

        foreach (var candidate in candidates)
        {
            foreach (var attr in candidate.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != GeneratedRegexAttr || attr.AttributeConstructor is null) continue;
                var parameters = attr.AttributeConstructor.Parameters;
                for (var i = 0; i < parameters.Length && i < attr.ConstructorArguments.Length; i++)
                {
                    if (parameters[i].Name == "matchTimeoutMilliseconds" && attr.ConstructorArguments[i].Value is int ms && ms != -1)
                    {
                        timeoutMs = ms;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool TryGetGeneratedRegexAttributeDirect(ISymbol symbol, out string pattern, out int options)
    {
        pattern = string.Empty;
        options = 0;

        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == GeneratedRegexAttr &&
                attr.ConstructorArguments.Length >= 1 &&
                attr.ConstructorArguments[0].Value is string pat)
            {
                pattern = pat;
                if (attr.ConstructorArguments.Length >= 2 && attr.ConstructorArguments[1].Value is not null)
                {
                    options = Convert.ToInt32(attr.ConstructorArguments[1].Value);
                }
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <c>new T(...)</c> of a framework type is a construction the prover models (#131): the manifest
    /// (<see cref="Bcl.BclManifest"/>) lists the constructor, or for <c>new S()</c> of a struct with no constructor of its own
    /// the struct's default construction. Any other framework constructor may throw or compute a value the prover does not
    /// know (<c>new string('a', 3)</c>, <c>new Guid(s)</c>, <c>new decimal(n)</c>), so it is refused. A type outside the
    /// framework is not judged here. The argument gates (constant dates) are the caller's to check: the gatekeeper uses
    /// <see cref="IsModelledFrameworkConstruction(Microsoft.CodeAnalysis.Operations.IObjectCreationOperation)"/>, the lowerer checks its constants itself.
    /// </summary>
    public static bool IsModelledFrameworkConstruction(ITypeSymbol type, IMethodSymbol? ctor) =>
        !IsFrameworkConstruction(type, ctor, out var entry) || entry is not null;

    /// <summary>
    /// <see cref="IsModelledFrameworkConstruction(ITypeSymbol, IMethodSymbol?)"/> with the entry's argument gate checked at
    /// <paramref name="creation"/> (<c>new DateOnly(2024, 2, 30)</c> is not a valid constant date).
    /// </summary>
    public static bool IsModelledFrameworkConstruction(Microsoft.CodeAnalysis.Operations.IObjectCreationOperation creation)
    {
        if (creation.Type is not { } type)
        {
            return true;
        }

        return !IsFrameworkConstruction(type, creation.Constructor, out var entry) ||
               (entry is not null && Bcl.BclTrust.GateHolds(entry, creation));
    }

    /// <summary>Whether <paramref name="type"/> is a framework type (from metadata), with the manifest entry of the construction, or null.</summary>
    private static bool IsFrameworkConstruction(ITypeSymbol type, IMethodSymbol? ctor, out Bcl.BclEntry? entry)
    {
        entry = null;
        if (!IsFrameworkType(type) || !type.OriginalDefinition.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            return false;
        }

        var key = ctor is null || (type.IsValueType && ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 0)
            ? (type is INamedTypeSymbol named ? Bcl.BclManifest.KeyOfDefaultConstruction(named) : null)
            : Bcl.BclManifest.KeyOf(ctor);
        if (key is not null && Bcl.BclManifest.TryGet(key, out var found) && Bcl.BclTrust.UseAllows(found.Use, Bcl.BclUse.Code))
        {
            entry = found;
        }

        return true;
    }

    /// <summary><c>new ValueTuple&lt;T1, ..., Tn&gt;(item1, ..., itemn)</c> with up to seven items: it stores each argument in its field.</summary>
    public static bool IsModelledTupleConstructor(ITypeSymbol type, IMethodSymbol ctor) =>
        type is INamedTypeSymbol { IsTupleType: true } tuple &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkNamespace(tuple), "System", StringComparison.Ordinal) && string.Equals(tuple.Name, "ValueTuple", StringComparison.Ordinal) &&
        tuple.TupleElements.Length == ctor.Parameters.Length && ctor.Parameters.Length <= 7 &&
        ctor.Parameters.Select((p, i) => p.Name == "item" + (i + 1) && tuple.TupleElements[i].CorrespondingTupleField?.Name == "Item" + (i + 1)).All(ok => ok);

    /// <summary>
    /// Framework members that have no model of their own but cannot throw and return a value of their type for every
    /// argument, listed by documentation ID (#131). A call to one is a fresh value of its return type (sound, but nothing
    /// is known about it). Every other framework member without a model is refused by the prover (VER101).
    /// </summary>
    private static readonly HashSet<string> TotalUnmodelledFrameworkMembers = new(StringComparer.Ordinal)
    {
        "M:System.Object.#ctor",
        // The parameterless ToString() of the unsigned integer types (#356): it never reads the current culture, so no
        // CultureInfo (a subclass whose NumberFormat throws or returns null included) can make it throw. The signed integers,
        // the floating point types, decimal, Half and BigInteger do read it, and stay refused.
        "M:System.Byte.ToString",
        "M:System.UInt16.ToString",
        "M:System.UInt32.ToString",
        "M:System.UInt64.ToString",
        "M:System.UIntPtr.ToString",
        "M:System.UInt128.ToString",
        // The parameterless GetHashCode() of the basic value types (#391): total, an unknown int.
        "M:System.SByte.GetHashCode",
        "M:System.Byte.GetHashCode",
        "M:System.Int16.GetHashCode",
        "M:System.UInt16.GetHashCode",
        "M:System.Int32.GetHashCode",
        "M:System.UInt32.GetHashCode",
        "M:System.Int64.GetHashCode",
        "M:System.UInt64.GetHashCode",
        "M:System.IntPtr.GetHashCode",
        "M:System.UIntPtr.GetHashCode",
        "M:System.Int128.GetHashCode",
        "M:System.UInt128.GetHashCode",
        "M:System.Single.GetHashCode",
        "M:System.Double.GetHashCode",
        "M:System.Decimal.GetHashCode",
        "M:System.Half.GetHashCode",
        "M:System.Boolean.GetHashCode",
        "M:System.Char.GetHashCode",
        "M:System.DateOnly.GetHashCode",
        "M:System.TimeOnly.GetHashCode",
        "M:System.DateTime.GetHashCode",
        "M:System.DateTimeOffset.GetHashCode",
        "M:System.TimeSpan.GetHashCode",
        "M:System.Guid.GetHashCode",
    };

    /// <summary>
    /// Whether <paramref name="method"/> is a framework member (declared in metadata by an assembly of .NET, see
    /// <see cref="IsFrameworkType"/>) that the prover has no model for, so that a call would otherwise be an unchecked fresh
    /// value (#131): not <c>[PureAxiom]</c> and not on the list of total members.
    /// </summary>
    public static bool IsUnmodelledFrameworkMember(IMethodSymbol method) =>
        method.DeclaringSyntaxReferences.Length == 0 &&
        method.ContainingType is { } containing && IsFrameworkType(containing) &&
        !HasAttribute(method, PureAxiomAttr) &&
        !TotalUnmodelledFrameworkMembers.Contains(method.OriginalDefinition.GetDocumentationCommentId() ?? string.Empty);

    /// <summary>
    /// <see cref="IsTrustedPureMethod(IMethodSymbol, IOperation?, bool)"/> in code, with no call site (a gated framework member is refused).
    /// </summary>
    public static bool IsTrustedPureMethod(IMethodSymbol method) => IsTrustedPureMethod(method, null, inSpecification: false);

    /// <summary>
    /// Whether verified code may call <paramref name="method"/>: <c>[PureAxiom]</c>, <c>[Verifiable]</c> code, a
    /// <c>[GeneratedRegex]</c> factory, a constrained struct's members, a built-in operator, an operator the compiler wrote
    /// (a record's <c>==</c>), or a framework member the manifest lists for this context with its argument gate holding at
    /// <paramref name="site"/> (<see cref="Bcl.BclTrust.IsTrusted"/>, #131). Anything else is refused: there is no trust by
    /// namespace or type, so an operator of a <c>System.*</c> type, or a member of <c>ValueTuple</c>, is trusted only when it
    /// is listed. A gated member with no <paramref name="site"/> to check is refused.
    /// </summary>
    public static bool IsTrustedPureMethod(IMethodSymbol method, IOperation? site, bool inSpecification)
    {
        // Template code of a constrained struct is not proved, though its type is [Verifiable] and the generator marks
        // some of it [PureAxiom]: it is relied on only as the generator's fixed template (#332).
        if (IsUnprovedTemplateMember(method))
        {
            return false;
        }

        if (HasAttribute(method, PureAxiomAttr))
        {
            return true;
        }

        if (HasAttribute(method, UnverifiableAttr))
        {
            return false;
        }

        if (TryGetGeneratedRegexAttribute(method, out _, out _))
        {
            return true;
        }

        if (IsProved(method))
        {
            // An extern method (P/Invoke, InternalCall) has no body to prove: it runs native code (#146).
            return !IsExternMethod(method);
        }

        var containingType = method.ContainingType;
        if (containingType is null)
        {
            return false;
        }

        // The members the Verifiable generator writes for a constrained type (#250: only those, not a member the project
        // writes in its own part, which is trusted only as [Verifiable] code, above). One read from metadata is the
        // generator's only when its checked build records it so (#332): the attribute alone trusts nothing.
        if (IsGeneratedConstrainedMember(method))
        {
            return true;
        }

        if (method.MethodKind is MethodKind.BuiltinOperator)
        {
            return true;
        }

        // A user-defined operator or conversion runs the code its author wrote, so it is trusted only when its type is
        // [Verifiable] (checked above), when the compiler wrote it (a record's == and !=), or when the manifest lists it
        // (decimal, DateTime, ...; below). One written here or in another assembly that is not [Verifiable] is unproved
        // code (#146).
        if (method.MethodKind is MethodKind.UserDefinedOperator or MethodKind.Conversion && method.IsImplicitlyDeclared)
        {
            return true;
        }

        // A framework member: the manifest decides (#131, A3).
        return Bcl.BclTrust.IsFrameworkMember(method) &&
               Bcl.BclTrust.IsTrusted(method, inSpecification ? Bcl.BclUse.Spec : Bcl.BclUse.Code, site);
    }

    /// <summary>Whether <paramref name="type"/> is declared in .NET, by its assembly's identity (see <see cref="Bcl.BclTrust.IsFrameworkType"/>).</summary>
    public static bool IsFrameworkType(ITypeSymbol type) => Bcl.BclTrust.IsFrameworkType(type);

    /// <summary>
    /// Whether <paramref name="method"/> is declared <c>extern</c> (a <c>[DllImport]</c> P/Invoke, an <c>InternalCall</c>):
    /// its code is native, so there is nothing to prove and nothing a verified caller can rely on (#146).
    /// </summary>
    public static bool IsExternMethod(IMethodSymbol method) => method.IsExtern || method.GetDllImportData() is not null;

    public static bool IsNondeterministicMember(ISymbol symbol, out string display)
    {
        // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
        // these names is refused too, which is only stricter; .NET's own types are matched either way.
        var containing = symbol.ContainingType?.OriginalDefinition.ToDisplayString() ?? string.Empty;
        var name = symbol.Name;

        if ((containing is "System.DateTime" or "System.DateTimeOffset") &&
            name is "Now" or "UtcNow" or "Today")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (containing == "System.Guid" && name is "NewGuid" or "CreateVersion7")
        {
            display = $"Guid.{name}()";
            return true;
        }

        if (containing is "System.Random" or "System.Security.Cryptography.RandomNumberGenerator" or "System.Diagnostics.Stopwatch" or "System.Environment" or "System.Console" or "System.AppContext")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if ((containing == "System.Globalization.CultureInfo" && name is "CurrentCulture" or "CurrentUICulture" or "InstalledUICulture") ||
            (containing == "System.TimeZoneInfo" && name == "Local"))
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (containing.StartsWith("System.IO.", StringComparison.Ordinal) ||
            containing == "System.Net.Http.HttpClient" ||
            containing == "System.Threading.Thread")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (symbol is IFieldSymbol field && field.IsStatic && !field.IsReadOnly && !field.IsConst)
        {
            display = $"mutable static field {field.ContainingType?.Name}.{field.Name}";
            return true;
        }

        display = string.Empty;
        return false;
    }

    /// <summary>
    /// A getter of a <c>[Verifiable]</c> property that is checked itself: not <c>[Unverifiable]</c> or <c>[Effects]</c>
    /// on its own (#250), which <c>GetScope(prop)</c> does not see.
    /// </summary>
    private static bool IsVerifiedGetter(IPropertySymbol prop, IMethodSymbol getter) =>
        IsProved(prop) && !HasAttribute(getter, UnverifiableAttr) && !HasAttribute(getter, EffectsAttr);

    /// <summary>
    /// Whether verified code may read <paramref name="prop"/>: <c>[PureAxiom]</c>, <c>[Verifiable]</c> code, a trusted
    /// getter (<see cref="IsTrustedPureMethod(IMethodSymbol, IOperation?, bool)"/>: for a framework property, the manifest decides), the members of
    /// <c>Verifiable.Contracts.Unit</c> and <c>Result</c>, and an auto-property outside the framework.
    /// </summary>
    public static bool IsTrustedPropertyGetter(IPropertySymbol prop, bool inSpecification = false)
    {
        var getter = prop.GetMethod;
        if (getter is null)
        {
            return true;
        }

        // An extern getter has no body to prove, though it looks like an auto-property's (#146).
        if (IsExternMethod(getter) && !HasAttribute(prop, PureAxiomAttr) && !HasAttribute(getter, PureAxiomAttr))
        {
            return false;
        }

        // An [Unverifiable] getter of a [Verifiable] property is not checked (#250): GetScope(prop) does not see it.
        if (IsTrustedPureMethod(getter, null, inSpecification) || HasAttribute(prop, PureAxiomAttr) || IsVerifiedGetter(prop, getter))
        {
            return true;
        }

        var containingType = prop.ContainingType;
        if (containingType is null)
        {
            return false;
        }

        // A framework property is trusted only when the manifest lists it (IsTrustedPureMethod above): not by its type
        // (every property of DateTime, IReadOnlyList<T>, ... before #131), nor because its getter is compiler-written.
        if (Bcl.BclTrust.IsFrameworkMember(prop))
        {
            return false;
        }

        var orig = Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(containingType);
        if (orig is "Verifiable.Contracts.Unit" or "Verifiable.Contracts.Result<T, TError>")
        {
            return true;
        }

        // Source-visible auto-properties and positional record parameters have no user-written getter body. A partial
        // property's defining part looks like an auto-property, but its implementing part is the getter that runs (#252).
        if (!getter.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            if (IsPartialMember(prop))
            {
                return false;
            }

            foreach (var synRef in getter.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if ((syn is Microsoft.CodeAnalysis.CSharp.Syntax.AccessorDeclarationSyntax acc &&
                     acc.Body is null && acc.ExpressionBody is null) ||
                    syn is Microsoft.CodeAnalysis.CSharp.Syntax.ParameterSyntax)
                {
                    return true;
                }
            }

            return false;
        }

        // A metadata property whose getter its assembly records as written by the compiler (an auto-property, a
        // positional record property; #250: not [CompilerGenerated], which anyone can write).
        return Verifiable.Shared.CheckedCodeRules.IsRecordedCompilerWritten(getter);
    }
}
