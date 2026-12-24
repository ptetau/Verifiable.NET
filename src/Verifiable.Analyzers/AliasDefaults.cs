using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER008</c> in checked code, in every build (#366): a <see langword="default"/> of an alias struct
/// (<c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c>), or of a struct or tuple that holds one, is refused however it is
/// written, also where the rule admits the default value. Code that is not proved is held to
/// <see cref="InboundBoundaryAnalyzer"/>'s opt-in rules instead.
/// </summary>
internal static class AliasDefaults
{
    public static void Register(CompilationStartAnalysisContext context)
    {
        context.RegisterOperationAction(AnalyzeDefaultValue, OperationKind.DefaultValue);
        context.RegisterOperationAction(AnalyzeCreation, OperationKind.ObjectCreation);
        context.RegisterOperationAction(AnalyzeOrDefaultCall, OperationKind.Invocation, OperationKind.MethodReference);
        context.RegisterOperationAction(AnalyzeInstantiation, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.PropertyReference, OperationKind.ObjectCreation);
        context.RegisterSymbolAction(AnalyzeStorage, SymbolKind.Field, SymbolKind.Property);
    }

    private static bool IsChecked(ISymbol owner) =>
        !VerifiableSymbolHelpers.IsExemptGeneratedCode(owner) &&
        !VerifiableSymbolHelpers.IsEntryGuardCode(owner) &&
        !InboundBoundaryAnalyzer.IsUncheckedCaller(owner);

    /// <summary>A written <see langword="default"/>, and the one passed for an omitted argument.</summary>
    private static void AnalyzeDefaultValue(OperationAnalysisContext ctx)
    {
        var op = (IDefaultValueOperation)ctx.Operation;
        var written = !op.IsImplicit || op.Parent is IArgumentOperation { ArgumentKind: ArgumentKind.DefaultValue };
        if (written && op.Type is { } type && HoldsAlias(type) && IsChecked(ctx.ContainingSymbol))
        {
            Report(ctx.ReportDiagnostic, ctx.Compilation, op.Syntax.GetLocation(), type, AliasDefaultWay.Value, "a `default` value");
        }
    }

    /// <summary>
    /// A member of this project used with an alias struct as a type argument, whose body makes a <see langword="default"/> or
    /// <c>new T()</c> of that type parameter, or a generic type whose constructors leave a member of it unset. The body of a
    /// library's generic member is not seen.
    /// </summary>
    private static void AnalyzeInstantiation(OperationAnalysisContext ctx)
    {
        var member = ctx.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            IPropertyReferenceOperation property => property.Property,
            IObjectCreationOperation creation => (ISymbol?)creation.Constructor,
            _ => null,
        };
        if (member is null)
        {
            return;
        }

        var arguments = AliasArguments(member);
        if (arguments.Count == 0 || !IsChecked(ctx.ContainingSymbol))
        {
            return;
        }

        var argument = arguments.FirstOrDefault(a => MakesDefaultOf(member, a.Parameter, ctx.Compilation, [with(SymbolEqualityComparer.Default)], ctx.CancellationToken)).Argument;
        if (argument is null && ctx.Operation is IObjectCreationOperation)
        {
            argument = UnsetGenericPart(member.ContainingType, ctx);
        }

        if (argument is not null)
        {
            Report(ctx.ReportDiagnostic, ctx.Compilation, ctx.Operation.Syntax.GetLocation(), argument, AliasDefaultWay.GenericMember, $"a `default` inside `{member.ContainingType?.Name}`, made");
        }
    }

    private static List<(ITypeParameterSymbol Parameter, ITypeSymbol Argument)> AliasArguments(ISymbol member)
    {
        var pairs = new List<(ITypeParameterSymbol Parameter, ITypeSymbol Argument)>();
        if (member is IMethodSymbol method)
        {
            pairs.AddRange(method.TypeParameters.Zip(method.TypeArguments, (p, a) => (p.OriginalDefinition, a)));
        }

        for (var type = member.ContainingType; type is not null; type = type.ContainingType)
        {
            pairs.AddRange(type.TypeParameters.Zip(type.TypeArguments, (p, a) => (p.OriginalDefinition, a)));
        }

        pairs.RemoveAll(p => !HoldsAlias(p.Argument));
        return pairs;
    }

    /// <summary>Whether a body of <paramref name="member"/>, or of a generic member it calls with <paramref name="parameter"/>, makes its default.</summary>
    private static bool MakesDefaultOf(ISymbol member, ITypeParameterSymbol parameter, Compilation compilation, HashSet<ISymbol> visited, CancellationToken cancellationToken)
    {
        var definition = member.OriginalDefinition;
        var body = definition is IPropertySymbol property ? property.GetMethod : definition;
        if (body is null || !visited.Add(body))
        {
            return false;
        }

        return Operations(body, compilation, cancellationToken).Any(op =>
            op is IDefaultValueOperation or ITypeParameterObjectCreationOperation
                ? Is(op.Type, parameter)
                : op is IInvocationOperation call && Forwards(call.TargetMethod, parameter, compilation, visited, cancellationToken));
    }

    private static IEnumerable<IOperation> Operations(ISymbol member, Compilation compilation, CancellationToken cancellationToken)
    {
        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            var node = reference.GetSyntax(cancellationToken);
            foreach (var op in compilation.GetSemanticModel(node.SyntaxTree).GetOperation(node, cancellationToken)?.DescendantsAndSelf() ?? [])
            {
                yield return op;
            }
        }
    }

    /// <summary>Whether <paramref name="called"/> is given <paramref name="parameter"/> for a type parameter whose default it makes.</summary>
    private static bool Forwards(IMethodSymbol called, ITypeParameterSymbol parameter, Compilation compilation, HashSet<ISymbol> visited, CancellationToken cancellationToken) =>
        called.OriginalDefinition.TypeParameters.Zip(called.TypeArguments, (p, a) => (Parameter: p, Argument: a))
            .Any(pair => Is(pair.Argument, parameter) && MakesDefaultOf(called, pair.Parameter, compilation, visited, cancellationToken));

    private static bool Is(ITypeSymbol? type, ITypeParameterSymbol parameter) =>
        type is not null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, parameter);

    /// <summary>The alias a declared constructor of the generic <paramref name="type"/> leaves unset in a member typed by its parameter.</summary>
    private static ITypeSymbol? UnsetGenericPart(INamedTypeSymbol? type, OperationAnalysisContext ctx) =>
        type?.GetMembers()
            .Where(m => !m.IsStatic && !m.IsImplicitlyDeclared && StorageAnalysis.StoredType(m.OriginalDefinition) is ITypeParameterSymbol &&
                        type.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared) &&
                        !StorageAnalysis.IsAlwaysSet(m.OriginalDefinition, ctx.Compilation, ctx.CancellationToken))
            .Select(m => StorageAnalysis.StoredType(m)!)
            .FirstOrDefault(HoldsAlias);

    /// <summary><c>new T()</c> with the compiler's constructor, which leaves what no initializer sets at its default.</summary>
    private static void AnalyzeCreation(OperationAnalysisContext ctx)
    {
        var creation = (IObjectCreationOperation)ctx.Operation;
        if (creation is { Type: INamedTypeSymbol type, Constructor: { IsImplicitlyDeclared: true, Parameters.Length: 0 } } &&
            LeavesAliasUnset(type, creation.Initializer, ctx) && IsChecked(ctx.ContainingSymbol))
        {
            Report(ctx.ReportDiagnostic, ctx.Compilation, creation.Syntax.GetLocation(), type, AliasDefaultWay.ImplicitConstructor, "a value with `new()`, with a part left unset,");
        }
    }

    private static bool LeavesAliasUnset(INamedTypeSymbol type, IObjectOrCollectionInitializerOperation? initializer, OperationAnalysisContext ctx)
    {
        if (type.IsValueType && initializer is null)
        {
            return HoldsAlias(type);
        }

        var set = StorageAnalysis.Assigned(initializer);
        if (IsAlias(type))
        {
            return !set.Contains("Value");
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers().Any(m => !set.Contains(m.Name) && StartsAsAliasDefault(m, ctx.CancellationToken)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A stored instance member that holds an alias and that nothing gives a value before the initializer of a creation.</summary>
    private static bool StartsAsAliasDefault(ISymbol member, CancellationToken cancellationToken)
    {
        if (member.IsStatic || member.IsImplicitlyDeclared || StorageAnalysis.StoredType(member) is not { } stored)
        {
            return false;
        }

        return HoldsAlias(stored) && !StorageAnalysis.IsRequired(member) && !StorageAnalysis.HasInitializer(member, cancellationToken);
    }

    /// <summary>
    /// A library's <c>...OrDefault</c> member called with no fallback: it answers <see langword="default"/> where it finds
    /// nothing. One written in this project is checked where it is written.
    /// </summary>
    private static void AnalyzeOrDefaultCall(OperationAnalysisContext ctx)
    {
        var method = ctx.Operation is IInvocationOperation invocation
            ? invocation.TargetMethod
            : ((IMethodReferenceOperation)ctx.Operation).Method;
        if (!IsLibraryOrDefault(method) || !HoldsAlias(method.ReturnType) || !IsChecked(ctx.ContainingSymbol))
        {
            return;
        }

        Report(ctx.ReportDiagnostic, ctx.Compilation, ctx.Operation.Syntax.GetLocation(), method.ReturnType, AliasDefaultWay.OrDefaultCall, $"the result of `{method.Name}`");
    }

    /// <summary>A library's member named <c>...OrDefault</c> that takes no fallback of the type it returns.</summary>
    private static bool IsLibraryOrDefault(IMethodSymbol method) =>
        method.Name.EndsWith("OrDefault", StringComparison.Ordinal) && !method.Locations.Any(l => l.IsInSource) &&
        !method.Parameters.Any(p => SymbolEqualityComparer.Default.Equals(p.Type, method.ReturnType));

    /// <summary>
    /// A field or auto-property that a declared constructor, or the static one, leaves unset. A type that declares no
    /// instance constructor is judged where it is made (<see cref="AnalyzeCreation"/>).
    /// </summary>
    private static void AnalyzeStorage(SymbolAnalysisContext ctx)
    {
        var symbol = ctx.Symbol;
        if (symbol.IsImplicitlyDeclared || StorageAnalysis.StoredType(symbol) is not { } type || !HoldsAlias(type) || !IsChecked(symbol))
        {
            return;
        }

        var judgedWhereMade = !symbol.IsStatic && symbol.ContainingType.InstanceConstructors.All(c => c.IsImplicitlyDeclared);
        if (judgedWhereMade || StorageAnalysis.IsAlwaysSet(symbol, ctx.Compilation, ctx.CancellationToken))
        {
            return;
        }

        if (symbol.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
        {
            Report(ctx.ReportDiagnostic, ctx.Compilation, location, type, AliasDefaultWay.UnsetMember, $"`{symbol.ContainingType.Name}.{symbol.Name}`, unset,");
        }
    }

    private static bool IsAlias(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsValueType: true } named && VerifiableSymbolHelpers.IsConstrainedStruct(named);

    /// <summary>Whether the <see langword="default"/> of <paramref name="type"/> is or holds the default of an alias struct.</summary>
    private static bool HoldsAlias(ITypeSymbol type) => HoldsAlias(type, [with(SymbolEqualityComparer.Default)]);

    private static bool HoldsAlias(ITypeSymbol type, HashSet<ITypeSymbol> visited) =>
        IsAlias(type) ||
        (type is INamedTypeSymbol { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T } named &&
         visited.Add(named) && PartTypes(named).Any(part => HoldsAlias(part, visited)));

    /// <summary>
    /// The types a struct's value is made of. A library's private fields are not imported, so its properties stand for them.
    /// </summary>
    private static IEnumerable<ITypeSymbol> PartTypes(INamedTypeSymbol type)
    {
        var imported = !type.Locations.Any(l => l.IsInSource);
        foreach (var member in type.GetMembers().Where(m => !m.IsStatic))
        {
            if (member is IFieldSymbol field)
            {
                yield return field.Type;
            }
            else if (imported && member is IPropertySymbol { DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 } property)
            {
                yield return property.Type;
            }
        }
    }

    private static void Report(Action<Diagnostic> report, Compilation compilation, Location location, ITypeSymbol type, AliasDefaultWay way, string what)
    {
        var declared = VerifiableSymbolHelpers.DeclarationIn(type, compilation);
        report(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UncheckedBoundaryCall,
            location,
            isCandidate: false,
            System.Collections.Immutable.ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_CheckedDefault").Add("Way", way.ToString()),
            declared,
            declared is not null ? $"`{type.Name}` is declared here:" : null,
            type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            what));
    }
}
