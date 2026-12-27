using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>Every constructor ends with the check, and lets no one see the value before it.</summary>
internal static partial class RuledShape
{
    private const string EndWithCheck = "end every constructor with `VerifiableEntry.Built(this);`";

    private static void AddConstructorReasons(Compilation compilation, INamedTypeSymbol type, List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        var declared = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (declared.Count == 0 && !IsAlias(type))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.NoConstructor,
                $"it declares no constructor: write one and {EndWithCheck}", Refuses: true));
        }

        foreach (var constructor in declared)
        {
            AddDeclarationsReasons(compilation, type, constructor, reasons, cancellationToken);
        }
    }

    private static void AddDeclarationsReasons(Compilation compilation, INamedTypeSymbol type, IMethodSymbol constructor, List<ShapeReason> reasons,
        CancellationToken cancellationToken)
    {
        // Both parts of a partial constructor. An alias's generated constructor runs `IsValid`.
        var written = StorageAnalysis.Declarations(constructor, cancellationToken).Where(s => !IsGenerated(s.SyntaxTree, cancellationToken)).ToList();
        var bodies = written.Where(s => s is not ConstructorDeclarationSyntax { Body: null, ExpressionBody: null }).ToList();
        if (written.Count > 0 && bodies.Count == 0)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.UnreadableConstructor,
                "the body of a constructor cannot be read (`extern`, or a partial one with no implementation): write it in C#", Refuses: true));
        }

        foreach (var syntax in bodies)
        {
            AddConstructorReason(compilation, type, constructor, syntax, reasons, cancellationToken);
        }
    }

    private static readonly ConditionalWeakTable<SyntaxTree, object> Generated = new();

    /// <summary>Whether a Verifiable generator wrote the file. Asked of every declaration, so remembered for each file.</summary>
    private static bool IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) =>
        (bool)Generated.GetValue(tree, t => GeneratorOutputMarker.HasValidStamp(t.GetText(cancellationToken).ToString()));

    private static void AddConstructorReason(Compilation compilation, INamedTypeSymbol type, IMethodSymbol constructor, SyntaxNode syntax,
        List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        if (syntax is not ConstructorDeclarationSyntax declaration)
        {
            var form = type.IsRecord ? "it is a positional record" : "it has a primary constructor";
            reasons.Add(new ShapeReason(ShapeReasonKind.PositionalConstructor,
                $"{form}: declare get-only properties and an explicit constructor, and {EndWithCheck}", Refuses: true));
            return;
        }

        var onlyChains = declaration.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) == true &&
            declaration.Body is { Statements.Count: 0 };
        if (IsAlias(type))
        {
            if (!onlyChains)
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.AliasConstructor,
                "a constructor of your own in a type alias can set `Value` past `IsValid`: remove it, or chain `: this(value)` with an empty body", Refuses: false));
            }

            return;
        }

        var last = declaration.Body?.Statements.LastOrDefault();
        if (last is null || !LeadingContractBlock.IsTrailingConstructionCheck(last))
        {
            if (!(onlyChains && ConstructionChecks.Of(compilation, constructor, cancellationToken) == ConstructionCheckRun.Chained))
            {
                reasons.Add(new ShapeReason(ShapeReasonKind.NoTrailingCheck,
                $"a constructor does not end with the check: {EndWithCheck}, or chain `: this(...)` to one with an empty body", Refuses: true));
            }

            return;
        }

        AddBodyReasons(compilation, declaration, reasons, cancellationToken);
    }

    private static void AddBodyReasons(Compilation compilation, ConstructorDeclarationSyntax declaration, List<ShapeReason> reasons, CancellationToken cancellationToken)
    {
        var body = declaration.Body!;
        if (body.DescendantNodes(n => n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)).OfType<ReturnStatementSyntax>().Any())
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.ReturnBeforeCheck,
                "a constructor can `return` before the check: remove the `return`", Refuses: true));
        }

        if (LetsThisOutIn(compilation, body.Statements.Where(s => !LeadingContractBlock.IsTrailingConstructionCheck(s)), cancellationToken))
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.ThisLetOut,
                "a constructor lets `this` out before the check (passed on, captured, or a method or property of its own run): " +
                "until then, use `this` only for fields and auto-properties", Refuses: true));
        }
    }

    /// <summary>
    /// The member of <paramref name="type"/> or of a source base that lets <see langword="this"/> out before the value is
    /// finished, so that whoever gets it sees the value still change; null when none does. It follows the calls on
    /// <see langword="this"/> from each member that can run by then, and takes what it cannot follow as letting it out.
    /// </summary>
    internal static string? WhereItselfIsLetOut(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        // The source of another project is not read here: a base of one is judged as a base of another assembly.
        var pending = new Stack<IMethodSymbol>(RunBeforeFinished(type)
            .Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingAssembly, compilation.Assembly)));
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        while (pending.Count > 0)
        {
            var method = pending.Pop();
            if (visited.Add(method) && LetsThisOutOf(compilation, type, method, pending, cancellationToken))
            {
                var name = method.MethodKind == MethodKind.Constructor ? method.ContainingType.Name : method.AssociatedSymbol?.Name ?? method.Name;
                return method.ContainingType.Name + "." + name;
            }
        }

        return null;
    }

    /// <summary>
    /// The constructors and setters, which an initializer or a <see langword="with"/> runs. Where there is a setter, so
    /// that the value can still change, the getters and the serializers' callbacks too.
    /// </summary>
    private static IEnumerable<IMethodSymbol> RunBeforeFinished(INamedTypeSymbol type)
    {
        var members = new List<IMethodSymbol>();
        for (var cur = type; cur is { SpecialType: not SpecialType.System_Object }; cur = cur.BaseType)
        {
            members.AddRange(cur.GetMembers().OfType<IMethodSymbol>().Where(m => !m.IsStatic));
        }

        var early = members.Where(m => m.MethodKind is MethodKind.Constructor or MethodKind.PropertySet);
        return members.Exists(m => m.MethodKind == MethodKind.PropertySet)
            ? early.Concat(members.Where(m => m.MethodKind == MethodKind.PropertyGet || HasDeserializingAttribute(m))).Concat(JsonCallbacks(type))
            : early;
    }

    private static bool HasDeserializingAttribute(IMethodSymbol method) =>
        HasAttribute(method, "System.Runtime.Serialization.OnDeserializingAttribute") ||
        HasAttribute(method, "System.Runtime.Serialization.OnDeserializedAttribute");

    private static IEnumerable<IMethodSymbol> JsonCallbacks(INamedTypeSymbol type) =>
        type.AllInterfaces
            .Where(i => i.ToDisplayString() is "System.Text.Json.Serialization.IJsonOnDeserializing" or "System.Text.Json.Serialization.IJsonOnDeserialized")
            .SelectMany(i => i.GetMembers())
            .Select(type.FindImplementationForInterfaceMember)
            .OfType<IMethodSymbol>();

    private static bool LetsThisOutOf(Compilation compilation, INamedTypeSymbol type, IMethodSymbol method, Stack<IMethodSymbol> pending, CancellationToken cancellationToken)
    {
        // A primary constructor, and a positional record's accessor, have no body and nothing to say of `this`.
        var written = StorageAnalysis.Declarations(method, cancellationToken)
            .Where(s => s is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or ArrowExpressionClauseSyntax).ToList();
        var bodies = written.SelectMany(s => BodyOf(compilation, s, cancellationToken)).ToList();
        if (written.Count > 0 && !written.Exists(HasABody) && (method.IsExtern || written.Any(IsPartialWithNoBody)))
        {
            return true;
        }

        var operations = bodies.Select(node => compilation.GetSemanticModel(node.SyntaxTree).GetOperation(node, cancellationToken))
            .OfType<IOperation>().SelectMany(Run);
        return operations.Any(o => !StaysWithin(compilation, type, o, pending)) || GoesOnAfterACheck(compilation, method, bodies, cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="operation"/> keeps <see langword="this"/> where it is: it is no use of it, or one of its own
    /// fields or auto-properties, or a call of a plain method of its own whose code is followed (added to
    /// <paramref name="pending"/>). Every other use lets it out.
    /// </summary>
    private static bool StaysWithin(Compilation compilation, INamedTypeSymbol type, IOperation operation, Stack<IMethodSymbol> pending)
    {
        // A local function's own code is read where it is written; one handed on may run at any time.
        if (operation is IMethodReferenceOperation { Method.MethodKind: MethodKind.LocalFunction })
        {
            return false;
        }

        if (operation is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } self)
        {
            return true;
        }

        if (IsInALambda(self))
        {
            return false;
        }

        return self.Parent switch
        {
            IFieldReferenceOperation field => field.Instance == self,
            IPropertyReferenceOperation property when property.Instance == self =>
                IsStoredOnly(property.Property) || !TakesAHandler(property.Arguments) &&
                    Follow(compilation, type, pending, property.Property.GetMethod, property.Property.SetMethod),
            IInvocationOperation call when call.Instance == self =>
                !TakesAHandler(call.Arguments) && Follow(compilation, type, pending, call.TargetMethod),
            _ => false,
        };
    }

    /// <summary>A property the compiler writes whole: an auto-property, or a positional record's.</summary>
    private static bool IsStoredOnly(IPropertySymbol property) => IsAutoProperty(property) || IsPositional(property);

    private static bool IsPositional(IPropertySymbol property) =>
        property is { IsVirtual: false, IsOverride: false, DeclaringSyntaxReferences.IsEmpty: false } &&
        property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is ParameterSyntax);

    /// <summary>An interpolated-string handler may be given the receiver, which no argument shows.</summary>
    private static bool TakesAHandler(IEnumerable<IArgumentOperation> arguments) =>
        arguments.Any(a => a.DescendantsAndSelf().Any(o => o is IInterpolatedStringHandlerCreationOperation));

    private static bool IsInALambda(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds the code a call on <see langword="this"/> runs, or answers that it is not a call that can be followed.</summary>
    private static bool Follow(Compilation compilation, INamedTypeSymbol type, Stack<IMethodSymbol> pending, params IMethodSymbol?[] called)
    {
        foreach (var method in called.OfType<IMethodSymbol>().Select(m => m.OriginalDefinition))
        {
            if (!IsPlainMethodOf(type, method) || !IsWrittenHere(compilation, method))
            {
                return false;
            }

            pending.Push(method);
        }

        return true;
    }

    /// <summary>
    /// An ordinary method or accessor of <paramref name="type"/> or a base of it, not of an extension, that runs where it
    /// is called and is the one that runs there.
    /// </summary>
    private static bool IsPlainMethodOf(INamedTypeSymbol type, IMethodSymbol method) =>
        IsMethodOrAccessor(method) && !MayRunOtherCode(method) && IsDeclaredBy(type, method.ContainingType);

    private static bool IsMethodOrAccessor(IMethodSymbol method) =>
        method is { MethodKind: MethodKind.Ordinary or MethodKind.PropertyGet or MethodKind.PropertySet, IsAsync: false, IsExtern: false };

    /// <summary>Overridable, or a generic virtual one, whose override is chosen at each call.</summary>
    private static bool MayRunOtherCode(IMethodSymbol method) =>
        IsOverridable(method) || method.IsGenericMethod && (method.IsVirtual || method.IsOverride);

    private static bool IsDeclaredBy(INamedTypeSymbol type, INamedTypeSymbol declaring)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declaring.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOverridable(IMethodSymbol method) =>
        method is { IsSealed: false, ContainingType.IsSealed: false } && (method.IsVirtual || method.IsAbstract || method.IsOverride);

    /// <summary>
    /// Whether the code of <paramref name="method"/> is written by hand, in trees of this compilation, and does not wait
    /// to run: a body with no <c>yield</c>, or the bodiless accessor the compiler writes.
    /// </summary>
    private static bool IsWrittenHere(Compilation compilation, IMethodSymbol method)
    {
        var written = StorageAnalysis.Declarations(method, CancellationToken.None).ToList();
        if (written.Count == 0 || !written.TrueForAll(s => compilation.ContainsSyntaxTree(s.SyntaxTree)))
        {
            return false;
        }

        var bodies = written.Where(HasABody).ToList();
        return bodies.Count == 0
            ? written.TrueForAll(s => s is AccessorDeclarationSyntax && !IsPartialWithNoBody(s))
            : !bodies.SelectMany(b => b.DescendantNodes(n => n is not LocalFunctionStatementSyntax)).Any(n => n is YieldStatementSyntax);
    }

    private static bool HasABody(SyntaxNode declaration) => declaration switch
    {
        BaseMethodDeclarationSyntax m => m.Body is not null || m.ExpressionBody is not null,
        AccessorDeclarationSyntax a => a.Body is not null || a.ExpressionBody is not null,
        ArrowExpressionClauseSyntax => true,
        _ => false,
    };

    /// <summary>A constructor that chains into a check hands the value to the rules before its own body has run.</summary>
    private static bool GoesOnAfterACheck(Compilation compilation, IMethodSymbol method, List<SyntaxNode> bodies, CancellationToken cancellationToken) =>
        method.MethodKind == MethodKind.Constructor && bodies.Count > 0 &&
        ConstructionChecks.Of(compilation, method, cancellationToken) == ConstructionCheckRun.Chained;

    private static IEnumerable<SyntaxNode> BodyOf(Compilation compilation, SyntaxNode declaration, CancellationToken cancellationToken)
    {
        var (block, arrow) = declaration switch
        {
            BaseMethodDeclarationSyntax m => (m.Body, m.ExpressionBody),
            AccessorDeclarationSyntax a => (a.Body, a.ExpressionBody),
            _ => (null, declaration as ArrowExpressionClauseSyntax),
        };
        if (block is not null)
        {
            return block.Statements.Where(s => !IsGuardsOwnCall(compilation, block, s, cancellationToken));
        }

        return arrow is null ? [] : [arrow.Expression];
    }

    /// <summary>
    /// The leading guard call or the trailing check of the generated class, which change nothing: a generator sees no such
    /// class, and a member of the user's own of that name is code like any other.
    /// </summary>
    private static bool IsGuardsOwnCall(Compilation compilation, BlockSyntax block, StatementSyntax statement, CancellationToken cancellationToken) =>
        (statement == LeadingContractBlock.LeadingEntryGuard(block) || LeadingContractBlock.IsTrailingConstructionCheck(statement)) &&
        compilation.GetSemanticModel(statement.SyntaxTree).GetSymbolInfo(((ExpressionStatementSyntax)statement).Expression, cancellationToken)
            .Symbol?.DeclaringSyntaxReferences.All(r => IsGenerated(r.SyntaxTree, cancellationToken)) != false;

    private static bool IsPartialWithNoBody(SyntaxNode declaration) =>
        declaration.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault()?.Modifiers.Any(SyntaxKind.PartialKeyword) == true;

    private static bool LetsThisOutIn(Compilation compilation, IEnumerable<SyntaxNode> code, CancellationToken cancellationToken) =>
        code.Select(node => compilation.GetSemanticModel(node.SyntaxTree).GetOperation(node, cancellationToken))
            .OfType<IOperation>()
            .SelectMany(o => o.DescendantsAndSelf())
            .OfType<IInstanceReferenceOperation>()
            .Any(LetsThisOut);

    private static bool LetsThisOut(IInstanceReferenceOperation self)
    {
        if (self.ReferenceKind != InstanceReferenceKind.ContainingTypeInstance)
        {
            return false; // The object an initializer or a pattern builds, not `this`.
        }

        for (var parent = self.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return true;
            }
        }

        return self.Parent switch
        {
            IFieldReferenceOperation field => field.Instance != self,
            IPropertyReferenceOperation property => property.Instance != self || !IsAutoProperty(property.Property),
            _ => true,
        };
    }

    /// <summary>
    /// A property whose accessors only store and read a value: none has a body, in either part of a partial one. An
    /// <see langword="override"/> counts where it stores what a sealed type's <see langword="abstract"/> base only names.
    /// </summary>
    private static bool IsAutoProperty(IPropertySymbol property) =>
        property is { IsVirtual: false, IsAbstract: false, IsExtern: false, DeclaringSyntaxReferences.IsEmpty: false } &&
        (!property.IsOverride || property is { ContainingType.IsSealed: true, OverriddenProperty.IsAbstract: true }) &&
        !CheckedCodeRules.IsPartialMember(property) &&
        property.DeclaringSyntaxReferences.All(r => r.GetSyntax() is PropertyDeclarationSyntax declaration && CheckedCodeRules.IsAutoPropertyDeclaration(declaration));
}
