using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

internal static class InitializerProjection
{
    /// <summary>
    /// Returns true if <paramref name="type"/> is a reference class without value-equality semantics
    /// (i.e. not a value type, not a record, not string, and without a user-defined equality operator).
    /// Structural SMT equality on such types is unsound because C# compares object references.
    /// </summary>
    public static bool UsesReferenceEquality(ITypeSymbol type)
    {
        if (type.IsValueType || type.SpecialType == SpecialType.System_String)
        {
            return false;
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.IsRecord || named.TypeKind == TypeKind.Enum)
            {
                return false;
            }

            var orig = Verifiable.Shared.CheckedCodeRules.FrameworkName(named);
            if (orig.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal) ||
                orig == "System.Collections.Generic.IReadOnlyList<T>")
            {
                return false;
            }

            return named.TypeKind == TypeKind.Class;
        }

        return false;
    }

    /// <summary>Prefix of the synthetic field that holds a primary-constructor parameter captured by a member of a class or struct.</summary>
    internal const string CapturedFieldPrefix = "$";

    /// <summary>The parameter list of a C# 12 primary constructor on a class or struct (not a record), or null.</summary>
    internal static TypeDeclarationSyntax? PrimaryConstructorDeclaration(INamedTypeSymbol type)
    {
        if (type.IsRecord || type.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
            type.BaseType is not { } bt || bt.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType))
        {
            return null;
        }
        foreach (var r in type.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax() is TypeDeclarationSyntax decl && decl.ParameterList is not null && decl is ClassDeclarationSyntax or StructDeclarationSyntax)
            {
                return decl;
            }
        }
        return null;
    }

    /// <summary>True for the constructor a class or struct declares through its primary-constructor parameter list.</summary>
    internal static bool IsPrimaryNonRecordConstructor(IMethodSymbol ctor) =>
        ctor.MethodKind == MethodKind.Constructor && !ctor.IsStatic &&
        ctor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ClassDeclarationSyntax or StructDeclarationSyntax;

    /// <summary>
    /// The primary-constructor parameters of a class or struct that members read (captured), and whether any parameter
    /// is ever assigned, incremented or passed by reference (then the type is not a pure projection of its parameters).
    /// </summary>
    internal static (List<IParameterSymbol> Captured, bool AnyMutated) AnalyzePrimaryConstructor(INamedTypeSymbol type)
    {
        var captured = new List<IParameterSymbol>();
        var anyMutated = false;
        if (PrimaryConstructorDeclaration(type) is not { } decl)
        {
            return (captured, false);
        }
        var ctor = type.InstanceConstructors.FirstOrDefault(c => IsPrimaryNonRecordConstructor(c));
        if (ctor is null)
        {
            return (captured, false);
        }
        foreach (var param in ctor.Parameters)
        {
            var isCaptured = false;
            foreach (var r in type.DeclaringSyntaxReferences)
            {
                if (r.GetSyntax() is not TypeDeclarationSyntax td) continue;
                foreach (var id in td.Members.SelectMany(m => m.DescendantNodes().OfType<IdentifierNameSyntax>())
                             .Where(i => i.Identifier.ValueText == param.Name))
                {
                    if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id) continue;
                    if (id.Parent is MemberBindingExpressionSyntax) continue;
                    if (id.Parent is NameColonSyntax || id.Parent is NameEqualsSyntax) continue;
                    // A field or property initializer reads the parameter at construction time, not through a stored
                    // capture; a local's initializer in a member body (`int copy = x;`) does capture it (#152).
                    if (!IsInMemberInitializer(id)) isCaptured = true;
                    if (id.Parent is AssignmentExpressionSyntax asg && asg.Left == id ||
                        id.Parent is PrefixUnaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.PreIncrementExpression or (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.PreDecrementExpression } ||
                        id.Parent is PostfixUnaryExpressionSyntax ||
                        id.Parent is ArgumentSyntax { RefKindKeyword.ValueText: "ref" or "out" or "in" } ||
                        id.Parent is RefExpressionSyntax)
                    {
                        anyMutated = true;
                    }
                }
            }
            if (isCaptured) captured.Add(param);
        }
        return (captured, anyMutated);
    }

    /// <summary>
    /// True when <paramref name="node"/> is inside the initializer of a field or property (<c>int A = x;</c>,
    /// <c>int B { get; } = x;</c>), which runs as part of the constructor. The initializer of a local in a member body
    /// is not one: it runs when the member does.
    /// </summary>
    internal static bool IsInMemberInitializer(SyntaxNode node) =>
        node.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax || a is BaseFieldDeclarationSyntax or PropertyDeclarationSyntax)
            .OfType<EqualsValueClauseSyntax>()
            .Any(e => e.Parent is PropertyDeclarationSyntax ||
                      e.Parent is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: BaseFieldDeclarationSyntax } });

    /// <summary>How a constructor stores its arguments: as a pure projection, or by code the prover must follow.</summary>
    internal readonly record struct ConstructorKind(bool IsForeign, bool IsPrimary, HashSet<string>? CapturedNames, bool IsProjection);

    internal static ConstructorKind ClassifyConstructor(IMethodSymbol ctor, INamedTypeSymbol targetType, SmtCompositeInfo composite, Compilation compilation)
    {
        var isForeign = CrossAssemblyContractCache.IsForeign(compilation, ctor);
        var isPositionalRecordCtor = !isForeign && IsPurePositionalRecordConstructor(ctor, composite, compilation);
        var isPureDefaultCtor = !isForeign && IsPureDefaultParameterlessConstructor(ctor, compilation);
        var isPrimaryCtor = false;
        HashSet<string>? capturedNames = null;
        // A primary constructor of a class with a base class other than object also runs the base constructor with the
        // arguments of `: Base(...)`, which may store them (a captured parameter of the base's own primary constructor, a
        // property set in its body), and the projection does not follow it: before the review of #251, `new D(1)` of
        // `class D(int x) : B(x + 1)` left the base's state as its default.
        if (!isForeign && !isPositionalRecordCtor && !isPureDefaultCtor && IsPrimaryNonRecordConstructor(ctor) &&
            targetType.BaseType?.SpecialType is null or SpecialType.System_Object or SpecialType.System_ValueType)
        {
            var (captured, anyMutated) = AnalyzePrimaryConstructor(targetType);
            if (!anyMutated &&
                captured.All(c => composite.Fields.Any(f => f.Name == CapturedFieldPrefix + c.Name)))
            {
                isPrimaryCtor = true;
                capturedNames = new HashSet<string>(captured.Select(c => c.Name), StringComparer.Ordinal);
            }
        }

        return new ConstructorKind(isForeign, isPrimaryCtor, capturedNames,
            isForeign || isPositionalRecordCtor || isPureDefaultCtor || isPrimaryCtor);
    }

    /// <summary>True when the constructor is a pure projection of its arguments (the part of <see cref="IsSupportedProjection"/> that needs the constructor only).</summary>
    internal static bool IsProjectionConstructor(IMethodSymbol ctor, INamedTypeSymbol targetType, SmtCompositeInfo composite, Compilation compilation) =>
        ClassifyConstructor(ctor, targetType, composite, compilation).IsProjection;

    /// <summary>
    /// Returns true if an object creation can be modeled purely as a field projection
    /// (positional record construction, or implicit/default parameterless construction with
    /// direct auto-property / field object initializers) without arbitrary user constructor or setter logic.
    /// </summary>
    /// <remarks>
    /// For a type of another assembly the constructor's IL is not visible, so nothing about it is assumed here: the
    /// field values come from the construction projection its assembly exported, or are unknown (#114). Only the
    /// object initializer is checked.
    /// </remarks>
    public static bool IsSupportedProjection(
        IObjectCreationOperation obj,
        SmtTypeSystem types,
        Compilation compilation,
        out string? reason)
    {
        reason = null;

        if (obj.Type is not INamedTypeSymbol targetType)
        {
            reason = "Unsupported object creation target type.";
            return false;
        }

        if (!types.TryGetComposite(targetType, out var composite) || composite is null)
        {
            reason = $"Type '{targetType.Name}' is not modeled as an SMT composite.";
            return false;
        }

        var ctor = obj.Constructor;
        if (ctor is null)
        {
            reason = $"Object creation of '{targetType.Name}' has no resolved constructor.";
            return false;
        }

        var kind = ClassifyConstructor(ctor, targetType, composite, compilation);
        var isForeign = kind.IsForeign;
        var isPrimaryCtor = kind.IsPrimary;
        var capturedNames = kind.CapturedNames;

        if (!kind.IsProjection)
        {
            reason = $"Constructor of '{targetType.Name}' has custom logic and cannot be lowered as a pure projection.";
            return false;
        }

        // Validate every initializer assignment targets a direct stored auto-property or field on the new instance. The
        // slots assigned are kept by accessor: two slots may share a member name (#249).
        var assignedMembers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in obj.Arguments)
        {
            if (arg.Parameter is not null)
            {
                if (!isPrimaryCtor)
                {
                    if (composite.IsSharedName(arg.Parameter.Name))
                    {
                        reason = composite.SharedNameReason(arg.Parameter.Name, $"The constructor parameter '{arg.Parameter.Name}' of '{targetType.Name}'");
                        return false;
                    }
                    if (composite.SlotOfParameter(arg.Parameter.Name, $"The constructor parameter '{arg.Parameter.Name}' of '{targetType.Name}'") is { } positional)
                    {
                        assignedMembers.Add(positional.AccessorName);
                    }
                }
                else if (capturedNames!.Contains(arg.Parameter.Name) && composite.SlotOf(arg.Parameter) is { } captured)
                {
                    assignedMembers.Add(captured.AccessorName);
                }
            }
        }

        if (obj.Initializer is not null)
        {
            foreach (var init in obj.Initializer.Initializers)
            {
                if (init is not ISimpleAssignmentOperation sa ||
                    sa.Target is not IMemberReferenceOperation mr ||
                    mr.Instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver })
                {
                    reason = $"Unsupported initializer '{init.Syntax}' in object creation of '{targetType.Name}'.";
                    return false;
                }

                if (!IsPureStoredAssignableMember(mr.Member, composite) ||
                    AssignedSlot(composite, targetType, mr.Member, out _) is not { } slot)
                {
                    reason = $"Initializer target '{mr.Member.Name}' on '{targetType.Name}' is not a pure stored auto-property or field.";
                    return false;
                }

                assignedMembers.Add(slot.AccessorName);
            }
        }

        if (isForeign)
        {
            return true;
        }

        // Ensure no omitted stored field has an unmodeled non-trivial member initializer.
        foreach (var field in composite.Fields)
        {
            if (!assignedMembers.Contains(field.AccessorName) && HasNonDefaultMemberInitializer(targetType, field))
            {
                reason = $"Omitted member '{field.Name}' on '{targetType.Name}' has a custom member initializer that is not explicitly assigned.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Checks whether a constructor is a synthesized primary positional record constructor whose parameters map 1:1 to
    /// record positional properties. A derived record qualifies when its base call passes parameters straight through, each
    /// to the base parameter of the same name (<c>record R(int A, int B) : Base(A)</c>), and the base's constructor
    /// qualifies in turn: then every stored field is the argument named like it, as for a record with no base (#131).
    /// </summary>
    public static bool IsPurePositionalRecordConstructor(IMethodSymbol ctor, SmtCompositeInfo composite, Compilation compilation) =>
        IsPurePositionalRecordConstructor(ctor, compilation, 0);

    private static bool IsPurePositionalRecordConstructor(IMethodSymbol ctor, Compilation compilation, int depth)
    {
        // A record of another assembly: its constructor is not visible here, so it is not assumed to copy its
        // parameters (#114); see CrossAssemblyContractCache.GetConstructionProjection.
        if (ctor.DeclaringSyntaxReferences.Length == 0 ||
            ctor.DeclaringSyntaxReferences[0].GetSyntax() is not RecordDeclarationSyntax decl ||
            CrossAssemblyContractCache.IsForeign(compilation, ctor))
        {
            return false;
        }

        var passedToBase = new HashSet<string>(StringComparer.Ordinal);
        if (ctor.ContainingType.BaseType?.IsRecord == true &&
            (depth >= 8 || !IsPassThroughBaseCall(decl, ctor, compilation, depth, passedToBase)))
        {
            return false;
        }

        return ctor.Parameters.All(p =>
            passedToBase.Contains(p.Name)
                ? ctor.ContainingType.GetMembers(p.Name).IsEmpty
                : ctor.ContainingType.GetMembers(p.Name).OfType<IPropertySymbol>().Any(prop =>
                    prop.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax));
    }

    /// <summary>
    /// True when a positional record's base call is <c>: Base(a, b)</c> with each argument a parameter of the record
    /// named like the base parameter it is passed to, and the base constructor is itself a pure positional one; the
    /// parameters passed are added to <paramref name="passed"/>. Also true when there is no argument list and the base
    /// constructor that runs does nothing (#368): <c>record Cash(long Amount) : Payment</c>.
    /// </summary>
    private static bool IsPassThroughBaseCall(RecordDeclarationSyntax decl, IMethodSymbol ctor, Compilation compilation, int depth, HashSet<string> passed)
    {
        if (decl.BaseList?.Types.FirstOrDefault() is not PrimaryConstructorBaseTypeSyntax baseCall)
        {
            return IsBuiltByDoingNothing(ctor.ContainingType.BaseType!, compilation);
        }

        if (!compilation.ContainsSyntaxTree(baseCall.SyntaxTree))
        {
            return false;
        }
        var model = compilation.GetSemanticModel(baseCall.SyntaxTree);
        if (model.GetSymbolInfo(baseCall).Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } baseCtor ||
            baseCtor.Parameters.Length != baseCall.ArgumentList.Arguments.Count)
        {
            return false;
        }
        for (var i = 0; i < baseCtor.Parameters.Length; i++)
        {
            var arg = baseCall.ArgumentList.Arguments[i];
            if (arg.NameColon is not null || !arg.RefKindKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.None) ||
                arg.Expression is not IdentifierNameSyntax ||
                model.GetSymbolInfo(arg.Expression).Symbol is not IParameterSymbol p ||
                !SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, ctor.OriginalDefinition) ||
                p.Name != baseCtor.Parameters[i].Name || !passed.Add(p.Name))
            {
                return false;
            }
        }
        return IsPurePositionalRecordConstructor(baseCtor, compilation, depth + 1);
    }

    /// <summary>
    /// True when the constructor without parameters of <paramref name="record"/>, and of each record above it, only leaves
    /// what it stores at its default: no body, and no initializer on a field or property.
    /// </summary>
    private static bool IsBuiltByDoingNothing(INamedTypeSymbol record, Compilation compilation)
    {
        for (var t = record; t.SpecialType != SpecialType.System_Object; t = t.BaseType!)
        {
            if (t.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0) is not { } made ||
                !IsPureDefaultParameterlessConstructor(made, compilation) ||
                t.GetMembers().Any(m => !m.IsStatic && HasInitializer(m)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasInitializer(ISymbol member) =>
        member.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is PropertyDeclarationSyntax { Initializer: not null } or VariableDeclaratorSyntax { Initializer: not null });

    /// <summary>
    /// Checks whether a parameterless constructor is compiler-synthesized or an empty user constructor
    /// (with no custom base constructor logic).
    /// </summary>
    public static bool IsPureDefaultParameterlessConstructor(IMethodSymbol ctor, Compilation compilation)
    {
        if (ctor.Parameters.Length != 0)
        {
            return false;
        }

        // A constructor of another assembly runs code (initializers, a body) whose IL is not visible here (#114).
        if (CrossAssemblyContractCache.IsForeign(compilation, ctor))
        {
            return false;
        }

        // Reject types inheriting from a non-object / non-ValueType base with custom constructors.
        for (var bt = ctor.ContainingType.BaseType;
             bt is not null && bt.SpecialType != SpecialType.System_Object && bt.SpecialType != SpecialType.System_ValueType;
             bt = bt.BaseType)
        {
            var baseDefault = bt.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
            if (baseDefault is null || !IsPureDefaultParameterlessConstructor(baseDefault, compilation))
            {
                return false;
            }
        }

        if (ctor.IsImplicitlyDeclared || ctor.DeclaringSyntaxReferences.Length == 0)
        {
            return true;
        }

        foreach (var synRef in ctor.DeclaringSyntaxReferences)
        {
            var syn = synRef.GetSyntax();
            if (syn is ConstructorDeclarationSyntax cd)
            {
                if (cd.Initializer is not null)
                {
                    return false;
                }

                if (Verifiable.Shared.LeadingContractBlock.IsEmptyAfterEntryGuard(cd.Body))
                {
                    return true;
                }

                return false;
            }

            if (syn is TypeDeclarationSyntax)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A member an initializer (an object initializer, or <c>with</c>) may set by storing the value: a field, or a stored
    /// property whose accessors are the compiler's (no hand-written <c>get</c>, <c>set</c> or <c>init</c> body, which may
    /// store elsewhere or change the value, as <c>init =&gt; field = Math.Max(0, value)</c> does).
    /// </summary>
    internal static bool IsPureStoredAssignableMember(ISymbol member, SmtCompositeInfo composite, ITypeSymbol? baseAccess = null)
    {
        // The member whose storage the assignment writes, found from the bound symbol (#249), not by name; for
        // `base.X = v`, the base type's (see AssignedSlot).
        if (AssignedSlot(composite, composite.Symbol, member, out var stored, baseAccess) is null)
        {
            return false;
        }
        member = stored;

        if (member is IFieldSymbol)
        {
            return true;
        }

        if (member is IPropertySymbol prop)
        {
            // The defining part of a partial property looks like an auto-property; its implementing part's accessors run (#252).
            if (VerifiableSymbolHelpers.IsPartialMember(prop))
            {
                return false;
            }

            if (prop.DeclaringSyntaxReferences.Length == 0)
            {
                return true;
            }

            foreach (var synRef in prop.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if (syn is ParameterSyntax)
                {
                    return true;
                }

                if (syn is PropertyDeclarationSyntax pd && pd.AccessorList is not null)
                {
                    var getter = pd.AccessorList.Accessors.FirstOrDefault(a => a.Keyword.Text == "get");
                    var setter = pd.AccessorList.Accessors.FirstOrDefault(a => a.Keyword.Text is "set" or "init");
                    var pureGet = getter is null || (getter.Body is null && getter.ExpressionBody is null);
                    var pureSet = setter is null || (setter.Body is null && setter.ExpressionBody is null);
                    return pureGet && pureSet;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The slot of <paramref name="composite"/> that assigning <paramref name="member"/> (the member the compiler bound) on an
    /// object of type <paramref name="type"/> stores into, or null when the assignment stores in no slot (a computed
    /// property, or a member of another type). It is found by symbol, never by name: a type can store two members of one
    /// name (#249). For a virtual property the setter that runs on <paramref name="type"/> decides: an override with an
    /// <c>init</c> of its own stores in its own backing field, and one that overrides the getter alone leaves the base
    /// property's setter, which stores in the base's. <paramref name="stored"/> is the property or field that is stored.
    /// For <c>base.X = v</c>, <paramref name="baseAccess"/> is the base type: the call is not virtual, so the setter that
    /// runs is the base type's, not the one the object's own type overrides it with.
    /// </summary>
    internal static SmtFieldInfo? AssignedSlot(SmtCompositeInfo composite, ITypeSymbol type, ISymbol member, out ISymbol stored, ITypeSymbol? baseAccess = null)
    {
        stored = member;
        if (member is IPropertySymbol { IsStatic: false } property &&
            !property.IsSealed && (property.IsVirtual || property.IsAbstract || property.IsOverride))
        {
            // An override of the getter alone has no setter of its own: the setter is the overridden property's.
            IMethodSymbol? setter = null;
            for (var p = property; p is not null && setter is null; p = p.OverriddenProperty)
            {
                setter = p.SetMethod;
            }
            if (setter is null ||
                CfgSsaLowerer.ExactImplementation(baseAccess ?? type, setter) is not { AssociatedSymbol: IPropertySymbol implementation })
            {
                return null;
            }
            stored = implementation;
        }

        return composite.SlotOf(stored);
    }

    /// <summary>
    /// True when an instance field, property or field-like event of <paramref name="type"/> itself has an initializer: code
    /// the type's constructors run (#315, #415). Initializers of a base type run in the base constructor, which is followed on its own.
    /// </summary>
    internal static bool HasInstanceMemberInitializers(INamedTypeSymbol type) =>
        type.GetMembers().Any(m => !m.IsStatic && Verifiable.Shared.CheckedCodeRules.Initializers(m).Any());

    /// <summary>
    /// True when the declaration of <paramref name="member"/> (a field or a property) has an initializer that is not the
    /// default value: a construction that does not assign the member stores that value, which the projection does not model.
    /// </summary>
    internal static bool HasNonDefaultMemberInitializer(ISymbol member)
    {
        foreach (var synRef in member.OriginalDefinition.DeclaringSyntaxReferences)
        {
            var syn = synRef.GetSyntax();
            if (syn is PropertyDeclarationSyntax { Initializer: { } pi })
            {
                return !IsTrivialDefaultInitializer(pi.Value);
            }

            if (syn is VariableDeclaratorSyntax { Initializer: { } vi })
            {
                return !IsTrivialDefaultInitializer(vi.Value);
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="HasNonDefaultMemberInitializer(ISymbol)"/> for the slot <paramref name="field"/> of a value of
    /// <paramref name="type"/>: its own member's initializer, or for a slot the model made up, the initializer of a member of
    /// that name.
    /// </summary>
    internal static bool HasNonDefaultMemberInitializer(INamedTypeSymbol type, SmtFieldInfo field) =>
        field.Member is { } member
            ? HasNonDefaultMemberInitializer(member)
            : HasNonDefaultMemberInitializer(type, field.Name);

    internal static bool HasNonDefaultMemberInitializer(INamedTypeSymbol type, string memberName)
    {
        for (var cur = type;
             cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType;
             cur = cur.BaseType)
        {
            foreach (var member in cur.GetMembers(memberName))
            {
                foreach (var synRef in member.DeclaringSyntaxReferences)
                {
                    var syn = synRef.GetSyntax();
                    if (syn is PropertyDeclarationSyntax pd && pd.Initializer is not null)
                    {
                        return !IsTrivialDefaultInitializer(pd.Initializer.Value);
                    }

                    if (syn is VariableDeclaratorSyntax vd && vd.Initializer is not null)
                    {
                        return !IsTrivialDefaultInitializer(vd.Initializer.Value);
                    }
                }
            }
        }

        return false;
    }

    private static bool IsTrivialDefaultInitializer(ExpressionSyntax expr) =>
        expr is LiteralExpressionSyntax lit &&
        (lit.Token.Value is null ||
         lit.Token.Value is false ||
         (lit.Token.Value is int i && i == 0) ||
         (lit.Token.Value is long l && l == 0L) ||
         (lit.Token.Value is decimal d && d == 0m));
}
