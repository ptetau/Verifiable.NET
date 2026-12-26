using Verifiable.Analyzers;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Construction projections (#114). Another assembly sees a type's constructors only as signatures: it cannot see the
/// constructor body, the member initializers, or which members the compiler synthesized. So, for each constructor of a
/// <c>[Verifiable]</c> type that other assemblies can call, this exports what the constructor sets each stored member
/// (field or auto-property) to, as an expression over the constructor's parameters (<c>Construct</c> entries, one per
/// member, keyed on the constructor). A constructor whose body is not a plain projection (anything but assignments of
/// exportable expressions, after its <c>Spec</c> contracts) gets none, and callers there treat the fields as unknown.
/// A record also gets an <c>Equality</c> entry when its <c>Equals</c> is the compiler's and compares exactly the stored
/// members other assemblies see, a <c>Copy</c> entry when <c>with</c> copies them field by field, and a
/// <c>Deconstruct</c> entry (its parameters in order) when its <c>Deconstruct</c> is the compiler's and reads positional
/// properties others see.
/// </summary>
partial class ContractMetadataGenerator
{
    internal const string ConstructKind = "Construct";
    internal const string EqualityKind = "Equality";
    internal const string CopyKind = "Copy";
    internal const string DeconstructKind = "Deconstruct";

    /// <summary>The expression of an <c>Equality</c> or <c>Copy</c> entry; the members are in <c>Field</c>.</summary>
    internal const string MarkerExpression = "true";

    private const int MaxChainDepth = 8;

    /// <summary>A stored member (a field, an auto-property or a positional record property) declared on one type.</summary>
    private sealed record StoredMember(ISymbol Symbol, ITypeSymbol Type, bool Visible, ExpressionSyntax? Initializer, bool Positional)
    {
        public string Name => Symbol.Name;
    }

    /// <summary>The stored members a type declares, and whether it holds state other assemblies cannot see.</summary>
    private sealed record TypeState(List<StoredMember> Members, bool HasHiddenState);

    /// <summary>
    /// A <c>Builds</c> entry for each constructor of <paramref name="type"/> that runs a construction check (#366), itself or
    /// one it chains into, so that a creation in another assembly shows the check passes or is refused.
    /// </summary>
    private static IEnumerable<ExportedEntry> ConstructionCheckEntries(Compilation compilation, INamedTypeSymbol type, bool allowInternal)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || !IsExternallyExportable(type, allowInternal))
        {
            yield break;
        }

        foreach (var ctor in type.InstanceConstructors)
        {
            var run = IsAccessibilityExportable(ctor.DeclaredAccessibility, allowInternal) ? ConstructionChecks.Of(compilation, ctor) : ConstructionCheckRun.None;
            if (run != ConstructionCheckRun.None && ctor.GetDocumentationCommentId() is { Length: > 0 } id)
            {
                var chained = run == ConstructionCheckRun.Chained ? "its constructor chains into one that ends with the check" : null;
                yield return new ExportedEntry(id, ConstructionChecks.Kind, MarkerExpression, Description: null, 0, CheckedTree, chained, ConstructionChecks.Names(type));
            }
        }
    }

    private static bool CanRecordAShape(Compilation compilation, INamedTypeSymbol type, bool allowInternal)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsStatic || !IsExternallyExportable(type, allowInternal))
        {
            return false;
        }

        return TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out _) ||
            TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false).Classify(type) == TrustClass.ProvedHere;
    }

    /// <summary>
    /// The <c>Shape</c> entries of <paramref name="type"/> (#366): that it never changes, and that a value of it exists only
    /// through its construction check. Another assembly cannot see its bodies or private fields, and takes no entry as no.
    /// </summary>
    private static IEnumerable<ExportedEntry> ShapeEntries(Compilation compilation, INamedTypeSymbol type, bool allowInternal)
    {
        if (!CanRecordAShape(compilation, type, allowInternal) || type.GetDocumentationCommentId() is not { Length: > 0 } id)
        {
            yield break;
        }

        if (RuledShape.NeverChanges(compilation, type))
        {
            yield return Shape(RuledShape.FixedRecord);
        }

        if ((StorageAnalysis.GetInvariantMembers(type).Count > 0 || TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out _)) &&
            RuledShape.Of(compilation, type, CancellationToken.None).Passes)
        {
            yield return Shape(RuledShape.BuiltRecord);
        }

        ExportedEntry Shape(string record) => new(id, RuledShape.Kind, MarkerExpression, Description: null, 0, CheckedTree, NotExported: null, record);
    }

    /// <summary>
    /// What this build says of <paramref name="type"/>'s code: the members it checked, and, but in another generator's file,
    /// the construction checks its constructors run.
    /// </summary>
    private static ImmutableArray<ExportedEntry> BuildRecordEntries(Compilation compilation, INamedTypeSymbol type, bool allowInternal, SyntaxTree? checkedOnlyIn)
    {
        var entries = CheckedEntries(type, allowInternal, checkedOnlyIn);
        return checkedOnlyIn is null
            ? entries.AddRange(ConstructionCheckEntries(compilation, type, allowInternal)).AddRange(ShapeEntries(compilation, type, allowInternal))
            : entries;
    }

    private static ImmutableArray<ExportedEntry> ExtractConstructionEntries(
        SemanticModel model,
        TypeDeclarationSyntax td,
        INamedTypeSymbol type,
        bool allowInternal)
    {
        var compilation = model.Compilation;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
            type.IsStatic ||
            !IsExternallyExportable(type, allowInternal) ||
            !IsInVerifiableScope(type) ||
            type.GetDocumentationCommentId() is not { Length: > 0 } typeId ||
            compilation.GetTypeByMetadataName(TypeRefHelper.ContractMetadataAttributeMetadataName) is not { } attr ||
            attr.GetMembers("Field").IsEmpty)
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        // A partial type is handled once, at its first declaration.
        var first = type.DeclaringSyntaxReferences.FirstOrDefault();
        if (first is null || first.SyntaxTree != td.SyntaxTree || first.Span != td.Span)
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();
        var visible = VisibleStoredMembers(type, compilation, allowInternal);
        var shared = SharedStoredNames(type, compilation, allowInternal);

        if (!type.IsAbstract)
        {
            foreach (var ctor in type.InstanceConstructors)
            {
                if (IsRecordCopyConstructor(type, ctor) ||
                    (ctor.IsImplicitlyDeclared && type.IsValueType && ctor.Parameters.Length == 0) ||
                    !IsAccessibilityExportable(ctor.DeclaredAccessibility, allowInternal) ||
                    ctor.GetDocumentationCommentId() is not { Length: > 0 } ctorId ||
                    Project(ctor, compilation, allowInternal, 0) is not { } map)
                {
                    continue;
                }

                foreach (var member in visible)
                {
                    // A projection names a member by its name alone: a name that two stored members of the hierarchy share
                    // (one hides or overrides the other) is left out, and a caller takes the member as unknown (#249).
                    if (!shared.Contains(member.Name) && map.TryGetValue(member.Name, out var value) && value is not null)
                    {
                        builder.Add(new ExportedEntry(ctorId, ConstructKind, value, null, 0, CSharpTree(member.Type, value), null, member.Name));
                    }
                }
            }
        }

        if (type.IsRecord &&
            !TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _, out _) &&
            (type.IsValueType || type.IsSealed) &&
            type.BaseType?.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            var state = Analyze(type, compilation, allowInternal);
            var fields = string.Join(",", visible.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal));

            // Equals is the compiler's, and the fields it compares are exactly the stored members others see.
            if (!state.HasHiddenState &&
                !type.GetMembers().Any(m => !m.IsImplicitlyDeclared && m.Name is "Equals" or "EqualityContract" or "op_Equality" or "op_Inequality"))
            {
                builder.Add(new ExportedEntry(typeId, EqualityKind, MarkerExpression, null, 0, TrueTree(), null, fields));
            }

            // Deconstruct is the compiler's, and each of its out parameters is the positional property of the same name, a
            // stored member others see (#131). The parameters are listed in order.
            if (!type.GetMembers("Deconstruct").Any(m => !m.IsImplicitlyDeclared) &&
                type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length > 0 && !IsRecordCopyConstructor(type, c) &&
                    c.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is RecordDeclarationSyntax) is { } primary &&
                primary.Parameters.All(p => visible.Any(m => m.Positional && m.Name == p.Name && SymbolEqualityComparer.Default.Equals(m.Type, p.Type))))
            {
                builder.Add(new ExportedEntry(typeId, DeconstructKind, MarkerExpression, null, 0, TrueTree(), null,
                    string.Join(",", primary.Parameters.Select(p => p.Name))));
            }

            // `with` copies every field unchanged: the copy constructor is the compiler's.
            if (!type.IsValueType && !type.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared && IsRecordCopyConstructor(type, c)))
            {
                builder.Add(new ExportedEntry(typeId, CopyKind, MarkerExpression, null, 0, TrueTree(), null, fields));
            }
        }

        return builder.ToImmutable();
    }

    private static bool IsRecordCopyConstructor(INamedTypeSymbol type, IMethodSymbol ctor) =>
        type.IsRecord && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type);

    private static string TrueTree() =>
        ContractJson.Write(new ContractJsonObject().Add("op", "const").Add("type", "bool").Add("value", "true"), indented: false);

    private static string CSharpTree(ITypeSymbol type, string text) =>
        ContractJson.Write(
            new ContractJsonObject()
                .Add("op", "csharp")
                .Add("type", type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                .Add("text", ContractTreeBuilder.OneLine(text)),
            indented: false);

    private static SemanticModel ModelFor(Compilation compilation, SyntaxTree tree) => compilation.GetSemanticModel(tree);

    /// <summary>The stored members of <paramref name="type"/> and its base types that other assemblies can see.</summary>
    private static List<StoredMember> VisibleStoredMembers(INamedTypeSymbol type, Compilation compilation, bool allowInternal)
    {
        var result = new List<StoredMember>();
        for (var cur = type; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            if (!SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly))
            {
                break;
            }

            result.AddRange(Analyze(cur, compilation, allowInternal).Members.Where(m => m.Visible));
        }

        return result;
    }

    /// <summary>
    /// The names that more than one stored member of <paramref name="type"/>'s hierarchy has (a member hidden with
    /// <c>new</c>, an overridden auto-property, two private fields of one name), visible or not (#249).
    /// </summary>
    private static HashSet<string> SharedStoredNames(INamedTypeSymbol type, Compilation compilation, bool allowInternal)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal);
        for (var cur = type; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            var names = SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly)
                ? Analyze(cur, compilation, allowInternal).Members.Select(m => m.Name)
                : cur.GetMembers().Where(m => !m.IsStatic && m is IFieldSymbol or IPropertySymbol).Select(m => m.Name);
            foreach (var name in names)
            {
                if (!seen.Add(name)) shared.Add(name);
            }
        }

        return shared;
    }

    private static void AnalyzeProperty(IPropertySymbol p, bool allowInternal, List<StoredMember> members, ref bool hidden)
    {
        var syntax = p.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var isVisible = IsAccessibilityExportable(p.DeclaredAccessibility, allowInternal) &&
            p.GetMethod is { } getter && IsAccessibilityExportable(getter.DeclaredAccessibility, allowInternal);
        if (syntax is ParameterSyntax)
        {
            hidden |= !isVisible;
            members.Add(new StoredMember(p, p.Type, isVisible, null, true));
        }
        else if (IsPartialProperty(p))
        {
            // A partial property's declaring part (`partial int X { get; }`) looks like an auto-property, but
            // its accessors are written in the implementing part: not a stored member. One whose
            // implementation keeps a `field` holds state other assemblies cannot read.
            hidden |= PartialPartUsesFieldKeyword(p);
        }
        else if (syntax is PropertyDeclarationSyntax pd && IsAutoProperty(p, pd))
        {
            hidden |= !isVisible;
            members.Add(new StoredMember(p, p.Type, isVisible, pd.Initializer?.Value, false));
        }
        else if (syntax is PropertyDeclarationSyntax other && UsesFieldKeyword(other))
        {
            // A `field` property keeps a backing field that other assemblies cannot read or model.
            hidden = true;
        }
    }

    /// <summary>The stored members <paramref name="type"/> itself declares.</summary>
    private static TypeState Analyze(INamedTypeSymbol type, Compilation compilation, bool allowInternal)
    {
        var members = new List<StoredMember>();
        var hidden = false;
        foreach (var member in type.GetMembers())
        {
            switch (member)
            {
                case IFieldSymbol { IsStatic: false, IsConst: false } f:
                {
                    if (f.AssociatedSymbol is not null)
                    {
                        break;
                    }

                    if (f.IsImplicitlyDeclared)
                    {
                        hidden = true;
                        break;
                    }

                    var init = f.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<VariableDeclaratorSyntax>()
                        .FirstOrDefault()?.Initializer?.Value;
                    var isVisible = IsAccessibilityExportable(f.DeclaredAccessibility, allowInternal);
                    hidden |= !isVisible;
                    members.Add(new StoredMember(f, f.Type, isVisible, init, false));
                    break;
                }

                case IPropertySymbol { IsStatic: false, IsIndexer: false, IsImplicitlyDeclared: false } p:
                {
                    AnalyzeProperty(p, allowInternal, members, ref hidden);
                    break;
                }

                case IEventSymbol { IsStatic: false } e
                    when e.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is VariableDeclaratorSyntax):
                    // A field-like event is a delegate field: part of the state Equals compares.
                    hidden = true;
                    break;
            }
        }

        hidden |= CapturesPrimaryParameters(type, compilation);
        return new TypeState(members, hidden);
    }

    private static bool IsAutoProperty(IPropertySymbol prop, PropertyDeclarationSyntax pd) =>
        !prop.IsAbstract && !prop.IsExtern && !IsPartialProperty(prop) &&
        pd.ExpressionBody is null &&
        pd.AccessorList is { Accessors.Count: > 0 } accessors &&
        accessors.Accessors.All(a => a.Body is null && a.ExpressionBody is null);

    /// <summary>
    /// Whether <paramref name="prop"/> is a partial property (C# 13): <see cref="CheckedCodeRules.IsPartialMember"/>, the
    /// analyzers' rule (#266). Its declaring part has accessors with no bodies, like an auto-property, but they are written
    /// in the implementing part.
    /// </summary>
    private static bool IsPartialProperty(IPropertySymbol prop) => CheckedCodeRules.IsPartialMember(prop);

    /// <summary>
    /// Whether a part of the partial property <paramref name="prop"/> uses <c>field</c>. The parts are found among the
    /// type's declarations by name, as Roslyn 4.10 cannot link them.
    /// </summary>
    private static bool PartialPartUsesFieldKeyword(IPropertySymbol prop) =>
        prop.ContainingType.DeclaringSyntaxReferences
            .SelectMany(r => r.GetSyntax() is TypeDeclarationSyntax t ? t.Members.OfType<PropertyDeclarationSyntax>() : Enumerable.Empty<PropertyDeclarationSyntax>())
            .Any(pd => string.Equals(pd.Identifier.ValueText, prop.Name, StringComparison.Ordinal) && pd.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)) && UsesFieldKeyword(pd));

    private static bool UsesFieldKeyword(PropertyDeclarationSyntax pd) =>
        pd.DescendantTokens().Any(t => t.ValueText == "field");

    /// <summary>
    /// True when a member of <paramref name="type"/> reads a primary-constructor parameter outside an initializer: the
    /// compiler then keeps the parameter in a hidden field.
    /// </summary>
    private static bool CapturesPrimaryParameters(INamedTypeSymbol type, Compilation compilation)
    {
        var primary = type.InstanceConstructors.FirstOrDefault(c => c.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is TypeDeclarationSyntax);
        if (primary is null || primary.Parameters.Length == 0)
        {
            return false;
        }

        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not TypeDeclarationSyntax decl)
            {
                continue;
            }

            var model = ModelFor(compilation, decl.SyntaxTree);
            foreach (var id in decl.Members.SelectMany(m => m.DescendantNodes().OfType<IdentifierNameSyntax>()))
            {
                // A field or property initializer runs in the constructor; a local's initializer in a member body
                // (`int copy = x;`) runs later, so it reads the captured parameter (#152).
                if (!primary.Parameters.Any(p => p.Name == id.Identifier.ValueText) || IsInMemberInitializer(id))
                {
                    continue;
                }

                if (model.GetSymbolInfo(id).Symbol is IParameterSymbol ps &&
                    SymbolEqualityComparer.Default.Equals(ps.ContainingSymbol, primary))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInMemberInitializer(SyntaxNode node) =>
        node.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax || a is BaseFieldDeclarationSyntax or PropertyDeclarationSyntax)
            .OfType<EqualsValueClauseSyntax>()
            .Any(e => e.Parent is PropertyDeclarationSyntax ||
                      e.Parent is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: BaseFieldDeclarationSyntax } });

    /// <summary>
    /// What <paramref name="ctor"/> sets each stored member of its type (and of base types in this assembly) to, as
    /// canonical expressions over its parameters; a null value is a member whose value is unknown. Null when the
    /// constructor is not a plain projection, so that no member is known.
    /// </summary>
    private static Dictionary<string, string?>? Project(IMethodSymbol ctor, Compilation compilation, bool allowInternal, int depth)
    {
        var type = ctor.ContainingType;
        if (depth > MaxChainDepth ||
            type is null ||
            !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly) ||
            ctor.Parameters.Any(p => p.RefKind != RefKind.None || p.IsParams))
        {
            return null;
        }

        var state = Analyze(type, compilation, allowInternal);
        var syntax = ctor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var decl = syntax as ConstructorDeclarationSyntax;
        var isPrimary = syntax is TypeDeclarationSyntax;
        if (syntax is not null && decl is null && !isPrimary)
        {
            return null;
        }

        Dictionary<string, string?>? map;
        if (syntax is null && type.IsValueType)
        {
            // `new S()` without a declared parameterless constructor zeroes every field and runs no code.
            map = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var member in state.Members)
            {
                map[member.Name] = DefaultOf(member.Type);
            }

            return map;
        }

        if (decl?.Initializer is { } thisInit && thisInit.IsKind(SyntaxKind.ThisConstructorInitializer))
        {
            // A chained constructor: the target runs, initializers included; then this body.
            var model = ModelFor(compilation, thisInit.SyntaxTree);
            map = model.GetSymbolInfo(thisInit).Symbol is IMethodSymbol target
                ? Chain(model, target, thisInit.ArgumentList, compilation, allowInternal, depth)
                : null;
            if (map is null)
            {
                return null;
            }
        }
        else
        {
            map = BaseProjection(type, decl, syntax as TypeDeclarationSyntax, compilation, allowInternal, depth);
            if (map is null)
            {
                return null;
            }

            foreach (var member in state.Members)
            {
                if (map.ContainsKey(member.Name))
                {
                    return null; // a member hiding a base member: other assemblies see only one of them
                }

                map[member.Name] = InitialValue(member, isPrimary, compilation, allowInternal);
            }
        }

        if (decl is not null && !ApplyBody(decl, map, compilation, allowInternal))
        {
            return null;
        }

        return map;
    }

    private static string? InitialValue(StoredMember member, bool isPrimary, Compilation compilation, bool allowInternal)
    {
        if (member.Positional)
        {
            // The compiler assigns a positional property from the parameter of the same name.
            return isPrimary ? EscapeName(member.Name) : null;
        }

        if (member.Initializer is null)
        {
            return DefaultOf(member.Type);
        }

        // An initializer cannot read the object, so one that cannot be exported leaves only its own member unknown.
        var model = ModelFor(compilation, member.Initializer.SyntaxTree);
        return ContractExpressionCanonicalizer.TryCanonicalize(model, member.Initializer, allowInternal, out var canon) && !ReadsInstance(canon)
            ? canon
            : null;
    }

    /// <summary>The projection of the base constructor that <paramref name="decl"/> (or the primary constructor <paramref name="primaryDecl"/>) calls.</summary>
    private static Dictionary<string, string?>? BaseProjection(
        INamedTypeSymbol type,
        ConstructorDeclarationSyntax? decl,
        TypeDeclarationSyntax? primaryDecl,
        Compilation compilation,
        bool allowInternal,
        int depth)
    {
        if (type.BaseType is not { } baseType)
        {
            return null;
        }

        if (baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            return new Dictionary<string, string?>(StringComparer.Ordinal);
        }

        if (decl?.Initializer is { } baseInit)
        {
            var model = ModelFor(compilation, baseInit.SyntaxTree);
            return model.GetSymbolInfo(baseInit).Symbol is IMethodSymbol target
                ? Chain(model, target, baseInit.ArgumentList, compilation, allowInternal, depth)
                : null;
        }

        if (primaryDecl?.BaseList?.Types.FirstOrDefault() is PrimaryConstructorBaseTypeSyntax primaryBase)
        {
            var model = ModelFor(compilation, primaryBase.SyntaxTree);
            return model.GetSymbolInfo(primaryBase).Symbol is IMethodSymbol target
                ? Chain(model, target, primaryBase.ArgumentList, compilation, allowInternal, depth)
                : null;
        }

        var implicitBase = baseType.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        return implicitBase is null ? null : Chain(null, implicitBase, null, compilation, allowInternal, depth);
    }

    /// <summary>The projection of <paramref name="target"/> called with <paramref name="args"/>, over the caller's parameters.</summary>
    private static Dictionary<string, string?>? Chain(
        SemanticModel? model,
        IMethodSymbol target,
        ArgumentListSyntax? args,
        Compilation compilation,
        bool allowInternal,
        int depth)
    {
        var argCount = args?.Arguments.Count ?? 0;
        if (argCount != target.Parameters.Length)
        {
            return null; // optional parameters left out, or `params`: not followed
        }

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < argCount; i++)
        {
            var arg = args!.Arguments[i];
            if (arg.NameColon is not null || !arg.RefKindKeyword.IsKind(SyntaxKind.None) ||
                !ContractExpressionCanonicalizer.TryCanonicalize(model!, arg.Expression, allowInternal, out var canon) ||
                ReadsInstance(canon))
            {
                return null;
            }

            bindings[target.Parameters[i].Name] = canon;
        }

        var targetMap = Project(target, compilation, allowInternal, depth + 1);
        if (targetMap is null)
        {
            return null;
        }

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in targetMap)
        {
            if (pair.Value is null)
            {
                result[pair.Key] = null;
                continue;
            }

            if (!ProjectionSubstitution.TryApply(pair.Value, bindings, null, out var value))
            {
                return null;
            }

            result[pair.Key] = value;
        }

        return result;
    }

    /// <summary>
    /// Runs the statements of a constructor body over <paramref name="map"/>: its <c>Spec</c> contracts, then only
    /// <c>member = expression</c> assignments to stored members of the object. False for anything else.
    /// </summary>
    private static bool ApplyBody(ConstructorDeclarationSyntax decl, Dictionary<string, string?> map, Compilation compilation, bool allowInternal)
    {
        var model = ModelFor(compilation, decl.SyntaxTree);
        List<ExpressionSyntax> expressions;
        if (decl.Body is { } body)
        {
            expressions = new List<ExpressionSyntax>();
            foreach (var statement in body.Statements.Where(s => !LeadingContractBlock.IsTrailingConstructionCheck(s)))
            {
                if (statement is not ExpressionStatementSyntax es)
                {
                    return false;
                }

                expressions.Add(es.Expression);
            }
        }
        else if (decl.ExpressionBody is { } arrow)
        {
            expressions = new List<ExpressionSyntax> { arrow.Expression };
        }
        else
        {
            return false;
        }

        foreach (var expr in expressions)
        {
            if (expr is InvocationExpressionSyntax inv && IsSpecCall(model, inv, out _))
            {
                continue;
            }

            if (expr is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assign ||
                assign.Left is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }) ||
                model.GetSymbolInfo(assign.Left).Symbol is not { IsStatic: false } target ||
                !IsStoredMemberSymbol(target, compilation) ||
                !map.ContainsKey(target.Name))
            {
                return false;
            }

            // A right-hand side that changes something (`A = x++; B = x;`, an assignment, a ref or out argument, a call
            // that is not known to be pure) is not a value over the parameters: the constructor is left out (#152).
            if (HasSideEffects(model, assign.Right) ||
                !ContractExpressionCanonicalizer.TryCanonicalize(model, assign.Right, allowInternal, out var canon) ||
                !ProjectionSubstitution.TryApply(canon, null, map, out var value))
            {
                return false;
            }

            map[target.Name] = value;
        }

        return true;
    }

    /// <summary>
    /// True when evaluating <paramref name="expr"/> may change a variable, a parameter or other state: it assigns,
    /// increments or decrements, passes a <c>ref</c>, <c>out</c> or <c>in</c> argument, awaits, or calls a method that is
    /// not <c>[Verifiable]</c> or <c>[PureAxiom]</c> code (a lambda's body counts too).
    /// </summary>
    private static bool HasSideEffects(SemanticModel model, ExpressionSyntax expr)
    {
        foreach (var node in expr.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case AssignmentExpressionSyntax:
                case PrefixUnaryExpressionSyntax pre when pre.IsKind(SyntaxKind.PreIncrementExpression) || pre.IsKind(SyntaxKind.PreDecrementExpression):
                case PostfixUnaryExpressionSyntax post when post.IsKind(SyntaxKind.PostIncrementExpression) || post.IsKind(SyntaxKind.PostDecrementExpression):
                case AwaitExpressionSyntax:
                case ArgumentSyntax arg when !arg.RefKindKeyword.IsKind(SyntaxKind.None):
                    return true;
                case InvocationExpressionSyntax inv when model.GetSymbolInfo(inv).Symbol is IMethodSymbol callee && !IsPureCallee(callee, model.GetOperation(inv)):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a constructor may call <paramref name="callee"/> and still be a projection: <c>[Verifiable]</c> or
    /// <c>[PureAxiom]</c> code, a built-in operator, <c>Spec</c>, or a framework member the analyzer trusts in code and in
    /// specifications alike, with its argument gate holding at <paramref name="site"/> (the manifest, shared with the
    /// analyzer: <c>Bcl/BclTrust.cs</c>, #131). So a constructor that calls something the analyzer refuses
    /// (<c>string.Format</c>, <c>int.Parse</c>, <c>ImmutableArray.Sort</c>) is never projected.
    /// </summary>
    private static bool IsPureCallee(IMethodSymbol callee, IOperation? site)
    {
        if (callee.MethodKind == MethodKind.BuiltinOperator || IsInVerifiableScope(callee) ||
            HasAttribute(callee, TypeRefHelper.PureAxiomAttributeMetadataName))
        {
            return true;
        }

        if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(callee.ContainingType), "Verifiable.Contracts.Spec", StringComparison.Ordinal))
        {
            return true;
        }

        return Verifiable.Analyzers.Bcl.BclTrust.IsFrameworkMember(callee) &&
               Verifiable.Analyzers.Bcl.BclTrust.IsTrusted(callee, Verifiable.Analyzers.Bcl.BclUse.Both, site);
    }

    private static bool IsStoredMemberSymbol(ISymbol symbol, Compilation compilation) =>
        symbol switch
        {
            IFieldSymbol { IsConst: false } => true,
            IPropertySymbol p => p.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
            {
                ParameterSyntax => true,
                PropertyDeclarationSyntax pd => IsAutoProperty(p, pd),
                _ => false,
            },
            _ => false,
        };

    private static string DefaultOf(ITypeSymbol type) => $"default({TypeRefHelper.ToGlobalTypeName(type)})";

    private static string EscapeName(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>
    /// Rewrites a canonical expression: a parameter becomes its argument, and a read of a stored member of the object
    /// under construction (<c>__verifiable_this.X</c>) becomes the member's value so far.
    /// </summary>
    private sealed class ProjectionSubstitution : CSharpSyntaxRewriter
    {
        private readonly IReadOnlyDictionary<string, string>? _parameters;
        private readonly IReadOnlyDictionary<string, string?>? _members;
        private bool _failed;
        private bool _unknown;

        private ProjectionSubstitution(IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string?>? members)
        {
            _parameters = parameters;
            _members = members;
        }

        /// <summary>
        /// False when the expression cannot be rewritten (it uses the object other than by reading a stored member, or
        /// a lambda hides a parameter). <paramref name="value"/> is null when it reads a member whose value is unknown.
        /// </summary>
        public static bool TryApply(
            string canonical,
            IReadOnlyDictionary<string, string>? parameters,
            IReadOnlyDictionary<string, string?>? members,
            out string? value)
        {
            value = null;
            var expr = SyntaxFactory.ParseExpression(canonical);
            if (expr.ContainsDiagnostics)
            {
                return false;
            }

            if (parameters is not null && expr.DescendantNodes().Any(n =>
                    n is SimpleLambdaExpressionSyntax sl && parameters.ContainsKey(sl.Parameter.Identifier.ValueText) ||
                    n is ParenthesizedLambdaExpressionSyntax pl && pl.ParameterList.Parameters.Any(p => parameters.ContainsKey(p.Identifier.ValueText))))
            {
                return false;
            }

            var rewriter = new ProjectionSubstitution(parameters, members);
            var rewritten = rewriter.Visit(expr);
            if (rewriter._failed || rewritten is null)
            {
                return false;
            }

            value = rewriter._unknown ? null : rewritten.NormalizeWhitespace().ToFullString();
            return true;
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            if (node.Expression is IdentifierNameSyntax { Identifier.ValueText: ContractExpressionCanonicalizer.ThisPlaceholder })
            {
                if (_members is null || node.Parent is InvocationExpressionSyntax inv && inv.Expression == node ||
                    !_members.TryGetValue(node.Name.Identifier.ValueText, out var current))
                {
                    _failed = true;
                    return node;
                }

                if (current is null)
                {
                    _unknown = true;
                    return node;
                }

                return Parenthesized(current);
            }

            return node.WithExpression((ExpressionSyntax)Visit(node.Expression)!);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            var name = node.Identifier.ValueText;
            if (name == ContractExpressionCanonicalizer.ThisPlaceholder)
            {
                _failed = true;
                return node;
            }

            if (_parameters is null || !_parameters.TryGetValue(name, out var argument) ||
                node.Parent is NameColonSyntax or NameEqualsSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax ||
                node.Parent is MemberAccessExpressionSyntax ma && ma.Name == node ||
                node.Parent is MemberBindingExpressionSyntax ||
                node.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } asg && asg.Left == node)
            {
                return node;
            }

            return Parenthesized(argument);
        }

        private static ExpressionSyntax Parenthesized(string text) =>
            SyntaxFactory.ParenthesizedExpression(SyntaxFactory.ParseExpression(text));
    }
}
