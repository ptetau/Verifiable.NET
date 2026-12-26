using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;

using Verifiable.Generators;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Generates verified 1:1 field/property projection methods for <c>[MapTo(typeof(TargetType))]</c>
/// on source types and <c>[MapTo]</c> on <c>static partial</c> projection methods.
/// </summary>
#if VERIFIABLE_ANALYZERS
// The analyzers compile this file too, to replay the generator on the whole compilation (#354, #355): there it is no
// generator the compiler loads, only one ContractMetadataAuthorAnalyzer runs.
internal sealed class MapToGenerator : IIncrementalGenerator
#else
[Generator(LanguageNames.CSharp)]
public sealed class MapToGenerator : IIncrementalGenerator
#endif
{
    private static readonly SymbolDisplayFormat NullableGlobalFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private sealed record TypeMapWorkItem(
        INamedTypeSymbol SourceType,
        INamedTypeSymbol? TargetType,
        string? ExplicitMethodName,
        Location DiagnosticLocation,
        Compilation Compilation);

    private sealed record MethodMapWorkItem(
        IMethodSymbol Method,
        INamedTypeSymbol? ExplicitTargetType,
        Location DiagnosticLocation,
        bool IsPartialMethod,
        bool AllContainingTypesPartial,
        Compilation Compilation);

    private sealed record SourceMember(
        string Name,
        ITypeSymbol Type,
        ISymbol Symbol);

    private sealed record TargetMember(
        string Name,
        ITypeSymbol Type,
        bool IsRequired,
        ISymbol Symbol);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var typeTargets = context.SyntaxProvider.ForAttributeWithMetadataName(
            TypeRefHelper.MapToAttributeMetadataName,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, _) => TransformType(ctx))
            .SelectMany(static (items, _) => items);

        var methodTargets = context.SyntaxProvider.ForAttributeWithMetadataName(
            TypeRefHelper.MapToAttributeMetadataName,
            predicate: static (node, _) => node is MethodDeclarationSyntax,
            transform: static (ctx, _) => TransformMethod(ctx))
            .Where(static item => item is not null);

        context.RegisterSourceOutput(typeTargets, static (spc, item) => EmitTypeMapping(spc, item));
        context.RegisterSourceOutput(methodTargets, static (spc, item) =>
        {
            if (item is not null) EmitMethodMapping(spc, item);
        });
    }

    private static ImmutableArray<TypeMapWorkItem> TransformType(GeneratorAttributeSyntaxContext context)
    {
        // Only the Verifiable.Contracts assembly's attribute: a look-alike declared elsewhere generates nothing (#250).
        if (context.TargetSymbol is not INamedTypeSymbol sourceType || !context.Attributes.Any(a => Verifiable.Shared.CheckedCodeRules.IsContracts(a.AttributeClass)))
        {
            return ImmutableArray<TypeMapWorkItem>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<TypeMapWorkItem>();
        foreach (var attr in context.Attributes)
        {
            INamedTypeSymbol? targetType = null;
            if (attr.ConstructorArguments.Length >= 1 &&
                attr.ConstructorArguments[0].Value is INamedTypeSymbol namedTarget)
            {
                targetType = namedTarget;
            }

            string? methodName = null;
            foreach (var namedArg in attr.NamedArguments)
            {
                if (namedArg.Key == "MethodName" && namedArg.Value.Value is string m && !string.IsNullOrWhiteSpace(m))
                {
                    methodName = m;
                }
            }

            var loc = attr.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                ?? context.TargetNode.GetLocation();

            builder.Add(new TypeMapWorkItem(
                sourceType,
                targetType,
                methodName,
                loc,
                context.SemanticModel.Compilation));
        }

        return builder.ToImmutable();
    }

    private static MethodMapWorkItem? TransformMethod(GeneratorAttributeSyntaxContext context)
    {
        // Only the Verifiable.Contracts assembly's attribute: a look-alike declared elsewhere generates nothing (#250).
        if (context.TargetSymbol is not IMethodSymbol method || !context.Attributes.Any(a => Verifiable.Shared.CheckedCodeRules.IsContracts(a.AttributeClass)) ||
            context.TargetNode is not MethodDeclarationSyntax md)
        {
            return null;
        }

        var attr = context.Attributes.FirstOrDefault();
        INamedTypeSymbol? explicitTarget = null;
        if (attr is not null &&
            attr.ConstructorArguments.Length >= 1 &&
            attr.ConstructorArguments[0].Value is INamedTypeSymbol namedTarget)
        {
            explicitTarget = namedTarget;
        }

        var isPartialMethod = md.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)) &&
            md.Body is null &&
            md.ExpressionBody is null;

        var allContainingPartial = true;
        for (var cur = md.Parent; cur is TypeDeclarationSyntax td; cur = cur.Parent)
        {
            if (!td.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                allContainingPartial = false;
                break;
            }
        }

        var loc = attr?.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? md.GetLocation();
        return new MethodMapWorkItem(
            method,
            explicitTarget,
            loc,
            isPartialMethod,
            allContainingPartial,
            context.SemanticModel.Compilation);
    }

    private static void EmitTypeMapping(SourceProductionContext spc, TypeMapWorkItem item)
    {
        if (item.TargetType is null)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo]` on type `{item.SourceType.Name}` requires an explicit target type argument.",
                $"Write `[MapTo(typeof(TargetType))]` on `{item.SourceType.Name}`.");
            return;
        }

        if (item.SourceType.IsGenericType)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo]` on generic source type `{item.SourceType.Name}` is not supported.",
                "Apply `[MapTo]` to a concrete non-generic type or a `static partial` projection method.");
            return;
        }

        var sourceVis = GetEffectiveTopLevelAccessibility(item.SourceType);
        var targetVis = GetEffectiveTopLevelAccessibility(item.TargetType);
        if (sourceVis == Accessibility.Private || targetVis == Accessibility.Private)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"Cannot generate top-level extension mapping `{item.SourceType.Name} -> {item.TargetType.Name}` because one of the types is private or nested inside a private type.",
                "Make both types `public` or `internal`, or declare a `[MapTo] public static partial` method inside the enclosing type.");
            return;
        }

        var methodName = item.ExplicitMethodName ?? $"To{item.TargetType.Name}";
        if (!SyntaxFacts.IsValidIdentifier(methodName))
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"Invalid `[MapTo]` method name `{methodName}` on `{item.SourceType.Name}`.",
                "Specify a valid C# identifier for `MethodName`.");
            return;
        }

        if (!TryBuildProjectionExpression(
                item.Compilation,
                item.SourceType,
                item.TargetType,
                "source",
                out var projectionExpr,
                out var sourceRequires,
                out var touched,
                out var bound,
                out var errorReason,
                out var fixHint))
        {
            ReportMapToError(spc, item.DiagnosticLocation, errorReason!, fixHint!);
            return;
        }

        var classVisibility = sourceVis == Accessibility.Public ? "public" : "internal";
        var methodVisibility = sourceVis == Accessibility.Public && targetVis == Accessibility.Public
            ? "public"
            : "internal";
        var targetNs = TypeRefHelper.GetNamespace(item.SourceType);
        var mappingsClassName = BuildMappingsClassName(item.SourceType);
        var sourceTypeName = item.SourceType.ToDisplayString(NullableGlobalFormat);
        var targetTypeName = item.TargetType.ToDisplayString(NullableGlobalFormat);

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable CS1591");

        if (CanExportMetadata(item.Compilation, methodVisibility) &&
            (methodVisibility != "public" || OnlyPublicMembers(touched, bound)))
        {
            var nsPrefix = string.IsNullOrEmpty(targetNs) ? string.Empty : targetNs + ".";
            var paramDocId = FormatDocIdType(item.SourceType);
            var memberId = $"M:{nsPrefix}{mappingsClassName}.{methodName}({paramDocId})";
            AppendTypeMappingMetadata(
                sb, item.Compilation, nsPrefix + mappingsClassName, memberId, projectionExpr!, sourceRequires,
                RunsOnlyCheckedCode(item.Compilation, item.TargetType, touched));
        }

        sb.AppendLine();

        var indent = string.Empty;
        if (!string.IsNullOrEmpty(targetNs))
        {
            sb.Append("namespace ").Append(targetNs).AppendLine();
            sb.AppendLine("{");
            indent = "    ";
        }

        sb.Append(indent).Append(classVisibility).Append(" static partial class ").AppendLine(mappingsClassName);
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    [global::Verifiable.Contracts.Verifiable]");
        sb.Append(indent).Append("    ").Append(methodVisibility).Append(" static ").Append(targetTypeName)
            .Append(' ').Append(methodName).Append("(this ").Append(sourceTypeName).Append(" source)");
        AppendProjectionBody(sb, indent + "    ", projectionExpr!, sourceRequires);
        sb.Append(indent).AppendLine("}");

        if (!string.IsNullOrEmpty(targetNs))
        {
            sb.AppendLine("}");
        }

        var hintName = TypeRefHelper.SanitizeHintName(
            $"{(string.IsNullOrEmpty(targetNs) ? "Global" : targetNs)}.{mappingsClassName}.{methodName}.MapTo.g.cs");
        AddBoundSource(spc, item.Compilation, item.DiagnosticLocation, hintName, sb.ToString(), touched, bound);
    }

    /// <summary>
    /// Adds the mapping file, or, when its projection binds to other members than those it was built from and exports a
    /// contract for (#354), reports that instead.
    /// </summary>
    private static void AddBoundSource(SourceProductionContext spc, Compilation compilation, Location location, string hintName,
        string source, List<IMethodSymbol> touched, List<ISymbol> bound)
    {
        if (ProjectionBindingProblem(compilation, source, touched, bound, spc.CancellationToken) is { } bindingProblem)
        {
            ReportMapToError(spc, location, bindingProblem, BindingFix);
            return;
        }

        spc.AddSource(hintName, Verifiable.Shared.GeneratorOutputMarker.Stamp(source));
    }

    private static void AppendMethodMappingMetadata(StringBuilder sb, MethodMapWorkItem item, INamedTypeSymbol targetType,
        string projectionExpr, List<string> sourceRequires, List<IMethodSymbol> touched, List<ISymbol> bound)
    {
        var method = item.Method;
        var methodVis = GetEffectiveTopLevelAccessibility(method);
        if (CanExportMetadata(item.Compilation, methodVis == Accessibility.Public ? "public" : "internal") &&
            methodVis != Accessibility.Private &&
            (methodVis != Accessibility.Public || OnlyPublicMembers(touched, bound)))
        {
            var memberId = method.GetDocumentationCommentId();
            if (!string.IsNullOrEmpty(memberId))
            {
                sb.Append("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(")
                    .Append(TypeRefHelper.EscapeStringLiteral(memberId!))
                    .Append(", \"Body\", ")
                    .Append(TypeRefHelper.EscapeStringLiteral(projectionExpr))
                    .AppendLine(")]");
                AppendRequiresMetadata(sb, memberId!, sourceRequires);
                if (RunsOnlyCheckedCode(item.Compilation, targetType, touched))
                {
                    AppendCheckedMetadata(sb, memberId!);
                }
            }
        }
    }

    private static void EmitMethodMapping(SourceProductionContext spc, MethodMapWorkItem item)
    {
        var method = item.Method;
        if (!item.IsPartialMethod || !method.IsStatic || method.IsGenericMethod ||
            method.ContainingType is null || method.ContainingType.IsGenericType)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo]` method `{method.Name}` must be a non-generic `static partial` method without a body inside a non-generic type.",
                $"Declare `public static partial TargetType {method.Name}(SourceType source);` inside a `partial` class or struct.");
            return;
        }

        if (!item.AllContainingTypesPartial)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"Enclosing type `{method.ContainingType.Name}` of `[MapTo]` method `{method.Name}` must be declared `partial`.",
                $"Add the `partial` modifier to `{method.ContainingType.Name}` (and any enclosing types).");
            return;
        }

        if (method.Parameters.Length != 1 || method.Parameters[0].RefKind != RefKind.None ||
            method.Parameters[0].Type is not INamedTypeSymbol sourceType)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo]` method `{method.Name}` must take exactly one non-ref class/struct parameter as the mapping source.",
                $"Change the signature to `static partial TargetType {method.Name}(SourceType source);`.");
            return;
        }

        if (method.ReturnsVoid || method.ReturnType is not INamedTypeSymbol targetType)
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo]` method `{method.Name}` must return a concrete class, record, or struct target type.",
                $"Return the target DTO or record type from `{method.Name}`.");
            return;
        }

        if (item.ExplicitTargetType is not null &&
            !SymbolEqualityComparer.Default.Equals(item.ExplicitTargetType, targetType))
        {
            ReportMapToError(spc, item.DiagnosticLocation,
                $"`[MapTo(typeof({item.ExplicitTargetType.Name}))]` on `{method.Name}` does not match its return type `{targetType.Name}`.",
                $"Either change the return type to `{item.ExplicitTargetType.Name}` or remove the redundant `typeof(...)` argument.");
            return;
        }

        var param = method.Parameters[0];
        if (param.Type.IsReferenceType && param.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            // The projection reads the source's members, so a null source throws (#321). An oblivious parameter
            // (`#nullable disable`) may be null as well as a `Source?` one.
            var shown = param.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            ReportMapToError(spc, item.DiagnosticLocation,
                param.NullableAnnotation == NullableAnnotation.Annotated
                    ? $"`[MapTo]` method `{method.Name}` takes a nullable source `{shown}`, and its projection reads the source's members, which throws on null."
                    : $"`[MapTo]` method `{method.Name}` takes its source `{shown}` in a context without nullable annotations, so it may be null, and its projection reads the source's members, which throws on null.",
                $"Take a non-nullable `{param.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}` with `#nullable enable`, and handle null in the caller.");
            return;
        }

        var paramName = EscapeIdentifier(param.Name);
        if (!TryBuildProjectionExpression(
                item.Compilation,
                sourceType,
                targetType,
                paramName,
                out var projectionExpr,
                out var sourceRequires,
                out var touched,
                out var bound,
                out var errorReason,
                out var fixHint))
        {
            ReportMapToError(spc, item.DiagnosticLocation, errorReason!, fixHint!);
            return;
        }

        var ns = TypeRefHelper.GetNamespace(method.ContainingType);
        var enclosing = GetEnclosingPartialDeclarations(method.ContainingType);
        var acc = FormatAccessibility(method.DeclaredAccessibility);
        var returnTypeName = method.ReturnType.ToDisplayString(NullableGlobalFormat);
        var paramTypeName = param.Type.ToDisplayString(NullableGlobalFormat);

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable CS1591");

        AppendMethodMappingMetadata(sb, item, targetType, projectionExpr!, sourceRequires, touched, bound);

        sb.AppendLine();

        var indent = string.Empty;
        if (!string.IsNullOrEmpty(ns))
        {
            sb.Append("namespace ").Append(ns).AppendLine();
            sb.AppendLine("{");
            indent = "    ";
        }

        foreach (var enc in enclosing)
        {
            sb.Append(indent).Append("partial ").AppendLine(enc);
            sb.Append(indent).AppendLine("{");
            indent += "    ";
        }

        sb.Append(indent).Append(acc).Append("static partial ").Append(returnTypeName)
            .Append(' ').Append(method.Name).Append('(').Append(paramTypeName).Append(' ').Append(paramName).Append(')');
        AppendProjectionBody(sb, indent, projectionExpr!, sourceRequires);

        for (var i = 0; i < enclosing.Count; i++)
        {
            indent = indent.Substring(0, indent.Length - 4);
            sb.Append(indent).AppendLine("}");
        }

        if (!string.IsNullOrEmpty(ns))
        {
            sb.AppendLine("}");
        }

        var hintName = TypeRefHelper.SanitizeHintName(
            $"{(string.IsNullOrEmpty(ns) ? "Global" : ns)}.{method.ContainingType.Name}.{method.Name}.MapTo.g.cs");
        AddBoundSource(spc, item.Compilation, item.DiagnosticLocation, hintName, sb.ToString(), touched, bound);
    }

    private static bool TryBuildProjectionExpression(
        Compilation compilation,
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        string sourceParamExpr,
        out string? projectionExpr,
        out List<string> sourceRequires,
        out List<IMethodSymbol> touched,
        out List<ISymbol> bound,
        out string? errorReason,
        out string? fixHint)
    {
        touched = [];
        bound = [];
        projectionExpr = null;
        sourceRequires = new List<string>();
        errorReason = null;
        fixHint = null;

        if (targetType.IsAbstract ||
            targetType.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
            targetType.SpecialType != SpecialType.None ||
            targetType.IsUnboundGenericType ||
            TypeRefHelper.TryGetConstrainedUnderlyingType(targetType, out _))
        {
            errorReason = $"Target type `{targetType.Name}` cannot be constructed by `[MapTo]`.";
            fixHint = "Target a concrete record, struct, or DTO class with a positional constructor or settable/init-only properties.";
            return false;
        }

        var targetInvariants = TypeRefHelper.GetInvariantMembers(targetType);
        if (targetInvariants.Count > 0)
        {
            var invNames = string.Join(", ", targetInvariants.Select(i => i.Name));
            errorReason = $"Target type `{targetType.Name}` declares `[Invariant]` member(s) (`{invNames}`) that a precondition-free `[MapTo]` projection cannot prove.";
            fixHint = $"Use `[InboundPort]` to validate raw inputs against `{targetType.Name}`'s invariants, or write an explicit `[Verifiable]` mapping method with `Spec.Requires(...)`.";
            return false;
        }

        var sourceMembers = CollectReadableSourceMembers(sourceType, compilation.Assembly);
        var sides = new Sides(compilation, sourceType, sourceMembers, targetType);
        var targetWritableMembers = CollectWritableTargetMembers(targetType, compilation.Assembly);

        var accessibleCtors = targetType.InstanceConstructors
            .Where(c => IsAccessibleFromCompilation(c, compilation.Assembly) && !IsCopyConstructor(targetType, c))
            .ToList();

        var hasParameterlessCtor = accessibleCtors.Any(c => c.Parameters.Length == 0);
        var positionalCtor = SelectBestPositionalConstructor(targetType, accessibleCtors, sourceMembers);

        // Prefer positional constructor for positional records or whenever no parameterless constructor exists. A
        // constructor that stores its parameters (#366) is used only where the initializer cannot set every part.
        var storing = StoresWhatNoInitializerCan(sides, positionalCtor, hasParameterlessCtor, targetWritableMembers);
        var usePositional = positionalCtor is not null &&
            (!hasParameterlessCtor || storing || IsRecordPositionalConstructor(targetType, positionalCtor));

        var ctorArgs = new List<string>();
        var coveredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (usePositional)
        {
            touched.Add(positionalCtor!);
            foreach (var p in positionalCtor!.Parameters)
            {
                if (!TryMatchParameter(sides, p, storing, out var matched, out errorReason, out fixHint))
                {
                    return false;
                }

                NoteTouched(compilation, matched!, p.Type, touched);

                ctorArgs.Add($"{sourceParamExpr}.{EscapeIdentifier(matched!.Name)}");
                bound.Add(matched.Symbol);
                NoteNonDefaultSource(sourceType, targetType, p.Name, matched.Name, sourceParamExpr, sourceRequires);
                coveredNames.Add(p.Name);
            }
        }
        else if (!hasParameterlessCtor)
        {
            // No parameterless constructor and no fully-matching positional constructor; diagnose the first accessible non-copy ctor.
            var candidate = accessibleCtors.OrderBy(c => c.Parameters.Length).FirstOrDefault();
            if (candidate is null)
            {
                errorReason = $"Target type `{targetType.Name}` has no accessible constructor for `[MapTo]`.";
                fixHint = $"Expose a public/internal constructor on `{targetType.Name}`.";
                return false;
            }

            foreach (var p in candidate.Parameters)
            {
                if (!TryMatchSourceMember(sides, p.Name, p.Type, out _, out errorReason, out fixHint))
                {
                    return false;
                }
            }

            errorReason = $"Could not select a constructor on `{targetType.Name}` for `[MapTo]`.";
            fixHint = $"Ensure `{sourceType.Name}` exposes readable properties matching `{targetType.Name}`.";
            return false;
        }
        else
        {
            touched.Add(accessibleCtors.First(c => c.Parameters.Length == 0));
        }

        var initAssignments = new List<string>();
        foreach (var tm in targetWritableMembers)
        {
            if (IsAlreadySet(coveredNames, tm, storing))
            {
                continue;
            }

            if (!TryMatchSourceMember(sides, tm.Name, tm.Type, out var matched, out errorReason, out fixHint))
            {
                return false;
            }

            NoteTouched(compilation, matched!, tm.Type, touched);
            if (tm.Symbol is IPropertySymbol { SetMethod: { } setter })
            {
                touched.Add(setter);
            }

            initAssignments.Add($"{EscapeIdentifier(tm.Name)} = {sourceParamExpr}.{EscapeIdentifier(matched!.Name)}");
            bound.Add(tm.Symbol);
            bound.Add(matched.Symbol);
            NoteNonDefaultSource(sourceType, targetType, tm.Name, matched.Name, sourceParamExpr, sourceRequires);
            coveredNames.Add(tm.Name);
        }

        if (ctorArgs.Count == 0 && initAssignments.Count == 0)
        {
            errorReason = $"Target type `{targetType.Name}` has no mappable constructor parameters or writable properties/fields for `[MapTo]`.";
            fixHint = $"Add positional parameters or `init`/`set` properties to `{targetType.Name}`.";
            return false;
        }

        var targetGlobal = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (ctorArgs.Count > 0 && initAssignments.Count > 0)
        {
            projectionExpr = $"new {targetGlobal}({string.Join(", ", ctorArgs)}) {{ {string.Join(", ", initAssignments)} }}";
        }
        else if (ctorArgs.Count > 0)
        {
            projectionExpr = $"new {targetGlobal}({string.Join(", ", ctorArgs)})";
        }
        else
        {
            projectionExpr = $"new {targetGlobal} {{ {string.Join(", ", initAssignments)} }}";
        }

        return true;
    }

    /// <summary>The two types of one projection, and the members it may read.</summary>
    private sealed record Sides(
        Compilation Compilation, INamedTypeSymbol Source, Dictionary<string, SourceMember> Members, INamedTypeSymbol Target);

    private static bool TryMatchSourceMember(
        Sides sides,
        string targetMemberName,
        ITypeSymbol targetMemberType,
        out SourceMember? matched,
        out string? errorReason,
        out string? fixHint)
    {
        var (compilation, sourceType, sourceMembers, targetType) = sides;
        matched = null;
        errorReason = null;
        fixHint = null;

        if (!sourceMembers.TryGetValue(targetMemberName, out var exact))
        {
            exact = sourceMembers.Values.FirstOrDefault(m =>
                string.Equals(m.Name, targetMemberName, StringComparison.OrdinalIgnoreCase));
        }

        if (exact is null)
        {
            errorReason = $"Target member `{targetType.Name}.{targetMemberName}` has no matching readable property or field on `{sourceType.Name}`.";
            fixHint = $"Add a readable `{targetMemberName}` property to `{sourceType.Name}` or write an explicit `[Verifiable]` mapping helper.";
            return false;
        }

        var conv = compilation.ClassifyConversion(exact.Type, targetMemberType);
        if (!conv.IsImplicit)
        {
            var srcDisp = exact.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var dstDisp = targetMemberType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            errorReason = $"Cannot map `{sourceType.Name}.{exact.Name}` (`{srcDisp}`) to `{targetType.Name}.{targetMemberName}` (`{dstDisp}`) without an implicit conversion.";
            fixHint = TypeRefHelper.TryGetConstrainedUnderlyingType(targetMemberType, out _)
                ? $"Use `[InboundPort]` to validate and marshal raw `{srcDisp}` inputs into constrained type `{dstDisp}`."
                : $"Align the property types or write an explicit `[Verifiable]` projection method.";
            return false;
        }

        if (NullabilityNarrowing(exact.Type, targetMemberType) is { } narrowed)
        {
            // An implicit conversion ignores nullability, so `string?` (or `string` where nullable annotations are off, or
            // `ImmutableList<Square?>`) converts to a non-nullable `string` (`ImmutableList<Square>`) and would put a null
            // where the target promises none (#321).
            var srcDisp = exact.Type.ToDisplayString(NullableMinimalFormat);
            var dstDisp = targetMemberType.ToDisplayString(NullableMinimalFormat);
            errorReason = $"Cannot map `{sourceType.Name}.{exact.Name}` (`{srcDisp}`) to `{targetType.Name}.{targetMemberName}` (`{dstDisp}`): {narrowed}.";
            fixHint = $"Make `{targetType.Name}.{targetMemberName}` nullable at that position, annotate `{sourceType.Name}.{exact.Name}` with `#nullable enable`, or validate/coalesce nulls in an explicit `[Verifiable]` method or `[InboundPort]`.";
            return false;
        }

        matched = exact;
        return true;
    }

    private static readonly SymbolDisplayFormat NullableMinimalFormat =
        SymbolDisplayFormat.MinimallyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.MinimallyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Why a value of <paramref name="source"/> may hold a null where <paramref name="target"/> promises none, at any depth
    /// (a type argument, a tuple element, an array's element), or null when it cannot (#321). A reference type that is
    /// nullable (<c>T?</c>) or oblivious (declared where nullable annotations are off) may be null; only a not-annotated
    /// one may not. Where the two types are not the same generic type (a conversion to a base type or an interface), the
    /// base type or interface of <paramref name="source"/> that is the target's is compared; one that is not found (a
    /// user-defined conversion) is refused when the target has a non-nullable reference type argument.
    /// </summary>
    internal static string? NullabilityNarrowing(ITypeSymbol source, ITypeSymbol target)
    {
        // A Nullable<T> boxes to null when it has no value, so `int?` to `object` or `IComparable` narrows too.
        if (target.IsReferenceType && target.NullableAnnotation == NullableAnnotation.NotAnnotated &&
            source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            return $"`{source.ToDisplayString(NullableMinimalFormat)}` boxes to null when it has no value, where `{target.ToDisplayString(NullableMinimalFormat)}` may not be null";
        }

        if (target.IsReferenceType && target.NullableAnnotation == NullableAnnotation.NotAnnotated &&
            !source.IsValueType && source.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            return source.NullableAnnotation == NullableAnnotation.Annotated
                ? $"`{source.ToDisplayString(NullableMinimalFormat)}` may be null where `{target.ToDisplayString(NullableMinimalFormat)}` may not"
                : $"`{source.ToDisplayString(NullableMinimalFormat)}` is declared without nullable annotations, so it may be null where `{target.ToDisplayString(NullableMinimalFormat)}` may not";
        }

        switch (target)
        {
            case IArrayTypeSymbol targetArray when source is IArrayTypeSymbol sourceArray:
                return NullabilityNarrowing(sourceArray.ElementType, targetArray.ElementType);
            case IArrayTypeSymbol targetArray:
                return HasNonNullableReference(targetArray.ElementType) ? "the conversion may put a null element where the target's elements may not be null" : null;
            case INamedTypeSymbol { TypeArguments.Length: > 0 } targetNamed:
                var matching = MatchingGenericType(source, targetNamed);
                if (matching is null)
                {
                    return targetNamed.TypeArguments.Any(HasNonNullableReference)
                        ? "the conversion is not one whose nullability of type arguments can be compared, and the target's type arguments may not be null"
                        : null;
                }

                for (var i = 0; i < targetNamed.TypeArguments.Length; i++)
                {
                    if (NullabilityNarrowing(matching.TypeArguments[i], targetNamed.TypeArguments[i]) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>The type of <paramref name="source"/>'s own, base types or interfaces (or the type in a <c>Nullable</c>) that is <paramref name="target"/>'s generic type.</summary>
    private static INamedTypeSymbol? MatchingGenericType(ITypeSymbol source, INamedTypeSymbol target)
    {
        if (source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
            target.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            source = nullable.TypeArguments[0];
        }

        for (var cur = source as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, target.OriginalDefinition))
            {
                return cur;
            }
        }

        return source.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, target.OriginalDefinition));
    }

    /// <summary>Whether <paramref name="type"/> is, or has at any depth, a reference type that may not be null.</summary>
    private static bool HasNonNullableReference(ITypeSymbol type)
    {
        if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.NotAnnotated)
        {
            return true;
        }

        return type switch
        {
            IArrayTypeSymbol array => HasNonNullableReference(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(HasNonNullableReference),
            _ => false,
        };
    }

    private const string NonDefaultRequiresBecause =
        "A [NonDefault] target member cannot receive default(ImmutableArray).";

    /// <summary>
    /// The metadata of the extension method <paramref name="memberId"/> of the mappings class <paramref name="mappingsClass"/>:
    /// its body, its preconditions, and its <c>Checked</c> entry when <paramref name="runsOnlyCheckedCode"/>.
    /// </summary>
    private static void AppendTypeMappingMetadata(
        StringBuilder sb, Compilation compilation, string mappingsClass, string memberId, string projectionExpr, List<string> sourceRequires, bool runsOnlyCheckedCode)
    {
        sb.Append("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(")
            .Append(TypeRefHelper.EscapeStringLiteral(memberId))
            .Append(", \"Body\", ")
            .Append(TypeRefHelper.EscapeStringLiteral(projectionExpr))
            .AppendLine(")]");
        AppendRequiresMetadata(sb, memberId, sourceRequires);
        if (runsOnlyCheckedCode)
        {
            AppendCheckedMetadata(sb, memberId);
        }

        // The mappings class is all generated (unless the project declares a part of it), so its static
        // initialization runs no code but this.
        if (compilation.GetTypeByMetadataName(mappingsClass) is null)
        {
            AppendCheckedMetadata(sb, $"T:{mappingsClass}");
        }
    }

    private static void AppendRequiresMetadata(StringBuilder sb, string memberId, List<string> sourceRequires)
    {
        foreach (var req in sourceRequires)
        {
            sb.Append("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(")
                .Append(TypeRefHelper.EscapeStringLiteral(memberId))
                .Append(", \"Requires\", ")
                .Append(TypeRefHelper.EscapeStringLiteral(req))
                .Append(", ")
                .Append(TypeRefHelper.EscapeStringLiteral(NonDefaultRequiresBecause))
                .AppendLine(")]");
        }
    }

    /// <summary>
    /// Records the generated member as checked (#250), so callers in other assemblies may rely on it. The analyzers prove
    /// the projection like the project's own code (it is not on the exempt list, #332), so the entry rests on that proof,
    /// as a hand-written member's does; and only when <see cref="RunsOnlyCheckedCode"/>: the projection calls a
    /// constructor, getters and setters that may be anyone's.
    /// </summary>
    private static void AppendCheckedMetadata(StringBuilder sb, string memberId) =>
        sb.Append("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(")
            .Append(TypeRefHelper.EscapeStringLiteral(memberId))
            .Append(", \"Checked\", \"true\")]")
            .AppendLine();

    /// <summary>
    /// Whether every member the projection runs is checked or trusted (<see cref="ContractMetadataGenerator.IsCheckedOrTrusted"/>):
    /// the target's constructor and its static initialization, the getter of every source property it reads, the setter
    /// of every target property it sets and any conversion operator on the way.
    /// </summary>
    private static bool RunsOnlyCheckedCode(Compilation compilation, INamedTypeSymbol targetType, List<IMethodSymbol> touched)
    {
        var context = new ContractMetadataGenerator.CheckContext(compilation.Assembly);
        return !context.HasHandWrittenMetadata &&
            ContractMetadataGenerator.IsStaticInitializationChecked(targetType, context) &&
            touched.TrueForAll(m => ContractMetadataGenerator.IsCheckedOrTrusted(m, context));
    }

    private const string BindingFix =
        "Give the target one constructor (and members) the projection binds to unambiguously, or write an explicit `[Verifiable]` mapping method.";

    /// <summary>
    /// Why the projection in <paramref name="generatedSource"/>, once the file is added to <paramref name="compilation"/>,
    /// does not run what it was built from (#354), or null: the object creation must bind to the constructor chosen
    /// (the first of <paramref name="touched"/>), each argument and initializer to the member in <paramref name="bound"/>
    /// at its place, and a user-defined conversion only to one in <paramref name="touched"/>. The projection is written
    /// as text, and the file's code and its <c>Body</c> entry are that text: overload resolution, not this generator,
    /// decides what it calls. A better constructor overload (a constructor of the project, or of another generator's output
    /// when the analyzer replays this generator on the whole compilation) would run code the entries do not describe.
    /// </summary>
    private static string? ProjectionBindingProblem(Compilation compilation, string generatedSource, List<IMethodSymbol> touched, List<ISymbol> bound, System.Threading.CancellationToken cancellationToken)
    {
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(generatedSource, options, cancellationToken: cancellationToken);
        var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
        if (tree.GetRoot(cancellationToken).DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().FirstOrDefault() is not { } creation)
        {
            return "The generated projection creates no object.";
        }

        var constructor = touched[0];
        if (!SameMember(model.GetSymbolInfo(creation, cancellationToken).Symbol, constructor))
        {
            return $"The projection `{creation.ToString()}` binds to {Shown(model.GetSymbolInfo(creation, cancellationToken).Symbol)}, not to the constructor `{constructor.ToDisplayString()}` it was built for, so its code and the contract it exports would describe different constructors.";
        }

        var parts = (creation.ArgumentList?.Arguments.Select(a => a.Expression) ?? [])
            .Concat(creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>().SelectMany(a => new[] { a.Left, a.Right }) ?? [])
            .ToList();
        var touchedIds = new HashSet<string>(touched.Select(m => m.OriginalDefinition.GetDocumentationCommentId() ?? string.Empty), StringComparer.Ordinal);
        for (var i = 0; i < parts.Count; i++)
        {
            var symbol = model.GetSymbolInfo(parts[i], cancellationToken).Symbol;
            if (i >= bound.Count || !SameMember(symbol, bound[i]))
            {
                return $"`{parts[i].ToString()}` in the projection binds to {Shown(symbol)}, not to the member it was built for.";
            }

            if (model.GetConversion(parts[i], cancellationToken) is { IsUserDefined: true, MethodSymbol: { } conversion } &&
                !touchedIds.Contains(conversion.OriginalDefinition.GetDocumentationCommentId() ?? string.Empty))
            {
                return $"`{parts[i].ToString()}` in the projection converts through `{conversion.ToDisplayString()}`, which it was not built for.";
            }
        }

        return parts.Count == bound.Count ? null : "The generated projection does not read the members it was built for.";
    }

    /// <summary>
    /// Whether every member the projection binds (<paramref name="touched"/>, <paramref name="bound"/>) is public, in public
    /// types: only then does its <c>Body</c> entry bind to the same members in every assembly that can call a public
    /// mapping (#354). A caller sees fewer members than the generated code does, so where the code binds to an internal
    /// constructor or member, the caller would bind the same text to a public overload, or to nothing. With such a member
    /// the mapping exports no entries, and other assemblies treat it as unchecked.
    /// </summary>
    private static bool OnlyPublicMembers(List<IMethodSymbol> touched, List<ISymbol> bound) =>
        touched.Cast<ISymbol>().Concat(bound).All(static member =>
        {
            for (var cur = member; cur is not null and not INamespaceSymbol and not IModuleSymbol; cur = cur.ContainingSymbol)
            {
                if (cur.DeclaredAccessibility != Accessibility.Public)
                {
                    return false;
                }
            }

            return true;
        });

    /// <summary>Whether <paramref name="bound"/> (of one compilation) is the member <paramref name="expected"/> (of another).</summary>
    private static bool SameMember(ISymbol? bound, ISymbol expected) =>
        bound?.OriginalDefinition.GetDocumentationCommentId() is { Length: > 0 } id &&
        string.Equals(id, expected.OriginalDefinition.GetDocumentationCommentId(), StringComparison.Ordinal);

    private static string Shown(ISymbol? symbol) => symbol is null ? "nothing" : $"`{symbol.ToDisplayString()}`";

    /// <summary>Notes the members reading <paramref name="source"/> as a <paramref name="targetType"/> runs: its getter and a user-defined conversion.</summary>
    private static void NoteTouched(Compilation compilation, SourceMember source, ITypeSymbol targetType, List<IMethodSymbol> touched)
    {
        if (source.Symbol is IPropertySymbol { GetMethod: { } getter })
        {
            touched.Add(getter);
        }

        if (compilation.ClassifyConversion(source.Type, targetType) is { IsUserDefined: true, MethodSymbol: { } conversion })
        {
            touched.Add(conversion);
        }
    }

    /// <summary>Writes the rest of the signature line and the body: an expression, or a block that starts with the requirements.</summary>
    private static void AppendProjectionBody(StringBuilder sb, string indent, string projectionExpr, List<string> sourceRequires)
    {
        if (sourceRequires.Count == 0)
        {
            sb.AppendLine(" =>");
            sb.Append(indent).Append("    ").Append(projectionExpr).AppendLine(";");
            return;
        }

        sb.AppendLine();
        sb.Append(indent).AppendLine("{");
        foreach (var req in sourceRequires)
        {
            sb.Append(indent).Append("    global::Verifiable.Contracts.Spec.Requires(")
                .Append(req).Append(", ")
                .Append(TypeRefHelper.EscapeStringLiteral(NonDefaultRequiresBecause))
                .AppendLine(");");
        }
        sb.Append(indent).Append("    return ").Append(projectionExpr).AppendLine(";");
        sb.Append(indent).AppendLine("}");
    }

    /// <summary>
    /// A <c>[NonDefault]</c> target array is assumed initialized by every analysed caller. Unless the source member is
    /// itself <c>[NonDefault]</c>, the projection therefore requires <c>!source.Member.IsDefault</c>, which the callers of
    /// the generated method must then prove, and which the analyzers check the projection against, as they prove it (#332).
    /// </summary>
    private static void NoteNonDefaultSource(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        string targetMemberName,
        string sourceMemberName,
        string sourceParamExpr,
        List<string> sourceRequires)
    {
        if (IsNonDefaultImmutableArrayMember(targetType, targetMemberName) &&
            !IsNonDefaultImmutableArrayMember(sourceType, sourceMemberName))
        {
            sourceRequires.Add($"!{sourceParamExpr}.{EscapeIdentifier(sourceMemberName)}.IsDefault");
        }
    }

    private static bool IsNonDefaultImmutableArrayMember(INamedTypeSymbol type, string memberName)
    {
        foreach (var cur in BuildHierarchy(type))
        {
            foreach (var member in cur.GetMembers().Where(m =>
                         string.Equals(m.Name, memberName, StringComparison.OrdinalIgnoreCase)))
            {
                var memberType = member switch
                {
                    IPropertySymbol p => p.Type,
                    IFieldSymbol f => f.Type,
                    _ => null
                };
                if (memberType is INamedTypeSymbol { IsGenericType: true } named &&
                    string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(named), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal) &&
                    HasNonDefaultAttribute(member))
                {
                    return true;
                }
            }

            // Positional record parameters carry the attribute on the primary constructor parameter.
            foreach (var ctor in cur.InstanceConstructors)
            {
                foreach (var p in ctor.Parameters)
                {
                    if (string.Equals(p.Name, memberName, StringComparison.OrdinalIgnoreCase) &&
                        HasNonDefaultAttribute(p) &&
                        p.Type is INamedTypeSymbol { IsGenericType: true } pt &&
                        string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(pt), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool HasNonDefaultAttribute(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(a.AttributeClass), TypeRefHelper.NonDefaultAttributeMetadataName, StringComparison.Ordinal));

    private static Dictionary<string, SourceMember> CollectReadableSourceMembers(
        INamedTypeSymbol sourceType,
        IAssemblySymbol currentAssembly)
    {
        var result = new Dictionary<string, SourceMember>(StringComparer.Ordinal);
        var hierarchy = BuildHierarchy(sourceType);
        foreach (var cur in hierarchy)
        {
            foreach (var prop in cur.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsStatic || prop.IsIndexer || prop.Name == "EqualityContract" ||
                    prop.GetMethod is null ||
                    !IsAccessibleFromCompilation(prop.GetMethod, currentAssembly) ||
                    TypeRefHelper.HasGhostAttribute(prop) ||
                    TypeRefHelper.HasInvariantAttribute(prop))
                {
                    continue;
                }

                result[prop.Name] = new SourceMember(prop.Name, prop.Type, prop);
            }

            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsImplicitlyDeclared || field.AssociatedSymbol is not null ||
                    !IsAccessibleFromCompilation(field, currentAssembly) ||
                    TypeRefHelper.HasGhostAttribute(field))
                {
                    continue;
                }

                result[field.Name] = new SourceMember(field.Name, field.Type, field);
            }
        }

        return result;
    }

    private static List<TargetMember> CollectWritableTargetMembers(
        INamedTypeSymbol targetType,
        IAssemblySymbol currentAssembly)
    {
        var result = new List<TargetMember>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hierarchy = BuildHierarchy(targetType);
        foreach (var cur in hierarchy)
        {
            foreach (var prop in cur.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsStatic || prop.IsIndexer || prop.Name == "EqualityContract" ||
                    prop.SetMethod is null ||
                    !IsAccessibleFromCompilation(prop.SetMethod, currentAssembly) ||
                    TypeRefHelper.HasGhostAttribute(prop) ||
                    TypeRefHelper.HasInvariantAttribute(prop))
                {
                    continue;
                }

                if (seen.Add(prop.Name))
                {
                    result.Add(new TargetMember(prop.Name, prop.Type, prop.IsRequired, prop));
                }
            }

            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsReadOnly || field.IsConst ||
                    field.IsImplicitlyDeclared || field.AssociatedSymbol is not null ||
                    !IsAccessibleFromCompilation(field, currentAssembly) ||
                    TypeRefHelper.HasGhostAttribute(field))
                {
                    continue;
                }

                if (seen.Add(field.Name))
                {
                    result.Add(new TargetMember(field.Name, field.Type, field.IsRequired, field));
                }
            }
        }

        return result;
    }

    private static IMethodSymbol? SelectBestPositionalConstructor(
        INamedTypeSymbol targetType,
        List<IMethodSymbol> accessibleCtors,
        Dictionary<string, SourceMember> sourceMembers)
    {
        var nonEmpty = accessibleCtors.Where(c => c.Parameters.Length > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            return null;
        }

        var recordPrimary = nonEmpty.FirstOrDefault(c => IsRecordPositionalConstructor(targetType, c));
        if (recordPrimary is not null)
        {
            return recordPrimary;
        }

        return nonEmpty
            .OrderByDescending(c => c.Parameters.Count(p =>
                sourceMembers.ContainsKey(p.Name) ||
                sourceMembers.Keys.Any(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase))))
            .ThenByDescending(c => c.Parameters.Length)
            .FirstOrDefault();
    }

    private static bool IsRecordPositionalConstructor(INamedTypeSymbol targetType, IMethodSymbol ctor)
    {
        if (ctor.Parameters.Length == 0 || IsCopyConstructor(targetType, ctor))
        {
            return false;
        }

        var isRecord = targetType.IsRecord ||
            targetType.GetMembers("PrintMembers").OfType<IMethodSymbol>().Any() ||
            (targetType.IsValueType &&
             targetType.GetMembers("Deconstruct").OfType<IMethodSymbol>().Any(m => m.Parameters.Length == ctor.Parameters.Length));

        if (!isRecord)
        {
            return false;
        }

        return ctor.Parameters.All(p =>
            targetType.GetMembers(p.Name).OfType<IPropertySymbol>().Any(prop =>
                !prop.IsStatic && SymbolEqualityComparer.Default.Equals(prop.Type, p.Type)));
    }

    /// <summary>
    /// Whether <paramref name="ctor"/>, beside a parameterless one, stores each parameter in its property
    /// (<see cref="StoresEveryMappedPart"/>) and one of those properties is one no object initializer can set.
    /// </summary>
    private static bool StoresWhatNoInitializerCan(Sides sides, IMethodSymbol? ctor, bool besideParameterless, List<TargetMember> writable) =>
        besideParameterless && ctor is not null &&
        StoresEveryMappedPart(sides.Target, ctor, sides.Members) &&
        ctor.Parameters.Any(p => !writable.Exists(w => w.Name == PropertyFor(sides.Target, p)!.Name));

    /// <summary>
    /// Whether the initializer leaves <paramref name="member"/> out: the constructor sets it. C# still asks the initializer
    /// for a required member that a storing constructor has set.
    /// </summary>
    private static bool IsAlreadySet(HashSet<string> covered, TargetMember member, bool storing) =>
        covered.Contains(member.Name) && !(storing && member.IsRequired);

    /// <summary>
    /// The source member of <paramref name="parameter"/>. Where the constructor is used for what it stores, the source
    /// must also suit the property, which may refuse a null that the parameter takes.
    /// </summary>
    private static bool TryMatchParameter(
        Sides sides, IParameterSymbol parameter, bool storing, out SourceMember? matched, out string? errorReason, out string? fixHint) =>
        TryMatchSourceMember(sides, parameter.Name, parameter.Type, out matched, out errorReason, out fixHint) &&
        (!storing || TryMatchSourceMember(sides, parameter.Name, PropertyFor(sides.Target, parameter)!.Type, out matched, out errorReason, out fixHint));

    /// <summary>
    /// Whether <paramref name="ctor"/>, written in this compilation, stores each parameter as it is in the auto property of
    /// its name, and every parameter has a source member. It chains to no constructor, and its body holds only such
    /// assignments (#366): anything else could change what is stored. A target has no rule, so no construction check is
    /// generated for it, and a call that looks like one is not.
    /// </summary>
    private static bool StoresEveryMappedPart(INamedTypeSymbol targetType, IMethodSymbol ctor, Dictionary<string, SourceMember> sourceMembers)
    {
        if (ctor.DeclaringSyntaxReferences.Length != 1 ||
            ctor.DeclaringSyntaxReferences[0].GetSyntax() is not ConstructorDeclarationSyntax { Initializer: null, Body: { } body } ||
            StoredParts(body, ctor) is not { } stored)
        {
            return false;
        }

        return ctor.Parameters.All(p =>
            p.RefKind == RefKind.None && HasSourceMember(sourceMembers, p.Name) && IsStoredInItsProperty(targetType, p, stored));
    }

    private static bool HasSourceMember(Dictionary<string, SourceMember> sourceMembers, string name) =>
        sourceMembers.ContainsKey(name) || sourceMembers.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    private static bool IsStoredInItsProperty(INamedTypeSymbol type, IParameterSymbol parameter, Dictionary<string, string> stored) =>
        PropertyFor(type, parameter) is { } property &&
        stored.TryGetValue(property.Name, out var value) && string.Equals(value, parameter.Name, StringComparison.Ordinal);

    /// <summary>What each member is last assigned in <paramref name="body"/>, or null when the body does more than that.</summary>
    private static Dictionary<string, string>? StoredParts(BlockSyntax body, IMethodSymbol ctor)
    {
        var stored = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var statement in body.Statements)
        {
            var expression = (statement as ExpressionStatementSyntax)?.Expression;
            if (expression is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Right: IdentifierNameSyntax value } assignment ||
                AssignedMember(assignment.Left, ctor) is not { } member)
            {
                return null;
            }

            stored[member] = value.Identifier.ValueText;
        }

        return stored;
    }

    /// <summary>The member <c>this.X</c> or <c>X</c> names; a bare name of a parameter is the parameter, not a member.</summary>
    private static string? AssignedMember(ExpressionSyntax left, IMethodSymbol ctor) => left switch
    {
        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => access.Name.Identifier.ValueText,
        IdentifierNameSyntax name when ctor.Parameters.All(p => p.Name != name.Identifier.ValueText) => name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>The auto property of the parameter's name and type: the exact name first, then the first letter in the other case.</summary>
    private static IPropertySymbol? PropertyFor(INamedTypeSymbol type, IParameterSymbol parameter)
    {
        var first = parameter.Name[0];
        var other = (char.IsUpper(first) ? char.ToLowerInvariant(first) : char.ToUpperInvariant(first)) + parameter.Name.Substring(1);
        var property = type.GetMembers(parameter.Name).Concat(type.GetMembers(other)).OfType<IPropertySymbol>().FirstOrDefault();
        return property is { IsStatic: false, IsVirtual: false, IsOverride: false } &&
            SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type) && IsAutoProperty(property)
                ? property
                : null;
    }

    private static bool IsAutoProperty(IPropertySymbol property) =>
        property.DeclaringSyntaxReferences.Length == 1 &&
        property.DeclaringSyntaxReferences[0].GetSyntax() is PropertyDeclarationSyntax { AccessorList: { } accessors } &&
        accessors.Accessors.All(a => a.Body is null && a.ExpressionBody is null);

    private static bool IsCopyConstructor(INamedTypeSymbol type, IMethodSymbol ctor) =>
        ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type);

    private static List<INamedTypeSymbol> BuildHierarchy(INamedTypeSymbol type)
    {
        var list = new List<INamedTypeSymbol>();
        for (var cur = type;
             cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType;
             cur = cur.BaseType)
        {
            list.Add(cur);
        }

        list.Reverse();
        return list;
    }

    private static bool IsAccessibleFromCompilation(ISymbol symbol, IAssemblySymbol currentAssembly)
    {
        if (symbol.DeclaredAccessibility == Accessibility.Public)
        {
            return true;
        }

        if (symbol.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, currentAssembly))
        {
            return true;
        }

        return false;
    }

    private static Accessibility GetEffectiveTopLevelAccessibility(ISymbol symbol)
    {
        var effective = Accessibility.Public;
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol; cur = cur.ContainingSymbol)
        {
            if (cur.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
            {
                return Accessibility.Private;
            }

            if (cur.DeclaredAccessibility == Accessibility.Internal)
            {
                effective = Accessibility.Internal;
            }
        }

        return effective;
    }

    private static string BuildMappingsClassName(INamedTypeSymbol sourceType)
    {
        var parts = new List<string>();
        for (var cur = sourceType; cur is not null; cur = cur.ContainingType)
        {
            parts.Add(cur.Name);
        }

        parts.Reverse();
        return string.Join("_", parts) + "Mappings";
    }

    private static List<string> GetEnclosingPartialDeclarations(INamedTypeSymbol symbol)
    {
        var list = new List<string>();
        for (var cur = symbol; cur is not null; cur = cur.ContainingType)
        {
            var kind = cur.IsRecord
                ? (cur.IsValueType ? "record struct" : "record class")
                : (cur.IsValueType ? "struct" : "class");
            list.Add($"{kind} {cur.Name}");
        }

        list.Reverse();
        return list;
    }

    private static string FormatAccessibility(Accessibility acc) => acc switch
    {
        Accessibility.Public => "public ",
        Accessibility.Internal => "internal ",
        Accessibility.Private => "private ",
        Accessibility.Protected => "protected ",
        Accessibility.ProtectedOrInternal => "protected internal ",
        Accessibility.ProtectedAndInternal => "private protected ",
        _ => string.Empty
    };

    private static bool CanExportMetadata(Compilation compilation, string visibility)
    {
        if (compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is null)
        {
            return false;
        }

        if (visibility == "public")
        {
            return true;
        }

        // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
        return compilation.Assembly.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InternalsVisibleToAttribute");
    }

    private static string FormatDocIdType(ITypeSymbol type)
    {
        var id = type.GetDocumentationCommentId();
        if (!string.IsNullOrEmpty(id) && id!.Length > 2 && id[1] == ':')
        {
            return id.Substring(2);
        }

        return type.ToDisplayString();
    }

    private static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static void ReportMapToError(
        SourceProductionContext spc,
        Location location,
        string intro,
        string fixHint)
    {
        var msg = ElmGeneratorFormatter.Format(
            "INVALID MAPTO PROJECTION",
            location,
            intro,
            "Why this rule exists: `[MapTo]` generates a complete, type-safe 1:1 field projection that Z3 verifies directly without hidden defaults or lossy casts.",
            fixHint);
        spc.ReportDiagnostic(Diagnostic.Create(
            GeneratorDescriptors.InvalidMapToDeclaration,
            location,
            msg));
    }
}
