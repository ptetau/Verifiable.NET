using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Enforces deterministic, aliasing-free verifiable cage rules (VER001-VER006) on [Verifiable] (errors)
/// and [VerifiableCandidate] (warnings) symbols.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class VerifiableGatekeeperAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [
            VerifiableDescriptors.HeapAliasingOrMutableState,
            VerifiableDescriptors.MutableCollection,
            VerifiableDescriptors.UncheckedInitialization,
            VerifiableDescriptors.NondeterminismOrAmbientAuthority,
            VerifiableDescriptors.DisallowedControlFlow,
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            VerifiableDescriptors.UncheckedRuntimeCall
        ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): only the Verifiable generators' own output is left out, by
        // VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, so hand-written code cannot skip proof by a file name or header.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        context.RegisterSymbolAction(AnalyzeEvent, SymbolKind.Event);
        context.RegisterOperationBlockAction(AnalyzeOperationBlock);
        context.RegisterCompilationAction(RuntimeCalledCode.Report);
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol type) return;
        if (type.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsExemptGeneratedCode(type)) return;

        var scope = VerifiableSymbolHelpers.GetScope(type);
        if (scope == VerificationScope.None) return;

        var isCandidate = scope == VerificationScope.Candidate;
        var loc = type.Locations.FirstOrDefault() ?? Location.None;

        if (type.TypeKind == TypeKind.Class && !type.IsStatic && !type.IsRecord)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_MutableType"),
                $"mutable class '{type.Name}'"));
        }
        else if (type.TypeKind == TypeKind.Struct && !type.IsReadOnly)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_MutableStruct"),
                $"non-readonly struct '{type.Name}'"));
        }

        if (IsDeclaredUnsafe(type))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_Unsafe"),
                $"unsafe type '{type.Name}'"));
        }
    }

    /// <summary>
    /// A field-like event is a hidden mutable delegate field: subscribing changes the object, and a record's
    /// <c>Equals</c> compares it (#146).
    /// </summary>
    private static void AnalyzeEvent(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IEventSymbol evt || evt.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsExemptGeneratedCode(evt))
        {
            return;
        }

        var scope = VerifiableSymbolHelpers.GetScope(evt);
        if (scope == VerificationScope.None)
        {
            return;
        }

        var fieldLike = evt.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is VariableDeclaratorSyntax);
        if (fieldLike)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                evt.Locations.FirstOrDefault() ?? Location.None,
                scope == VerificationScope.Candidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_Event"),
                $"event '{evt.ContainingType?.Name}.{evt.Name}'"));
        }
    }

    /// <summary>The rules on the type of a declaration (a field, property, parameter, return or local) that #146 added.</summary>
    private static void ReportDeclaredType(Action<Diagnostic> report, ITypeSymbol type, Location loc, bool isCandidate, string what)
    {
        if (VerifiableSymbolHelpers.IsUnsafeType(type))
        {
            report(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_Unsafe"),
                $"pointer {what} of type '{type.ToDisplayString()}'"));
        }

        if (VerifiableSymbolHelpers.IsSharedStateType(type, out var shared))
        {
            report(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_SharedState"),
                shared));
        }
    }

    /// <summary>Whether a declaration of <paramref name="symbol"/> carries the <c>unsafe</c> modifier.</summary>
    private static bool IsDeclaredUnsafe(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is MemberDeclarationSyntax member &&
                                                  member.Modifiers.Any(SyntaxKind.UnsafeKeyword));

    private static void AnalyzeProperty(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IPropertySymbol prop) return;
        if (prop.IsImplicitlyDeclared ||
            VerifiableSymbolHelpers.IsSynthesizedRecordMember(prop) ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(prop) ||
            VerifiableSymbolHelpers.HasAttribute(prop, VerifiableSymbolHelpers.GhostAttr))
        {
            return;
        }

        var scope = VerifiableSymbolHelpers.GetScope(prop);
        if (scope == VerificationScope.None) return;

        var isCandidate = scope == VerificationScope.Candidate;
        var loc = prop.Locations.FirstOrDefault() ?? Location.None;

        if (prop.SetMethod is { IsInitOnly: false })
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_SettableProperty"),
                $"settable property '{prop.ContainingType?.Name}.{prop.Name}'"));
        }

        if (IsDelegateType(prop.Type))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_DelegateType"),
                $"{prop.Type.ToDisplayString()}"));
        }

        ReportUnmodelledNumeric(context.ReportDiagnostic, prop.Type, loc, isCandidate);

        if (VerifiableSymbolHelpers.IsMutableCollectionType(prop.Type, out var colDisplay))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.MutableCollection,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                colDisplay));
        }

        if (prop.RefKind != RefKind.None)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_RefReturn"),
                $"ref-returning property '{prop.ContainingType?.Name}.{prop.Name}'"));
        }

        ReportDeclaredType(context.ReportDiagnostic, prop.Type, loc, isCandidate, "property");
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IFieldSymbol field) return;
        if (field.IsImplicitlyDeclared ||
            field.AssociatedSymbol is not null ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(field) ||
            VerifiableSymbolHelpers.HasAttribute(field, VerifiableSymbolHelpers.GhostAttr))
        {
            return;
        }

        var scope = VerifiableSymbolHelpers.GetScope(field);
        if (scope == VerificationScope.None) return;

        var isCandidate = scope == VerificationScope.Candidate;
        var loc = field.Locations.FirstOrDefault() ?? Location.None;

        if (field.IsStatic && !field.IsReadOnly && !field.IsConst)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_StaticField"),
                $"mutable static field '{field.ContainingType?.Name}.{field.Name}'"));
        }
        else if (!field.IsReadOnly && !field.IsConst)
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_MutableField"),
                $"mutable field '{field.ContainingType?.Name}.{field.Name}'"));
        }

        if (IsDelegateType(field.Type))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_DelegateType"),
                $"{field.Type.ToDisplayString()}"));
        }

        ReportUnmodelledNumeric(context.ReportDiagnostic, field.Type, loc, isCandidate);

        if (VerifiableSymbolHelpers.IsMutableCollectionType(field.Type, out var colDisplay))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.MutableCollection,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                colDisplay));
        }

        ReportDeclaredType(context.ReportDiagnostic, field.Type, loc, isCandidate, "field");
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IMethodSymbol method) return;
        if (VerifiableSymbolHelpers.IsSynthesizedRecordMember(method) ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(method) ||
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr))
        {
            return;
        }

        var scope = VerifiableSymbolHelpers.GetScope(method);
        if (scope == VerificationScope.None) return;

        var isCandidate = scope == VerificationScope.Candidate;
        var loc = method.Locations.FirstOrDefault() ?? Location.None;

        if (VerifiableSymbolHelpers.IsExternMethod(method))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Extern"),
                $"{method.ContainingType?.Name}.{method.Name}"));
        }

        if (method.IsAsync || IsTaskLike(method.ReturnType))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.DisallowedControlFlow,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_AsyncTask"),
                method.IsAsync ? "async method" : $"Task-returning method '{method.Name}'"));
        }

        if (VerifiableSymbolHelpers.IsMutableCollectionType(method.ReturnType, out var retCol))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.MutableCollection,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                retCol));
        }

        if (IsDelegateType(method.ReturnType))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_DelegateType"),
                method.ReturnType.ToDisplayString()));
        }

        ReportUnmodelledNumeric(context.ReportDiagnostic, method.ReturnType, loc, isCandidate);

        // An accessor is reported with its property.
        if (method.AssociatedSymbol is not IPropertySymbol)
        {
            if (method.RefKind != RefKind.None)
            {
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.HeapAliasingOrMutableState,
                    loc,
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_RefReturn"),
                    $"ref return of '{method.ContainingType?.Name}.{method.Name}'"));
            }

            ReportDeclaredType(context.ReportDiagnostic, method.ReturnType, loc, isCandidate, "return");
        }

        if (IsDeclaredUnsafe(method))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.HeapAliasingOrMutableState,
                loc,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_Unsafe"),
                $"unsafe method '{method.ContainingType?.Name}.{method.Name}'"));
        }

        foreach (var param in method.Parameters)
        {
            var paramLoc = param.Locations.FirstOrDefault() ?? loc;
            if (param.RefKind is RefKind.Ref or RefKind.Out)
            {
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.HeapAliasingOrMutableState,
                    paramLoc,
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_RefOutParam"),
                    $"{param.RefKind.ToString().ToLowerInvariant()} parameter '{param.Name}'"));
            }

            if (IsDelegateType(param.Type))
            {
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.UnverifiedCallOrDynamic,
                    paramLoc,
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_DelegateType"),
                    $"{param.Type.ToDisplayString()}"));
            }

            ReportUnmodelledNumeric(context.ReportDiagnostic, param.Type, paramLoc, isCandidate);

            if (VerifiableSymbolHelpers.IsMutableCollectionType(param.Type, out var paramCol))
            {
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.MutableCollection,
                    paramLoc,
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                    paramCol));
            }

            if (method.AssociatedSymbol is null)
            {
                ReportDeclaredType(context.ReportDiagnostic, param.Type, paramLoc, isCandidate, "parameter");
            }
        }
    }

    private static void AnalyzeOperationBlock(OperationBlockAnalysisContext context)
    {
        var owning = context.OwningSymbol;
        if (VerifiableSymbolHelpers.IsSynthesizedRecordMember(owning) ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(owning) ||
            VerifiableSymbolHelpers.HasAttribute(owning, VerifiableSymbolHelpers.PureAxiomAttr) ||
            (owning is not IMethodSymbol && VerifiableSymbolHelpers.HasAttribute(owning, VerifiableSymbolHelpers.GhostAttr)))
        {
            return;
        }

        var scope = VerifiableSymbolHelpers.GetScope(owning);
        if (scope == VerificationScope.None) return;

        var isCandidate = scope == VerificationScope.Candidate;

        foreach (var block in context.OperationBlocks)
        {
            // Attribute arguments are compile-time constants (e.g. `Drops = new[] { "Notes" }`), not runtime state.
            if (block.Kind == OperationKind.Attribute ||
                block.Syntax.AncestorsAndSelf().Any(n => n is Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax))
            {
                continue;
            }

            foreach (var op in block.DescendantsAndSelf())
            {
                AnalyzeOperation(context, op, isCandidate);
            }

            // One report per body is enough: every value of such a type in it is mis-modelled the same way.
            if (block.DescendantsAndSelf().FirstOrDefault(o => IsUnmodelledNumericType(o.Type)) is { } unmodelled)
            {
                ReportUnmodelledNumeric(context.ReportDiagnostic, unmodelled.Type, unmodelled.Syntax.GetLocation(), isCandidate);
            }

            // A conversion to or from `dynamic`, or arithmetic on it, is bound at run time like a dynamic call: the binder
            // may round, convert or throw where the model would read the value unchanged (#243 review). One report per
            // body, and none where a dynamic call in it is already reported.
            if (!block.DescendantsAndSelf().Any(IsDynamicDispatch) &&
                block.DescendantsAndSelf().FirstOrDefault(UsesDynamic) is { } dynamicUse)
            {
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.UnverifiedCallOrDynamic,
                    dynamicUse.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Dynamic"),
                    "a 'dynamic' value"));
            }
        }
    }

    private static bool IsDynamicDispatch(IOperation op) =>
        op is IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation or IDynamicObjectCreationOperation;

    private static bool UsesDynamic(IOperation op) =>
        op.Type?.TypeKind == TypeKind.Dynamic || op is IConversionOperation { Operand.Type.TypeKind: TypeKind.Dynamic };

    /// <summary>
    /// The prover has no model of this numeric type (#149): <c>BigInteger</c> is a library struct whose operators it would
    /// read as plain integer arithmetic. Any use in a <c>[Verifiable]</c> cage is refused rather than mis-modelled. (<c>nint</c>
    /// and <c>nuint</c> are modelled at both widths, <c>Int128</c> and <c>UInt128</c> as 128-bit integers, and <c>Half</c> as
    /// IEEE binary16, since #194; each of their members is trusted only as the manifest lists it.)
    /// </summary>
    private static bool IsUnmodelledNumericType(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
            nullable.TypeArguments.Length == 1)
        {
            type = nullable.TypeArguments[0];
        }

        if (type is null) return false;
        // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
        // these names is refused too, which is only stricter; .NET's own types are matched either way.
        return type.ToDisplayString() is "System.Numerics.BigInteger";
    }

    private static void ReportUnmodelledNumeric(Action<Diagnostic> report, ITypeSymbol? type, Location location, bool isCandidate)
    {
        if (!IsUnmodelledNumericType(type)) return;
        report(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            location,
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnmodelledNumeric"),
            type!.ToDisplayString()));
    }

    private static void AnalyzeOperation(
        OperationBlockAnalysisContext context,
        IOperation op,
        bool isCandidate)
    {
        ReportUnexportedPrecondition(context, op, isCandidate);
        ReportUntrustedOperator(context, op, isCandidate);
        ReportHiddenCalls(context, op, isCandidate);
        ReportUnsafeOperation(context, op, isCandidate);
        ReportStaticInitialization(context, op, isCandidate);

        switch (op)
        {
            case IVariableDeclaratorOperation varDecl:
                // A `ref readonly` local is an alias too: a write to what it refers to changes what it reads (#151).
                if (varDecl.Symbol.RefKind != RefKind.None)
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.HeapAliasingOrMutableState,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_RefLocal"),
                        varDecl.Symbol.RefKind == RefKind.Ref ? $"ref local '{varDecl.Symbol.Name}'" : $"ref readonly local '{varDecl.Symbol.Name}'"));
                }

                if (!op.IsImplicit && IsDelegateType(varDecl.Symbol.Type))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_DelegateType"),
                        varDecl.Symbol.Type.ToDisplayString()));
                }

                if (!op.IsImplicit && VerifiableSymbolHelpers.IsMutableCollectionType(varDecl.Symbol.Type, out var localCol))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.MutableCollection,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                        localCol));
                }

                if (!op.IsImplicit)
                {
                    ReportDeclaredType(context.ReportDiagnostic, varDecl.Symbol.Type, op.Syntax.GetLocation(), isCandidate, "local");
                }
                break;

            case IAssignmentOperation assign when !assign.IsImplicit:
                if (assign.Target is IMemberReferenceOperation memberTarget && !IsInsideObjectOrWithInitializer(assign))
                {
                    if (IsConstructorImmutableMemberInit(context.OwningSymbol, memberTarget))
                    {
                        break;
                    }

                    if (memberTarget.Member is IFieldSymbol fs && fs.IsStatic && !fs.IsReadOnly && !fs.IsConst)
                    {
                        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                            VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                            op.Syntax.GetLocation(),
                            isCandidate,
                            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_StaticField"),
                            $"assignment to static field '{fs.Name}'"));
                    }
                    else
                    {
                        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                            VerifiableDescriptors.HeapAliasingOrMutableState,
                            op.Syntax.GetLocation(),
                            isCandidate,
                            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_MemberAssignment"),
                            $"mutation of '{memberTarget.Member.Name}'"));
                    }
                }
                break;

            case IArrayCreationOperation arrCreate:
                if (!(arrCreate.IsImplicit && arrCreate.Parent is IArgumentOperation { Parameter.IsParams: true }) &&
                    !IsRedundantMutableCollectionInitializer(arrCreate))
                {
                    var arrDisplay = arrCreate.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "T[]";
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.MutableCollection,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                        arrDisplay));
                }
                break;

            case IObjectCreationOperation objCreate when objCreate.Type is not null:
                if (VerifiableSymbolHelpers.IsSharedStateType(objCreate.Type, out var sharedCreated))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_SharedState"),
                        $"new {sharedCreated}(...)"));
                }
                else if (IsNondeterministicType(objCreate.Type))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_AmbientAuthority"),
                        $"new {objCreate.Type.Name}()"));
                }
                else if (VerifiableSymbolHelpers.IsMutableCollectionType(objCreate.Type, out var createdCol))
                {
                    if (!IsRedundantMutableCollectionInitializer(objCreate))
                    {
                        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                            VerifiableDescriptors.MutableCollection,
                            op.Syntax.GetLocation(),
                            isCandidate,
                            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER002_MutableCollection"),
                            createdCol));
                    }
                }
                else if (!VerifiableSymbolHelpers.IsModelledFrameworkConstruction(objCreate) &&
                         !IsThrownException(objCreate))
                {
                    // A framework constructor the prover does not model may throw or build a value it cannot see (#131).
                    // An exception made for a `throw` is left to the throw's own diagnostic (VER005).
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
                        $"new {objCreate.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}(...)"));
                }
                else if (objCreate.Constructor is { Parameters.Length: 0 } &&
                         VerifiableSymbolHelpers.HasInvariantOrRefinedContract(objCreate.Type))
                {
                    var fixKind = VerifiableSymbolHelpers.IsConstrainedStruct(objCreate.Type)
                        ? "VER003_NewConstrained"
                        : "VER003_NewInvariant";
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UncheckedInitialization,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", fixKind),
                        objCreate.Type.Name));
                }
                break;

            case IDefaultValueOperation defOp when !defOp.IsImplicit && defOp.Type is not null:
                if (VerifiableSymbolHelpers.HasInvariantOrRefinedContract(defOp.Type))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UncheckedInitialization,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER003_Default"),
                        defOp.Type.Name));
                }
                break;

            case IMemberReferenceOperation memRef:
                if (VerifiableSymbolHelpers.IsNondeterministicMember(memRef.Member, out var memDisplay))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_AmbientAuthority"),
                        memDisplay));
                }
                else if (IsReflectionSymbol(memRef.Member))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Reflection"),
                        $"System.Reflection member '{memRef.Member.Name}'"));
                }
                else if (memRef is IPropertyReferenceOperation propRef &&
                         !VerifiableSymbolHelpers.IsTrustedPropertyGetter(propRef.Property, IsSpecificationUse(propRef, context.OwningSymbol)) &&
                         !Bcl.BclTrust.IsParseProviderArgument(propRef) && !Bcl.BclTrust.IsDefaultComparerReceiver(propRef))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
                        $"property '{propRef.Property.ContainingType?.Name}.{propRef.Property.Name}'"));
                }
                else if (memRef is IFieldReferenceOperation fieldRef &&
                         !IsTrustedFrameworkFieldRead(fieldRef, IsSpecificationUse(fieldRef, context.OwningSymbol)))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
                        $"field '{fieldRef.Field.ContainingType?.Name}.{fieldRef.Field.Name}'"));
                }
                break;

            case IInvocationOperation inv:
                if (VerifiableSymbolHelpers.IsNondeterministicMember(inv.TargetMethod, out var invDisplay))
                {
                    if (inv.Instance is IObjectCreationOperation { Type: { } recvType } && IsNondeterministicType(recvType))
                    {
                        break;
                    }

                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.NondeterminismOrAmbientAuthority,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER004_AmbientAuthority"),
                        invDisplay));
                }
                else if (inv.TargetMethod.MethodKind == MethodKind.DelegateInvoke)
                {
                    // Allow pure LINQ predicate lambdas inside Enumerable calls; disallow standalone unanalyzed delegate calls
                    if (!IsDirectLinqCallbackInvocation(inv))
                    {
                        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                            VerifiableDescriptors.UnverifiedCallOrDynamic,
                            op.Syntax.GetLocation(),
                            isCandidate,
                            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Delegate"),
                            "delegate invocation"));
                    }
                }
                else if (inv.TargetMethod.MethodKind == MethodKind.LocalFunction)
                {
                    // The declaration itself is rejected below (VER005_LocalFunction); nothing more to say per call.
                }
                else if (HoleCatalog.IsHole(inv.TargetMethod))
                {
                    // An unfilled body: HoleAnalyzer reports it as VER408, so it is not also an unverified call (#93).
                }
                else if (IsReflectionSymbol(inv.TargetMethod))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Reflection"),
                        $"System.Reflection call '{inv.TargetMethod.Name}'"));
                }
                else if (VerifiableSymbolHelpers.HasAttribute(inv.TargetMethod, VerifiableSymbolHelpers.GhostAttr) &&
                         !IsSpecificationUse(inv, context.OwningSymbol) && !VerifiableSymbolHelpers.IsGhostLemma(inv.TargetMethod, strippedAtRunTime: true))
                {
                    // A [Ghost] member in code: only a lemma, whose call the compiler removes, may be called there (#203).
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_GhostCall"),
                        $"{inv.TargetMethod.ContainingType?.Name}.{inv.TargetMethod.Name}(...)"));
                }
                else if (!VerifiableSymbolHelpers.HasAttribute(inv.TargetMethod, VerifiableSymbolHelpers.GhostAttr) &&
                         !MayCall(context.Compilation.Assembly, inv.TargetMethod, inv, IsSpecificationUse(inv, context.OwningSymbol)))
                {
                    var calleeDisplay = $"{inv.TargetMethod.ContainingType?.Name}.{inv.TargetMethod.Name}(...)";
                    var isCultureParse = IsCultureSensitiveParseMethod(inv.TargetMethod);
                    var fixKind = isCultureParse ? "VER006_CultureSensitiveParse" : "VER006_UnverifiedCall";
                    // A location in another compilation (a project reference) cannot be reported here (AD0001).
                    var calleeLoc = !isCultureParse ? inv.TargetMethod.Locations.FirstOrDefault(l => l.IsInSource && context.Compilation.ContainsSyntaxTree(l.SourceTree)) : null;
                    var calleeHeading = calleeLoc is not null
                        ? $"Callee `{inv.TargetMethod.ContainingType?.Name}.{inv.TargetMethod.Name}` is declared here (not `[Verifiable]`):"
                        : null;

                    context.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                        VerifiableDescriptors.UnverifiedCallOrDynamic,
                        op.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", fixKind),
                        calleeLoc,
                        calleeHeading,
                        calleeDisplay));
                }
                break;

            case IDynamicInvocationOperation:
            case IDynamicMemberReferenceOperation:
            case IDynamicIndexerAccessOperation:
            case IDynamicObjectCreationOperation:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.UnverifiedCallOrDynamic,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_Dynamic"),
                    "dynamic dispatch"));
                break;

            case ILocalFunctionOperation localFn:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_LocalFunction"),
                    localFn.Symbol.Name));
                break;

            case IAwaitOperation:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_Await"),
                    "await expression"));
                break;

            case IThrowOperation when !op.IsImplicit:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_Throw"),
                    "throw statement/expression"));
                break;

            case ITryOperation:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_TryCatch"),
                    "try/catch block"));
                break;

            case ILockOperation:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_Lock"),
                    "lock statement"));
                break;

            case IBranchOperation branch when branch.BranchKind == BranchKind.GoTo && branch.Syntax is GotoStatementSyntax:
                context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                    VerifiableDescriptors.DisallowedControlFlow,
                    op.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_Goto"),
                    "goto statement"));
                break;

            case IWhileLoopOperation whileOp:
                if (!LoopHasSpecAnnotation(whileOp.Body) && whileOp.Syntax is WhileStatementSyntax or DoStatementSyntax)
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.DisallowedControlFlow,
                        whileOp.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_UnannotatedLoop"),
                        whileOp.Syntax is DoStatementSyntax ? "unannotated do-while loop" : "unannotated while loop"));
                }
                break;

            case IForEachLoopOperation foreachOp:
                if (!LoopHasSpecAnnotation(foreachOp.Body))
                {
                    context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                        VerifiableDescriptors.DisallowedControlFlow,
                        foreachOp.Syntax.GetLocation(),
                        isCandidate,
                        ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER005_UnannotatedLoop"),
                        "unannotated foreach loop"));
                }
                break;
        }
    }

    /// <summary>The exception object of a <c>throw</c> (through any implicit conversion to <c>Exception</c>).</summary>
    private static bool IsThrownException(IOperation creation)
    {
        var cur = creation.Parent;
        while (cur is IConversionOperation { IsImplicit: true })
        {
            cur = cur.Parent;
        }

        return cur is IThrowOperation;
    }

    private static bool IsRedundantMutableCollectionInitializer(IOperation creationOp)
    {
        if (creationOp.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } &&
            !declarator.IsImplicit &&
            VerifiableSymbolHelpers.IsMutableCollectionType(declarator.Symbol.Type, out _))
        {
            return SymbolEqualityComparer.Default.Equals(declarator.Symbol.Type, creationOp.Type);
        }

        return false;
    }

    private static bool IsCultureSensitiveParseMethod(IMethodSymbol method) =>
        method.IsStatic &&
        method.Name is "Parse" or "TryParse" &&
        method.ContainingType?.SpecialType is
            SpecialType.System_Int32 or
            SpecialType.System_Int64 or
            SpecialType.System_Decimal or
            SpecialType.System_Double or
            SpecialType.System_Single or
            SpecialType.System_DateTime;
    private static bool IsConstructorImmutableMemberInit(ISymbol owningSymbol, IMemberReferenceOperation memberTarget)
    {
        if (owningSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor })
        {
            return false;
        }

        if (memberTarget.Instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance })
        {
            return false;
        }

        return memberTarget.Member switch
        {
            IFieldSymbol fs => fs.IsReadOnly,
            IPropertySymbol ps => ps.SetMethod is null || ps.SetMethod.IsInitOnly,
            _ => false
        };
    }

    /// <summary>
    /// Whether verified code may read the framework field <paramref name="fieldRef"/> (#131): a constant (an enum member,
    /// <c>int.MaxValue</c>) or a tuple's element field (<c>t.Item1</c>, <c>t.Name</c>: the compiler's tuple shape, which the
    /// model stores like any composite field) always; any other framework field only when the manifest lists it for the
    /// context (<c>string.Empty</c>, <c>Guid.Empty</c>, <c>DateTime.MinValue</c>, <c>ImmutableArray&lt;T&gt;.Empty</c>). A field
    /// outside the framework is not judged here.
    /// </summary>
    private static bool IsTrustedFrameworkFieldRead(IFieldReferenceOperation fieldRef, bool inSpecification)
    {
        var field = fieldRef.Field;
        if (field.IsConst || !DotNetIdentity.DeclaresMember(field) ||
            field.ContainingType is { IsTupleType: true } || field.CorrespondingTupleField is not null ||
            (fieldRef.Parent is IAssignmentOperation assignment && assignment.Target == fieldRef))
        {
            return true;
        }

        return Bcl.BclTrust.IsTrusted(field, inSpecification ? Bcl.BclUse.Spec : Bcl.BclUse.Code, fieldRef);
    }

    private static bool IsSpecificationUse(IOperation op, ISymbol owningSymbol)
    {
        if (VerifiableSymbolHelpers.HasAttribute(owningSymbol, VerifiableSymbolHelpers.GhostAttr) ||
            VerifiableSymbolHelpers.HasAttribute(owningSymbol, VerifiableSymbolHelpers.InvariantAttr))
            return true;
        for (var parent = op.Parent; parent is not null; parent = parent.Parent)
            if (parent is IInvocationOperation inv && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static bool LoopHasSpecAnnotation(IOperation body)
    {
        var stack = new Stack<IOperation>();
        stack.Push(body);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur is IInvocationOperation inv &&
                (VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "LoopInvariant") ||
                 VerifiableSymbolHelpers.IsSpecCall(inv.TargetMethod, "Decreases")))
            {
                return true;
            }

            foreach (var child in cur.ChildOperations)
            {
                if (child is not ILoopOperation)
                {
                    stack.Push(child);
                }
            }
        }
        return false;
    }

    private static bool IsInsideObjectOrWithInitializer(IOperation assign)
    {
        for (var cur = assign.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IObjectOrCollectionInitializerOperation or IWithOperation)
            {
                return true;
            }
            if (cur is IBlockOperation)
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>A delegate type (<c>Func&lt;&gt;</c>, <c>Action&lt;&gt;</c>, ...), possibly nullable: opaque code the prover cannot see into.</summary>
    internal static bool IsDelegateType(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
            nullable.TypeArguments.Length == 1)
        {
            type = nullable.TypeArguments[0];
        }

        return type is { TypeKind: TypeKind.Delegate };
    }

    private static bool IsTaskLike(ITypeSymbol type)
    {
        // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
        // these names is refused too, which is only stricter; .NET's own types are matched either way.
        var full = type.OriginalDefinition.ToDisplayString();
        return full is
            "System.Threading.Tasks.Task" or
            "System.Threading.Tasks.Task<TResult>" or
            "System.Threading.Tasks.ValueTask" or
            "System.Threading.Tasks.ValueTask<TResult>";
    }

    internal static bool IsNondeterministicType(ITypeSymbol type)
    {
        // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
        // these names is refused too, which is only stricter; .NET's own types are matched either way.
        var full = type.OriginalDefinition.ToDisplayString();
        return full is
            "System.Random" or
            "System.Diagnostics.Stopwatch" or
            "System.Net.Http.HttpClient" ||
            full.StartsWith("System.IO.", StringComparison.Ordinal);
    }

    private static bool IsReflectionSymbol(ISymbol symbol)
    {
        // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
        // these names is refused too, which is only stricter; .NET's own types are matched either way.
        var ns = symbol.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns == "System.Reflection" || ns.StartsWith("System.Reflection.", StringComparison.Ordinal);
    }

    private static bool IsDirectLinqCallbackInvocation(IInvocationOperation inv) => false;

    /// <summary>
    /// A call to a member of another assembly whose preconditions that assembly could not export (#101). The call
    /// cannot be proved against a contract the prover does not have, so it is refused, naming the reason.
    /// </summary>
    private static void ReportUnexportedPrecondition(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        ReportUnexportedRule(context, op, isCandidate);
        if (op is IPropertyReferenceOperation propRef)
        {
            ReportUnexportedAccessor(context, propRef, isCandidate);
            return;
        }

        var callee = op switch
        {
            IInvocationOperation inv => inv.TargetMethod,
            IObjectCreationOperation obj => obj.Constructor,
            IBinaryOperation bin => bin.OperatorMethod,
            IUnaryOperation un => un.OperatorMethod,
            IConversionOperation conv => conv.OperatorMethod,
            _ => null
        };
        if (callee?.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(callee.ContainingAssembly, context.Compilation.Assembly))
        {
            return;
        }

        // A primary constructor's base call (`record D() : Base(0)`) is a call like any other: with the preconditions
        // exported it is proved against them (#108), and without them it is refused here.
        if (!Smt.CrossAssemblyContractCache.TryGetUnexportedPrecondition(context.Compilation, callee, out var reason))
        {
            return;
        }

        var display = callee.MethodKind == MethodKind.Constructor
            ? $"new {callee.ContainingType?.Name}(...)"
            : $"{callee.ContainingType?.Name}.{callee.Name}(...)";
        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            op.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_ContractNotExported"),
            display,
            reason));
    }

    /// <summary>
    /// A construction (<c>new</c>, <c>with</c>, a type alias's <c>From</c>) of a type whose rules its assembly could not
    /// export (#104). Nothing here could hold the new value to the rule, while that assembly's methods assume every
    /// value they receive keeps it, so the construction is refused, naming the rule and the reason.
    /// </summary>
    private static void ReportUnexportedRule(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        var (type, subject) = op switch
        {
            IObjectCreationOperation { Type: { } t } => (t, $"new {t.Name}(...)"),
            IWithOperation { Type: { } t } => (t, $"{t.Name} with {{ ... }}"),
            IInvocationOperation { TargetMethod: { IsStatic: true, Name: "From", ContainingType: { } t } } when
                Smt.SmtTypeSystem.TryGetConstrainedUnderlying(t, out _) => (t, $"{t.Name}.From(...)"),
            _ => ((ITypeSymbol?)null, string.Empty)
        };
        if (type is null || !Smt.CrossAssemblyContractCache.TryGetUnexportedRule(context.Compilation, type, out var reason))
        {
            return;
        }

        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            op.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_RuleNotExported"),
            subject,
            reason));
    }

    /// <summary>
    /// A read or write of a property of another assembly that cannot be checked there (#104): an accessor it uses has
    /// a precondition (accessor preconditions are not exported), or it is a computed property whose value could not be
    /// exported, which would otherwise be taken for a stored field.
    /// </summary>
    private static void ReportUnexportedAccessor(OperationBlockAnalysisContext context, IPropertyReferenceOperation propRef, bool isCandidate)
    {
        var prop = propRef.Property;
        if (!Smt.CrossAssemblyContractCache.IsForeign(context.Compilation, prop))
        {
            return;
        }

        var (reads, writes) = ExecutedCalls.AccessOf(propRef);

        var reasons = new List<string>();
        if (reads && prop.GetMethod is { } getter &&
            Smt.CrossAssemblyContractCache.TryGetUnexportedPrecondition(context.Compilation, getter, out var getReason))
        {
            reasons.Add(getReason);
        }

        if (writes && prop.SetMethod is { } setter &&
            Smt.CrossAssemblyContractCache.TryGetUnexportedPrecondition(context.Compilation, setter, out var setReason))
        {
            reasons.Add(setReason);
        }

        if (reads && Smt.CrossAssemblyContractCache.TryGetUnexportedValue(context.Compilation, prop, out var valueReason))
        {
            reasons.Add(valueReason);
        }

        if (reasons.Count == 0)
        {
            return;
        }

        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            propRef.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_PropertyNotExported"),
            $"{prop.ContainingType?.Name}.{prop.Name}",
            string.Join("; ", reasons)));
    }

    /// <summary>
    /// Reports the element operators a tuple <c>==</c> or <c>!=</c> runs that verified code may not call: for each pair of
    /// elements, at any depth, the user-defined operator of that kind its type or its nearest base type declares, unless it
    /// is trusted. Element types with no such operator are compared by the language (a built-in or a lifted operator, after
    /// any user conversion, which is an operation of its own and checked as one) or refused by the prover.
    /// </summary>
    private static void ReportUntrustedTupleElementOperators(OperationBlockAnalysisContext context, ITupleBinaryOperation tupleBin, bool isCandidate)
    {
        var name = tupleBin.OperatorKind == BinaryOperatorKind.NotEquals ? "op_Inequality" : "op_Equality";
        foreach (var type in TupleLeafTypes(tupleBin.LeftOperand.Type).Concat(TupleLeafTypes(tupleBin.RightOperand.Type)))
        {
            var element = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
            foreach (var method in NearestUserOperators(element, name))
            {
                if (MayCall(context.Compilation.Assembly, method, tupleBin, IsSpecificationUse(tupleBin, context.OwningSymbol)))
                {
                    continue;
                }

                var display = $"{method.ContainingType.Name}.{method.Name}(...)";
                var calleeLoc = method.Locations.FirstOrDefault(l => l.IsInSource && context.Compilation.ContainsSyntaxTree(l.SourceTree));
                context.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                    VerifiableDescriptors.UnverifiedCallOrDynamic,
                    tupleBin.Syntax.GetLocation(),
                    isCandidate,
                    ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
                    calleeLoc,
                    calleeLoc is not null ? $"Operator `{display}` is declared here (not `[Verifiable]`):" : null,
                    display));
                return;
            }
        }
    }

    /// <summary>The user-defined operators named <paramref name="name"/> of <paramref name="type"/>, or of its nearest base type that declares one.</summary>
    private static IEnumerable<IMethodSymbol> NearestUserOperators(ITypeSymbol type, string name)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            var declared = cur.GetMembers(name).OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.UserDefinedOperator).ToList();
            if (declared.Count > 0)
            {
                return declared;
            }
        }

        return [];
    }

    /// <summary>The types of the elements of a tuple type, at any depth of nesting; a type that is no tuple is its own leaf.</summary>
    private static IEnumerable<ITypeSymbol> TupleLeafTypes(ITypeSymbol? type)
    {
        if (type is null)
        {
            yield break;
        }

        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            foreach (var element in tuple.TupleElements)
            {
                foreach (var leaf in TupleLeafTypes(element.Type))
                {
                    yield return leaf;
                }
            }

            yield break;
        }

        yield return type;
    }

    /// <summary>
    /// A user-defined operator or conversion is a call like any other: one that is not verified (its type is not
    /// <c>[Verifiable]</c>, it is <c>[Unverifiable]</c>, or it comes from an assembly that is not verified) runs unproved
    /// code, so it is refused (#146). The ones the compiler writes for records stay trusted; a framework operator only when the manifest lists it (#131).
    /// </summary>
    private static void ReportUntrustedOperator(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        // The conversions the language gives a span (an array to a ReadOnlySpan<T>, say) are not calls, but they hand over an array that the
        // model does not follow; only a string to ReadOnlySpan<char> and a span as itself are modelled (#203).
        if (op is IConversionOperation { Conversion.IsUserDefined: false, OperatorMethod: null, Type: { } spanTarget, Operand.Type: { } spanSource } &&
            Smt.SmtTypeSystem.IsSpanOrMemory(spanTarget) && !SymbolEqualityComparer.Default.Equals(spanSource, spanTarget) &&
            !(spanSource.SpecialType == SpecialType.System_String && Smt.SmtTypeSystem.IsCharSpanOrMemory(spanTarget) &&
              string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(spanTarget), "System.ReadOnlySpan<T>", StringComparison.Ordinal)))
        {
            context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                op.Syntax.GetLocation(),
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
                $"{spanTarget.OriginalDefinition.Name}.op_Implicit(...)"));
            return;
        }

        if (op is ITupleBinaryOperation tupleBin)
        {
            // `(a, 1) == (b, 1)` runs each element's own == (or !=), which the operation does not name (#318).
            ReportUntrustedTupleElementOperators(context, tupleBin, isCandidate);
            return;
        }

        var method = op switch
        {
            IBinaryOperation bin => bin.OperatorMethod,
            IUnaryOperation un => un.OperatorMethod,
            IConversionOperation { Conversion.IsUserDefined: true } conv => conv.OperatorMethod,
            ICompoundAssignmentOperation ca => ca.OperatorMethod,
            IIncrementOrDecrementOperation inc => inc.OperatorMethod,
            _ => null
        };
        if (method is null || method.MethodKind is not (MethodKind.UserDefinedOperator or MethodKind.Conversion) ||
            MayCall(context.Compilation.Assembly, method, op, IsSpecificationUse(op, context.OwningSymbol)))
        {
            return;
        }

        var display = $"{method.ContainingType?.Name}.{method.Name}(...)";
        var calleeLoc = method.Locations.FirstOrDefault(l => l.IsInSource && context.Compilation.ContainsSyntaxTree(l.SourceTree));
        context.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            op.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_UnverifiedCall"),
            calleeLoc,
            calleeLoc is not null ? $"Operator `{display}` is declared here (not `[Verifiable]`):" : null,
            display));
    }

    /// <summary>
    /// The calls the compiler adds that are not written as a call (#315, #316, #317), from the one list of what an
    /// operation runs (<see cref="ExecutedCalls.Of"/>): the constructor of <c>new T(...)</c>, the <c>Dispose()</c> of a
    /// <see langword="using"/>, the <c>ToString()</c> of a string concatenation or interpolation (#146), an <see langword="init"/>/<see langword="set"/>
    /// accessor, the members a <see langword="foreach"/> calls, a <c>Deconstruct</c>, a record's clone, the members of a list pattern.
    /// Each is checked as if it were written out: one that runs code that was not checked (not <c>[Verifiable]</c>, or
    /// only a candidate) or whose member is chosen at run time is <c>VER006</c>. A framework
    /// member is left to the manifest: a <c>ToString</c> here (a <see langword="double"/>'s culture-dependent one is refused), the
    /// others where the prover models them (the prover refuses the rest). The calls written as calls are checked where they
    /// are written (the call, the operator, the property read).
    /// </summary>
    private static void ReportHiddenCalls(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        foreach (var call in ExecutedCalls.Of(op))
        {
            if (call.IsWrittenCall || IsReliedOnHiddenCall(context, call))
            {
                continue;
            }

            var isToString = call.Kind == ExecutedCallKind.ToString;
            var shown = call.Method is { } m && m.MethodKind != MethodKind.Constructor ? FormatHiddenCallee(m) : call.Shown;
            var calleeLoc = call.Method?.Locations.FirstOrDefault(l => l.IsInSource && context.Compilation.ContainsSyntaxTree(l.SourceTree));
            var declaredHere = isToString
                ? $"`{call.Shown}`, called by the string concatenation, is declared here (not `[Verifiable]`):"
                : $"`{shown}` is declared here (not `[Verifiable]`):";
            var heading = calleeLoc is null ? null : declaredHere;
            var location = isToString && op is not IInterpolationOperation ? FormattedOperandLocation(op, call) : op.Syntax.GetLocation();
            var detail = call.Method is null || IsDispatchedAtRunTime(call)
                ? $"{call.Why}, and which member runs is chosen at run time, so it cannot be checked; seal the type, or use a struct"
                : $"{call.Why}, and that code was not checked";
            context.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UnverifiedCallOrDynamic,
                location,
                isCandidate,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", isToString ? "VER006_UnverifiedCall" : "VER006_HiddenCall"),
                calleeLoc,
                heading,
                isToString ? call.Shown : shown,
                detail));
        }
    }

    private static string FormatHiddenCallee(IMethodSymbol method) =>
        method.AssociatedSymbol is IPropertySymbol property
            ? $"{method.ContainingType?.Name}.{property.Name}{AccessorSuffix(method)}"
            : $"{method.ContainingType?.Name}.{method.Name}(...)";

    private static string AccessorSuffix(IMethodSymbol accessor) => accessor switch
    {
        { MethodKind: MethodKind.PropertySet, IsInitOnly: true } => " (init)",
        { MethodKind: MethodKind.PropertySet } => " (set)",
        _ => string.Empty,
    };

    /// <summary>The operand of a string concatenation whose <c>ToString</c> <paramref name="call"/> is, for the report.</summary>
    private static Location FormattedOperandLocation(IOperation op, ExecutedCall call)
    {
        foreach (var operand in ExecutedCalls.ConcatenatedOperands(op))
        {
            var formatted = operand;
            while (formatted is IConversionOperation { IsImplicit: true } conv)
            {
                formatted = conv.Operand;
            }

            if (ExecutedCalls.FormattedType(operand) is { } type && string.Equals($"{type.Name}.ToString(...)", call.Shown, StringComparison.Ordinal))
            {
                return formatted.Syntax.GetLocation();
            }
        }

        return op.Syntax.GetLocation();
    }

    /// <summary>
    /// Whether verified code may make the hidden call <paramref name="call"/>: its member is known and is code verified code
    /// may call (<see cref="MayCall"/>, as a written
    /// call), or code the prover relies on as checked (<see cref="Smt.CfgSsaLowerer.UncheckedCodeReason(Compilation, IMethodSymbol)"/>,
    /// the one rule it applies wherever it uses code: an accessor or a constructor the compiler wrote that runs no code
    /// anyone wrote, a member of <c>Verifiable.Contracts</c>, a member another assembly records as checked). A member of
    /// .NET is decided by the manifest for a <c>ToString</c>, and otherwise where the prover models it (it refuses the
    /// rest); a constructor of .NET by the construction's own rule, and the object a <see langword="throw"/> makes by the throw's (VER005).
    /// </summary>
    private static bool IsReliedOnHiddenCall(OperationBlockAnalysisContext context, ExecutedCall call)
    {
        if (call.Kind == ExecutedCallKind.Construction && IsThrownException(call.Site))
        {
            return true;
        }

        if (call.Method is not { } method)
        {
            // Chosen at run time: refused for a type of the program; a framework type's members are the prover's to model or refuse.
            return call.Kind != ExecutedCallKind.ToString && IsFrameworkSite(call);
        }

        var inSpecification = IsSpecificationUse(call.Site, context.OwningSymbol);
        if (Bcl.BclTrust.IsFrameworkMember(method))
        {
            return call.Kind != ExecutedCallKind.ToString || MayCall(context.Compilation.Assembly, method, site: null, inSpecification);
        }

        if (IsDispatchedAtRunTime(call))
        {
            // The member that runs is the object's own, which may be any override or implementation: not checked here.
            return false;
        }

        // The ToString of a concatenation keeps the rule it had before (#146): verified code only.
        return MayCall(context.Compilation.Assembly, method, site: null, inSpecification) ||
            call.Kind != ExecutedCallKind.ToString && Smt.CfgSsaLowerer.UncheckedCodeReason(context.Compilation, method) is null;
    }

    /// <summary>
    /// A hidden call of an abstract, virtual or interface member that <see cref="ExecutedCalls"/> could not resolve to the
    /// member that runs (<see cref="ExecutedCall.KnownExactly"/>): the object's own override runs. A constructor always runs
    /// its own code.
    /// </summary>
    private static bool IsDispatchedAtRunTime(ExecutedCall call) =>
        !call.KnownExactly && call.Method is { } method && method.MethodKind != MethodKind.Constructor && !method.IsStatic &&
        (method.IsAbstract || method.ContainingType?.TypeKind == TypeKind.Interface ||
         (method.IsVirtual || method.IsOverride) && !method.IsSealed && method.ContainingType is { IsSealed: false, IsValueType: false });

    /// <summary>A call chosen at run time on a value of a .NET type: a <see langword="foreach"/> over a framework collection, say.</summary>
    private static bool IsFrameworkSite(ExecutedCall call) =>
        call.Site is IForEachLoopOperation forEach && FrameworkCollection(forEach.Collection);

    private static bool FrameworkCollection(IOperation collection)
    {
        while (collection is IConversionOperation { IsImplicit: true } conv)
        {
            collection = conv.Operand;
        }

        return collection.Type is null || collection.Type is IArrayTypeSymbol || Bcl.BclTrust.IsFrameworkType(collection.Type);
    }

    /// <summary>An <c>unsafe</c> block, an address-of (<c>&amp;x</c>) or a call through a function pointer (#146).</summary>
    private static void ReportUnsafeOperation(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        var subject = op switch
        {
            IBlockOperation { Syntax.Parent: UnsafeStatementSyntax } => "unsafe block",
            IAddressOfOperation => "address-of operator `&`",
            IFunctionPointerInvocationOperation => "call through a function pointer",
            _ => null
        };
        if (subject is null)
        {
            return;
        }

        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.HeapAliasingOrMutableState,
            op.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER001_Unsafe"),
            subject));
    }

    /// <summary>
    /// Reading a static field or property of a type outside verified scope first runs that type's static constructor,
    /// and its static field and property initializers: code nothing has checked (#146). Such a read is refused unless
    /// that code only computes values from constants (<see cref="StaticInitialization.RunsUncheckedCode"/>). Verified types
    /// and constants are not affected, nor the framework's types: a framework member is read only when the manifest lists it
    /// (the field and property checks), and the framework's own type initialization is part of that trust.
    /// </summary>
    private static void ReportStaticInitialization(OperationBlockAnalysisContext context, IOperation op, bool isCandidate)
    {
        var member = op switch
        {
            IFieldReferenceOperation { Field: { IsStatic: true, IsConst: false } f } => (ISymbol)f,
            IPropertyReferenceOperation { Property.IsStatic: true } p => p.Property,
            _ => null
        };
        if (member?.ContainingType is not { } type ||
            type.TypeKind == TypeKind.Enum ||
            Bcl.BclTrust.IsFrameworkMember(member) ||
            VerifiableSymbolHelpers.GetScope(type) == VerificationScope.Verifiable ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(type) ||
            !StaticInitialization.RunsUncheckedCode(context.Compilation, type))
        {
            return;
        }

        var written = type.StaticConstructors.FirstOrDefault(c => !c.IsImplicitlyDeclared);
        var cctor = written is null ? null : VerifiableSymbolHelpers.DeclarationIn(written, context.Compilation);
        context.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            op.Syntax.GetLocation(),
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER006_StaticConstructor"),
            cctor,
            cctor is not null ? $"The static constructor of `{type.Name}` is declared here (not `[Verifiable]`):" : null,
            $"{type.Name}.{member.Name}"));
    }

    /// <summary>
    /// Whether verified code of <paramref name="assembly"/> may call <paramref name="method"/> at <paramref name="site"/>, by
    /// its <see cref="TrustClass"/>. The site carries the manifest's argument gates (<c>StringComparison.Ordinal</c>, a constant
    /// regex pattern, items written out, ...); <paramref name="inSpecification"/> refuses a member listed for code only.
    /// Two classes that are not trusted pass as they did before (#363, tier 2): a <c>[Verifiable]</c> member of another
    /// assembly with no record (the prover refuses it where it uses it) and one with no code, unless it is extern.
    /// </summary>
    internal static bool MayCall(IAssemblySymbol assembly, IMethodSymbol method, IOperation? site, bool inSpecification) =>
        CallTrustContext.For(assembly, method, site, inSpecification).Classify(method) switch
        {
            TrustClass.ProvedHere or TrustClass.Axiom or TrustClass.ModelledFramework => true,
            TrustClass.Unrecorded or TrustClass.NoBody => !VerifiableSymbolHelpers.IsExternMethod(method),
            TrustClass.CompilerWritten or TrustClass.ProvedElsewhere or TrustClass.UnlistedDotNet or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };
}
