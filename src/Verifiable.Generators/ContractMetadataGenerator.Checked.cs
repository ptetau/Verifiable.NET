using System.Collections.Generic;
using Verifiable.Analyzers;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// The <c>Checked</c> and <c>CompilerWritten</c> entries (#250): which members of this assembly a caller in another
/// assembly may rely on. Such a caller is proved as if each call returns normally with a value of the declared type, so
/// it trusts a member of this assembly only when it carries one of these entries; a member with none (or a library built
/// before these entries existed) is refused.
/// </summary>
/// <remarks>
/// A generator cannot see what the analyzers decide, so <c>Checked</c> is written for every member whose code the
/// analyzer of the same build checks (a <c>[Verifiable]</c> member with code, which it makes a <c>VER101</c> error to
/// leave unchecked) and every member the compiler wrote whose callees are all checked or trusted. A caller believes the
/// <c>Checked</c> entries only when the assembly also carries the <c>CheckedBuild</c> entry, which the analyzers' own
/// assembly writes when the build checks every proof at full strength (<c>VerifiedBuildGenerator</c>).
/// <c>CompilerWritten</c> marks a member the compiler wrote that runs no code (an auto-property's accessor), decided from
/// the source's shape (<see cref="CheckedCodeRules.IsTrivialCompilerWritten"/>), never from <c>[CompilerGenerated]</c>.
/// </remarks>
partial class ContractMetadataGenerator
{
    /// <summary>The entry kind; the analyzer reads it through <see cref="CheckedCodeRules.CheckedKind"/>.</summary>
    internal const string CheckedKind = CheckedCodeRules.CheckedKind;

    /// <summary>The entry kind of a member the compiler wrote that runs no code.</summary>
    internal const string CompilerWrittenKind = CheckedCodeRules.CompilerWrittenKind;

    /// <summary>The entry kind of a member a Verifiable generator wrote (#305); see <see cref="CheckedCodeRules.GeneratedKind"/>.</summary>
    internal const string GeneratedKind = CheckedCodeRules.GeneratedKind;

    private static readonly string CheckedTree = ContractJson.Write(
        new ContractJsonObject().Add("op", "const").Add("type", "bool").Add("value", "true"),
        indented: false);

    /// <summary>
    /// The <c>Checked</c> and <c>CompilerWritten</c> entries of the members of <paramref name="type"/> that other
    /// assemblies can reach: its methods, accessors, operators and constructors (also the implicit ones) and its static
    /// initialization. <paramref name="onlyIn"/>, when set, keeps the members declared in that tree.
    /// </summary>
    internal static ImmutableArray<ExportedEntry> CheckedEntries(INamedTypeSymbol type, bool allowInternal, SyntaxTree? onlyIn = null)
    {
        if (!IsReachableType(type, allowInternal))
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        var context = new CheckContext(type.ContainingAssembly, onlyIn);

        // A [VerifiableContractMetadata] written by hand can say anything another assembly believes, so a build with
        // one records nothing about its members (VER108 reports it); a type with a part at a Verifiable generator's
        // output path, which only a person can have put there, is not recorded either.
        if (context.HasHandWrittenMetadata || context.IsPosingAsGenerated(type))
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();

        // The type itself stands for its static initialization: metadata does not show a static constructor, so a caller
        // relies on a static member or a constructor of the type only with this entry. A type with no static constructor
        // and no static initializer runs no code there, so it has the entry whether or not it is [Verifiable]. The
        // caller also needs the entry of every base type (CfgSsaLowerer.RequireCheckedStaticInitialization).
        if (IsStaticInitializationChecked(type, context) &&
            (onlyIn is null || type.DeclaringSyntaxReferences.All(r => r.SyntaxTree == onlyIn)) &&
            type.GetDocumentationCommentId() is { Length: > 0 } typeId)
        {
            builder.Add(new ExportedEntry(typeId, CheckedKind, "true", Description: null, 0, CheckedTree));
        }

        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (IsRecordedMember(method, type, allowInternal, onlyIn) && method.GetDocumentationCommentId() is { Length: > 0 } id)
            {
                AddMemberEntries(builder, method, id, context);
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Whether <paramref name="tree"/> declares <paramref name="method"/> (<see cref="IsGeneratedHere"/>) and the template
    /// vouches for it: anything but a constrained struct's member it does not (#343).
    /// </summary>
    private static bool IsGeneratedAndVouchedFor(IMethodSymbol method, INamedTypeSymbol type, SyntaxTree tree)
    {
        if (!IsGeneratedHere(method, type, tree))
        {
            return false;
        }

        return !TypeRefHelper.TryGetConstrainedUnderlyingType(type, out var underlying, out _) ||
            GeneratedCodeExemptions.UntrustedTemplateMemberReason(method, underlying!) is null;
    }

    /// <summary>
    /// The <c>Generated</c> entries (#305) of the methods, operators and conversions that <paramref name="tree"/>, the
    /// file a Verifiable generator is adding, declares in the type <paramref name="typeId"/>: exactly the members that
    /// generator wrote, which the analyzer of a caller models by their meaning. A member the project wrote, whatever its
    /// signature, is in another file and gets none. Nothing is recorded where <see cref="CheckedEntries"/> records nothing.
    /// </summary>
    internal static IEnumerable<ExportedEntry> GeneratedEntries(SemanticModel model, SyntaxTree tree, string typeId, System.Threading.CancellationToken cancellationToken)
    {
        INamedTypeSymbol? generatedType = null;
        foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes().Where(static n => n is BaseMethodDeclarationSyntax or TypeDeclarationSyntax))
        {
            // Its methods, operators and conversions, and (#332) its positional constructor, which other assemblies now
            // rely on through this entry: code the analyzers leave out is never recorded as Checked.
            foreach (var method in DeclaredMethods(model, tree, node, cancellationToken))
            {
                // A template member the template does not vouch for (a ToString that may throw, #343) gets none.
                if (method.ContainingType is { } type &&
                    string.Equals(type.GetDocumentationCommentId(), typeId, System.StringComparison.Ordinal) &&
                    IsGeneratedAndVouchedFor(method, type, tree) &&
                    method.GetDocumentationCommentId() is { Length: > 0 } id)
                {
                    generatedType = type;
                    yield return new ExportedEntry(id, GeneratedKind, "true", Description: null, 0, CheckedTree);
                }
            }
        }

        if (generatedType is not null && ConstrainedEqualityFields(generatedType) is { } fields)
        {
            yield return new ExportedEntry(typeId, EqualityKind, MarkerExpression, null, 0, CheckedTree, null, fields);
        }
    }

    /// <summary>
    /// The <c>Equality</c> entry's field list of a constrained struct the generator completes (#318): <c>Value</c>, when
    /// the compiler's <c>Equals</c> of the record struct compares exactly that. The project's part may add a stored field
    /// (which the compiler's <c>Equals</c> also compares) or its own equality members; then there is no entry, and other
    /// assemblies compare the type only through its members, never as its underlying value.
    /// </summary>
    private static string? ConstrainedEqualityFields(INamedTypeSymbol type)
    {
        if (!type.IsValueType || !TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out _))
        {
            return null;
        }

        foreach (var member in type.GetMembers())
        {
            switch (member)
            {
                case IFieldSymbol { IsStatic: false } field when field.AssociatedSymbol is not IPropertySymbol { Name: "Value" }:
                    return null;
                case IMethodSymbol { IsImplicitlyDeclared: false } method when
                    method.Name is "Equals" or "GetHashCode" or "op_Equality" or "op_Inequality" ||
                    method.ExplicitInterfaceImplementations.Any(i => i.Name == "Equals"):
                    return null;
                case IPropertySymbol { IsImplicitlyDeclared: false, Name: "EqualityContract" }:
                    return null;
            }
        }

        return "Value";
    }

    /// <summary>Whether <paramref name="method"/> is declared only in <paramref name="tree"/>, of a type that may be recorded.</summary>
    private static bool IsGeneratedHere(IMethodSymbol method, INamedTypeSymbol type, SyntaxTree tree)
    {
        var context = new CheckContext(type.ContainingAssembly, tree);
        return !context.HasHandWrittenMetadata && !context.IsPosingAsGenerated(type) &&
            method.DeclaringSyntaxReferences.All(r => r.SyntaxTree == tree);
    }

    /// <summary>
    /// Whether other assemblies reach <paramref name="type"/>'s members. A nested type that is not visible is still
    /// reachable through a value of it (an interface call on it, once it is known to be sealed), so only the type that
    /// holds it must be visible.
    /// </summary>
    private static bool IsReachableType(INamedTypeSymbol type, bool allowInternal) =>
        IsExternallyExportable(type, allowInternal) ||
        type.ContainingType is { } outer && IsAccessibilityExportable(outer.DeclaredAccessibility, allowInternal) && IsExternallyExportable(outer, allowInternal);

    /// <summary>Whether <see cref="CheckedEntries"/> records <paramref name="method"/> of <paramref name="type"/>.</summary>
    private static bool IsRecordedMember(IMethodSymbol method, INamedTypeSymbol type, bool allowInternal, SyntaxTree? onlyIn)
    {
        // Other assemblies reach a member they can see, an explicit interface implementation (through the interface)
        // and the static constructor (it runs before the type is first used).
        if (!IsAccessibilityExportable(method.DeclaredAccessibility, allowInternal) &&
            method.MethodKind is not (MethodKind.StaticConstructor or MethodKind.ExplicitInterfaceImplementation))
        {
            return false;
        }

        if (onlyIn is not null)
        {
            return method.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == onlyIn) ||
                method.IsImplicitlyDeclared && type.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == onlyIn);
        }

        // A [Refined<T>] or [TypeAlias<T>] type is completed by another generator, whose part this one does not
        // see: what the compiler writes for it is decided with that part (RefinedStructEmitter).
        return !method.IsImplicitlyDeclared || !TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out _);
    }

    /// <summary>The <c>Unset</c> entry of <paramref name="constructor"/>, or null when what it leaves unset is not known.</summary>
    private static ExportedEntry? UnsetEntry(IMethodSymbol constructor, string id, Compilation compilation)
    {
        if (ConstructionSets.LeftBy(constructor, compilation, own: true, default) is not { } unset)
        {
            return null;
        }

        var listed = ";" + string.Join(";", unset.OrderBy(static i => i, System.StringComparer.Ordinal));
        return new ExportedEntry(id, ConstructionSets.Kind, listed, Description: null, 0, CheckedTree);
    }

    /// <summary>
    /// The <c>Unset</c> entries, and nothing else, of the constructors of the classes <paramref name="tree"/> (a file of
    /// <paramref name="compilation"/>) declares: what another assembly needs to judge a <see langword="new"/> of generated code that
    /// is not recorded as checked (a port's DTOs, #364). Null when there are none.
    /// </summary>
    internal static string? UnsetEntriesOf(Compilation compilation, SyntaxTree tree, System.Threading.CancellationToken cancellationToken)
    {
        if (compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is null)
        {
            return null;
        }

        var model = compilation.GetSemanticModel(tree);
        var entries = tree.GetRoot(cancellationToken)
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Select(n => model.GetDeclaredSymbol(n, cancellationToken))
            .OfType<INamedTypeSymbol>()
            .Where(static t => !t.IsStatic)
            .SelectMany(static t => t.InstanceConstructors)
            .SelectMany(c => c.GetDocumentationCommentId() is { } id && UnsetEntry(c, id, compilation) is { } entry ? new[] { entry } : [])
            .ToList();
        return entries.Count == 0 ? null : Format(entries);
    }

    private static void AddMemberEntries(ImmutableArray<ExportedEntry>.Builder builder, IMethodSymbol method, string id, CheckContext context)
    {
        // What the compiler wrote has the language's meaning (a stored property, a record's equality), which the
        // caller's model of the type relies on; whether it runs only checked code is the Checked entry's to say.
        // What the constructor may leave unset (#366): a caller cannot see it.
        if (method is { MethodKind: MethodKind.Constructor } && context.Assembly is ISourceAssemblySymbol source &&
            UnsetEntry(method, id, source.Compilation) is { } unset)
        {
            builder.Add(unset);
        }

        var trivial = CheckedCodeRules.IsTrivialCompilerWritten(method);
        if (trivial || method.IsImplicitlyDeclared)
        {
            builder.Add(new ExportedEntry(id, CompilerWrittenKind, "true", Description: null, 0, CheckedTree));
        }

        if (trivial || IsCheckedByThisBuild(method, context))
        {
            builder.Add(new ExportedEntry(id, CheckedKind, "true", Description: null, 0, CheckedTree));
        }
    }

    /// <summary>What one <see cref="CheckedEntries"/> call has worked out: the entries other assemblies carry, and the members it is deciding.</summary>
    internal sealed class CheckContext
    {
        /// <summary>
        /// A context for deciding the members of <paramref name="assembly"/>; <paramref name="generatedTree"/> is the
        /// file a Verifiable generator is adding (<see cref="ForGeneratedSource"/>), whose members are its own.
        /// </summary>
        public CheckContext(IAssemblySymbol assembly, SyntaxTree? generatedTree = null)
        {
            Assembly = assembly;
            GeneratedTree = generatedTree;
            HasHandWrittenMetadata = CheckedCodeRules.HasHandWrittenContractMetadata(assembly, generatedTree);
        }

        public IAssemblySymbol Assembly { get; }

        /// <summary>The file a Verifiable generator is adding, if any.</summary>
        public SyntaxTree? GeneratedTree { get; }

        /// <summary>Whether the assembly's source declares a <c>[VerifiableContractMetadata]</c> (#250): nothing of it is recorded as checked.</summary>
        public bool HasHandWrittenMetadata { get; }

        /// <summary>
        /// Whether <paramref name="symbol"/>, or a type that holds it, is declared in a file at a Verifiable generator's
        /// output path other than <see cref="GeneratedTree"/>. A generator sees no generator's output, so that file was
        /// written by hand to pose as generated code, which the analyzers leave out (#250).
        /// </summary>
        public bool IsPosingAsGenerated(ISymbol symbol)
        {
            for (var cur = symbol; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
            {
                if (cur.DeclaringSyntaxReferences.Any(r => r.SyntaxTree != GeneratedTree &&
                        CheckedCodeRules.LooksLikeVerifiableGeneratorFile(r.SyntaxTree.FilePath)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The one question the analyzers ask of a callee, asked here too (#391).</summary>
        public TrustContext Trust => _trust ??= TrustContext.ForBuild(Assembly, (assembly, id) => IsRecorded(assembly, id));

        private TrustContext? _trust;

        public Dictionary<IMethodSymbol, bool> Decided { get; } = new(0, SymbolEqualityComparer.Default);

        /// <summary>The members being decided now, each assumed checked meanwhile, so a cycle does not fail on itself.</summary>
        public HashSet<IMethodSymbol> Deciding { get; } = new([], SymbolEqualityComparer.Default);

        private readonly Dictionary<IAssemblySymbol, ImmutableHashSet<string>> _recorded = new(0, SymbolEqualityComparer.Default);

        /// <summary>Whether <paramref name="assembly"/> (another one) records <paramref name="id"/> as checked.</summary>
        public bool IsRecorded(IAssemblySymbol assembly, string id)
        {
            if (!_recorded.TryGetValue(assembly, out var ids))
            {
                ids = CheckedCodeRules.RecordedIds(assembly, CheckedKind);
                _recorded[assembly] = ids;
            }

            return ids.Contains(id);
        }
    }

    /// <summary>
    /// Whether code of this build may rely on <paramref name="method"/>: a member of .NET the BCL manifest lists, a member of this assembly the
    /// build checks (<see cref="IsCheckedByThisBuild"/>), a <c>[PureAxiom]</c>, or a member another assembly records
    /// as checked.
    /// </summary>
    internal static bool IsCheckedOrTrusted(IMethodSymbol method, CheckContext context)
    {
        method = method.OriginalDefinition;
        // A member of .NET is trusted only where the analyzers trust it: the manifest lists it (#391). The same classifier decides both.
        if (context.Trust.Classify(method) == TrustClass.ModelledFramework || HasAttribute(method, TypeRefHelper.PureAxiomAttributeMetadataName))
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, context.Assembly))
        {
            return CheckedCodeRules.IsTrivialCompilerWritten(method) || IsCheckedByThisBuild(method, context);
        }

        // A struct's implicit parameterless constructor is not in metadata at all: it zeroes the value.
        if (method is { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: true, Parameters.Length: 0, ContainingType.IsValueType: true })
        {
            return true;
        }

        return method.ContainingAssembly is { } assembly &&
            method.GetDocumentationCommentId() is { Length: > 0 } id &&
            context.IsRecorded(assembly, id);
    }

    /// <summary>Whether running the static initialization of <paramref name="type"/> runs only checked code: its static initializers and static constructor, and those of its base types.</summary>
    internal static bool IsStaticInitializationChecked(INamedTypeSymbol type, CheckContext context)
    {
        for (var cur = type.OriginalDefinition; cur is not null; cur = cur.BaseType?.OriginalDefinition)
        {
            if (CheckedCodeRules.IsFramework(cur))
            {
                return true;
            }

            if (!SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, context.Assembly))
            {
                return cur.GetDocumentationCommentId() is { Length: > 0 } id && cur.ContainingAssembly is { } assembly && context.IsRecorded(assembly, id);
            }

            if (context.HasHandWrittenMetadata || context.IsPosingAsGenerated(cur) || !InitializersChecked(cur, isStatic: true) || !cur.StaticConstructors.All(c => IsCheckedByThisBuild(c, context)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether this build checks all the code <paramref name="method"/> (of this assembly) runs:
    /// <list type="bullet">
    /// <item>a member written in source must be <c>[Verifiable]</c> with code (as <c>VerifiableSymbolHelpers.GetScope</c>
    /// decides), which the analyzer checks;</item>
    /// <item>a member the compiler wrote (a record's <c>ToString</c>, <c>Equals</c>, a class's implicit constructor)
    /// must call only members that are checked or trusted (<see cref="CheckedCodeRules.TryGetSynthesizedCallees"/>);</item>
    /// <item>a constructor also runs the instance initializers and a constructor of its base type, so those must be
    /// checked too: every constructor of the base type, since which one it calls is not looked up here.</item>
    /// </list>
    /// A member that is part of a cycle of compiler-written calls is checked when nothing outside the cycle fails.
    /// </summary>
    private static bool IsCheckedByThisBuild(IMethodSymbol method, CheckContext context)
    {
        method = method.OriginalDefinition;
        if (context.Decided.TryGetValue(method, out var known))
        {
            return known;
        }

        // Assumed while it is being decided, so a cycle does not fail on itself.
        if (!context.Deciding.Add(method))
        {
            return true;
        }

        var result = DecideCheckedByThisBuild(method, context);
        context.Deciding.Remove(method);
        context.Decided[method] = result;
        return result;
    }

    private static bool DecideCheckedByThisBuild(IMethodSymbol method, CheckContext context)
    {
        if (CheckedCodeRules.IsTrivialCompilerWritten(method))
        {
            return true;
        }

        if (context.HasHandWrittenMetadata || context.IsPosingAsGenerated(method) || HasNoCheckedBody(method))
        {
            return false;
        }

        var bodyChecked = method.IsImplicitlyDeclared ? SynthesizedCalleesChecked(method, context) : IsCheckedSourceMember(method);
        return bodyChecked && (method.MethodKind is not MethodKind.Constructor || ConstructionChecked(method, context));
    }

    /// <summary>A member with no body the analyzer checks: abstract, extern, a P/Invoke, a partial method without its implementation, a <c>[GeneratedRegex]</c>.</summary>
    private static bool HasNoCheckedBody(IMethodSymbol method)
    {
        if (method.IsAbstract || method.IsExtern || method.GetDllImportData() is not null)
        {
            return true;
        }

        return method.IsPartialDefinition && method.PartialImplementationPart is null ||
            HasAttribute(method, TypeRefHelper.GeneratedRegexAttributeMetadataName);
    }

    /// <summary>A member the compiler wrote: every member its body calls is checked or trusted.</summary>
    private static bool SynthesizedCalleesChecked(IMethodSymbol method, CheckContext context) =>
        CheckedCodeRules.TryGetSynthesizedCallees(method, out var callees, out _) &&
        callees.All(c => IsCheckedOrTrusted(c, context) && !HasPrecondition(c.OriginalDefinition, context));

    /// <summary>A precondition that a member the compiler wrote would call past: nothing checks it there (#330).</summary>
    private static bool HasPrecondition(IMethodSymbol callee, CheckContext context)
    {
        if (!SymbolEqualityComparer.Default.Equals(callee.ContainingAssembly, context.Assembly))
        {
            return callee.GetDocumentationCommentId() is { Length: > 0 } id && HasExportedPrecondition(callee.ContainingAssembly, id);
        }

        // A partial member's contract is written in its implementing part, which the callee listed here is not.
        var parts = callee.DeclaringSyntaxReferences.AddRange(callee.PartialImplementationPart?.DeclaringSyntaxReferences ?? ImmutableArray<SyntaxReference>.Empty);
        return parts.Any(r => LeadingContractBlock.GetLeadingSpecCalls(r.GetSyntax(), IsRequiresCall).Count > 0);
    }

    /// <summary>
    /// Whether <paramref name="assembly"/> states a precondition of <paramref name="id"/>. A <c>Requires</c> entry's value is
    /// its expression, not <c>"true"</c>; and one of a record that is not believed still counts (#394), since it only refuses.
    /// </summary>
    private static bool HasExportedPrecondition(IAssemblySymbol assembly, string id) =>
        CheckedCodeRules.BelievedEntries(assembly).Any(a =>
            string.Equals(a.ConstructorArguments[0].Value as string, id, StringComparison.Ordinal) &&
            a.ConstructorArguments[1].Value is "Requires") ||
        CheckedCodeRules.UnbelievedObligations(assembly).Any(o =>
            string.Equals(o.Id, id, StringComparison.Ordinal) && string.Equals(o.Kind, "Requires", StringComparison.Ordinal));

    private static bool IsRequiresCall(InvocationExpressionSyntax call) =>
        (call.Expression is MemberAccessExpressionSyntax member ? member.Name : call.Expression as SimpleNameSyntax)
            ?.Identifier.ValueText is "Requires" or "RequiresWhen";

    /// <summary>The kinds of member written in source that the analyzer checks.</summary>
    private static readonly ImmutableHashSet<MethodKind> CheckedSourceKinds = ImmutableHashSet.Create(
        MethodKind.Ordinary, MethodKind.Constructor, MethodKind.StaticConstructor, MethodKind.PropertyGet, MethodKind.PropertySet,
        MethodKind.UserDefinedOperator, MethodKind.Conversion, MethodKind.ExplicitInterfaceImplementation, MethodKind.Destructor);

    /// <summary>A member written in source: of a kind the analyzer checks, <c>[Verifiable]</c>, and not a <c>[PureAxiom]</c> (assumed, not checked).</summary>
    private static bool IsCheckedSourceMember(IMethodSymbol method) =>
        CheckedSourceKinds.Contains(method.MethodKind) &&
        !HasAttribute(method, TypeRefHelper.PureAxiomAttributeMetadataName) &&
        IsVerifiedScope(method);

    /// <summary>What a constructor runs besides its own body: the instance initializers and other constructors.</summary>
    private static bool ConstructionChecked(IMethodSymbol method, CheckContext context)
    {
        // The instance field and property initializers run, which the analyzer checks only where they are
        // [Verifiable] themselves.
        if (!InitializersChecked(method.ContainingType, isStatic: false))
        {
            return false;
        }

        // A constructor written in source runs one constructor of the base type (its `: base(...)`, or the
        // parameterless one when it has none), and that one runs its own base type's: all must be checked. One
        // that starts with `: this(...)` runs another constructor of its own type first.
        if (!method.IsImplicitlyDeclared && !BaseConstructorsChecked(method.ContainingType, context))
        {
            return false;
        }

        return !method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ConstructorDeclarationSyntax { Initializer.ThisOrBaseKeyword.Text: "this" }) ||
            method.ContainingType.InstanceConstructors.All(c => IsCheckedOrTrusted(c, context));
    }

    /// <summary>Whether every constructor of the base type of <paramref name="type"/> (other than <c>object</c>'s or <c>ValueType</c>'s) is checked or trusted.</summary>
    private static bool BaseConstructorsChecked(INamedTypeSymbol type, CheckContext context) =>
        type.BaseType is not { } baseType ||
        baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType ||
        baseType.InstanceConstructors.All(c => IsCheckedOrTrusted(c, context));

    /// <summary>Whether every static (or instance) initializer of <paramref name="type"/> is code the analyzer checks (<see cref="CheckedCodeRules.Initializers"/>).</summary>
    private static bool InitializersChecked(INamedTypeSymbol type, bool isStatic) =>
        type.GetMembers().Where(m => m.IsStatic == isStatic).All(member => IsVerifiedScope(member) || !CheckedCodeRules.Initializers(member).Any());

    /// <summary>
    /// <c>VerifiableSymbolHelpers.IsProved(symbol)</c>, written again here (the generators
    /// do not reference the analyzers). <c>UncheckedCalleeTests.GeneratorScope_AgreesWithTheAnalyzersScope</c> checks that
    /// the two agree. A <c>[Refined&lt;T&gt;]</c> or <c>[TypeAlias&lt;T&gt;]</c> type counts as <c>[Verifiable]</c>: the
    /// generator that completes it marks its generated part so, which this generator does not see.
    /// </summary>
    internal static bool IsVerifiedScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol; cur = cur.ContainingSymbol)
        {
            if (ScopeDecidedBy(cur) is { } decided)
            {
                return decided;
            }
        }

        return !IsInGeneratedCode(symbol) && symbol.ContainingAssembly is { } asm && HasAttribute(asm, TypeRefHelper.VerifiableAttributeMetadataName);
    }

    /// <summary>
    /// The scope the attributes of <paramref name="symbol"/> itself decide: out for <c>[Unverifiable]</c>,
    /// <c>[Effects]</c> or <c>[VerifiableCandidate]</c>, in for <c>[Verifiable]</c> or a <c>[Refined&lt;T&gt;]</c> or
    /// <c>[TypeAlias&lt;T&gt;]</c> type, and out for an assembly with none of them. Null when they decide nothing.
    /// </summary>
    private static bool? ScopeDecidedBy(ISymbol symbol)
    {
        if (HasAttribute(symbol, TypeRefHelper.UnverifiableAttributeMetadataName) || HasAttribute(symbol, EffectsAttributeMetadataName))
        {
            return false;
        }

        if (HasAttribute(symbol, TypeRefHelper.VerifiableAttributeMetadataName) ||
            symbol is INamedTypeSymbol named && TypeRefHelper.TryGetConstrainedUnderlyingType(named, out _, out _))
        {
            return true;
        }

        if (HasAttribute(symbol, VerifiableCandidateAttributeMetadataName) || symbol is IAssemblySymbol)
        {
            return false;
        }

        return null;
    }

    /// <summary>Whether <paramref name="symbol"/> or a type that holds it is marked <c>[GeneratedCode]</c>.</summary>
    private static bool IsInGeneratedCode(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol and not IAssemblySymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, GeneratedCodeAttributeMetadataName))
            {
                return true;
            }
        }

        return false;
    }

    private const string EffectsAttributeMetadataName = "Verifiable.Contracts.EffectsAttribute";
    private const string VerifiableCandidateAttributeMetadataName = "Verifiable.Contracts.VerifiableCandidateAttribute";
    private const string GeneratedCodeAttributeMetadataName = "System.CodeDom.Compiler.GeneratedCodeAttribute";
}
