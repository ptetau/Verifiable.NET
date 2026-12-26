using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// Only a constructor, before its check, writes what the rule reads. Every write in every other body of every part of the
/// type is looked for, whatever member it is in.
/// </summary>
internal static partial class RuledShape
{
    private static void AddWriteReasons(Compilation compilation, INamedTypeSymbol type, RuleReads reads, List<string> reasons,
        CancellationToken cancellationToken)
    {
        var storage = OwnBodies(compilation, type, cancellationToken)
            .SelectMany(body => body.DescendantsAndSelf())
            .SelectMany(operation => Written(compilation, type, operation));
        foreach (var written in storage)
        {
            if (WhyNotWritten(written, reads) is { } why)
            {
                reasons.Add(why);
            }
        }
    }

    /// <summary>The methods, accessors, operators and finalizer of the type and the types in it: every body but a constructor's.</summary>
    private static IEnumerable<IOperation> OwnBodies(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var declarations = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken))
            .Where(s => !IsGenerated(s.SyntaxTree, cancellationToken) && compilation.ContainsSyntaxTree(s.SyntaxTree));
        foreach (var declaration in declarations)
        {
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            foreach (var body in declaration.DescendantNodes().Where(HoldsCode))
            {
                if (model.GetOperation(body, cancellationToken) is { } operation)
                {
                    yield return operation;
                }
            }
        }
    }

    private static bool HoldsCode(SyntaxNode node) => node switch
    {
        ConstructorDeclarationSyntax => false,
        BaseMethodDeclarationSyntax or AccessorDeclarationSyntax => true,
        ArrowExpressionClauseSyntax arrow => arrow.Parent is BasePropertyDeclarationSyntax,
        _ => false,
    };

    /// <summary>
    /// The storage of the type an operation may write: a field, auto-property or <see langword="this"/> of a struct that is
    /// not shown to be only read.
    /// </summary>
    private static IEnumerable<ISymbol> Written(Compilation compilation, INamedTypeSymbol type, IOperation operation) => operation switch
    {
        IFieldReferenceOperation field when !IsPlainRead(compilation, field) => Stored(type, field.Field.AssociatedSymbol ?? field.Field),
        // A property is read by value, so only an assignment writes it. One with code writes where its accessor does.
        IPropertyReferenceOperation property when IsAssigned(property) && property.Property.SetMethod is not null && IsAutoProperty(property.Property) => Stored(type, property.Property),
        IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance, Type.IsValueType: true } self
            when IsOfType(type, self.Type) && !IsMemberAccess(self) && !IsPlainRead(compilation, self) => [type],
        _ => [],
    };

    private static IEnumerable<ISymbol> Stored(INamedTypeSymbol type, ISymbol member) =>
        !member.IsStatic && IsOfType(type, member.ContainingType) ? [member.OriginalDefinition] : [];

    /// <summary><c>this.X</c>: the member is judged itself.</summary>
    private static bool IsMemberAccess(IInstanceReferenceOperation self) => self.Parent switch
    {
        IMemberReferenceOperation member => member.Instance == self,
        IInvocationOperation call => call.Instance == self && IsMemberOf(self.Type!, call.TargetMethod.ContainingType),
        _ => false,
    };

    private static bool IsAssigned(IOperation use) => use.Parent switch
    {
        IAssignmentOperation assignment => assignment.Target == use,
        IIncrementOrDecrementOperation => true,
        ITupleOperation tuple => IsAssigned(tuple),
        _ => false,
    };

    /// <summary>
    /// The parents under which a variable gives its value and no more. With the cases of <see cref="ReadsUnder"/>, it is a
    /// list of what is known to read: under anything else, the variable is taken as written.
    /// </summary>
    internal static readonly ImmutableHashSet<OperationKind> ReadingParents =
    [
        OperationKind.ArrayCreation, OperationKind.ArrayElementReference, OperationKind.ArrayInitializer, OperationKind.Await,
        OperationKind.Binary, OperationKind.CaseClause, OperationKind.Coalesce, OperationKind.CollectionExpression,
        OperationKind.Conditional, OperationKind.ConditionalAccess, OperationKind.EventAssignment, OperationKind.FieldInitializer,
        // Code that does not compile runs nothing.
        OperationKind.Interpolation, OperationKind.Invalid, OperationKind.IsNull, OperationKind.IsPattern, OperationKind.IsType, OperationKind.Lock,
        OperationKind.Loop, OperationKind.NameOf, OperationKind.PropertyInitializer, OperationKind.Range, OperationKind.Return,
        OperationKind.Spread, OperationKind.Switch, OperationKind.SwitchExpression, OperationKind.Throw, OperationKind.TupleBinary,
        OperationKind.Unary, OperationKind.Using, OperationKind.VariableInitializer, OperationKind.With, OperationKind.YieldReturn,
    ];

    /// <summary>Whether a variable is only read where it is used. A <see langword="ref"/> to it leaves no operation, so the syntax is asked too.</summary>
    private static bool IsPlainRead(Compilation compilation, IOperation use)
    {
        if (IsTakenByRef(use.Syntax))
        {
            return false;
        }

        var parent = use.Parent;
        while (parent is IParenthesizedOperation or IConversionOperation { Conversion.IsIdentity: true })
        {
            use = parent;
            parent = use.Parent;
        }

        return parent is not null && ReadsUnder(compilation, parent, use);
    }

    private static bool IsTakenByRef(SyntaxNode node)
    {
        while (node.Parent is ParenthesizedExpressionSyntax or CheckedExpressionSyntax ||
            node.Parent?.IsKind(SyntaxKind.SuppressNullableWarningExpression) == true)
        {
            node = node.Parent;
        }

        return node.Parent is RefExpressionSyntax;
    }

    private static bool ReadsUnder(Compilation compilation, IOperation parent, IOperation use) => parent switch
    {
        // A field or element of a struct is stored in the struct.
        IFieldReferenceOperation field => use.Type is { IsReferenceType: true } || IsPlainRead(compilation, field),
        IInlineArrayAccessOperation element => element.Type?.IsRefLikeType == false && IsPlainRead(compilation, element),
        ITupleOperation tuple => IsPlainRead(compilation, tuple),
        IArgumentOperation argument => argument.Parameter?.RefKind == RefKind.None || KeepsNothing(compilation, argument),
        IAssignmentOperation assignment => assignment.Value == use &&
            (parent is not IDeconstructionAssignmentOperation || use.Type?.IsTupleType == true || !MayBeChangedInPlace(use)),
        _ => ReadsAsReceiver(parent, use) ?? ReadingParents.Contains(parent.Kind),
    };

    /// <summary>The parents that run code on the variable itself, or null when <paramref name="parent"/> is none of them.</summary>
    private static bool? ReadsAsReceiver(IOperation parent, IOperation use) => parent switch
    {
        IInvocationOperation call => ReadsReceiver(use, call.TargetMethod),
        IPropertyReferenceOperation property when property.Instance == use =>
            ReadsReceiver(use, IsAssigned(property) ? property.Property.SetMethod : property.Property.GetMethod),
        // A delegate over a struct holds a copy.
        IMethodReferenceOperation => true,
        IImplicitIndexerReferenceOperation => use.Type is { IsReferenceType: true },
        IConversionOperation conversion => conversion.Type is not { IsRefLikeType: true } || use.Type is not { IsValueType: true, SpecialType: SpecialType.None },
        IForEachLoopOperation loop => loop.Syntax is not ForEachStatementSyntax { Type: RefTypeSyntax } && !MayBeChangedInPlace(use),
        _ => null,
    };

    /// <summary>Whether code run on <paramref name="receiver"/> cannot change it, nor hand out a way to.</summary>
    private static bool ReadsReceiver(IOperation receiver, IMethodSymbol? method)
    {
        if (receiver.Type is not { IsReferenceType: false } type)
        {
            return true;
        }

        // A member of an extension block may take the receiver by `ref`.
        if (method is null || !IsMemberOf(type, method.ContainingType) || HandsOutStorage(type, method))
        {
            return false;
        }

        return method.IsReadOnly || !MayBeChangedInPlace(receiver);
    }

    private static bool ReturnsAReference(IMethodSymbol method) => method.ReturnsByRef || method.ReturnsByRefReadonly;

    /// <summary>Whether what <paramref name="method"/> returns may be a way into the receiver.</summary>
    private static bool HandsOutStorage(ITypeSymbol receiver, IMethodSymbol method) =>
        ReturnsAReference(method) || method.ReturnType.IsRefLikeType && !receiver.IsReadOnly;

    private static bool IsMemberOf(ITypeSymbol type, INamedTypeSymbol declaring)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declaring.OriginalDefinition))
            {
                return true;
            }
        }

        return declaring.TypeKind == TypeKind.Interface;
    }

    /// <summary>
    /// A struct that is not <see langword="readonly"/>, where it is not copied before code runs on it: a field that is not
    /// <see langword="readonly"/>, and any field in an <see langword="init"/> accessor.
    /// </summary>
    private static bool MayBeChangedInPlace(IOperation value) =>
        value.Type is { IsValueType: true, IsReadOnly: false, SpecialType: SpecialType.None, TypeKind: not TypeKind.Enum } &&
        (value is IFieldReferenceOperation { Field.IsReadOnly: false } ||
            value.Syntax.Ancestors().OfType<AccessorDeclarationSyntax>().Any(a => a.IsKind(SyntaxKind.InitAccessorDeclaration)));

    /// <summary>
    /// An <see langword="in"/> argument of a method of .NET or of this assembly that returns nothing which could hold on to it.
    /// <c>Unsafe</c> and <c>MemoryMarshal</c> make a writable reference of it.
    /// </summary>
    private static bool KeepsNothing(Compilation compilation, IArgumentOperation argument)
    {
        var method = argument.Parent switch
        {
            IInvocationOperation call => call.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            _ => null,
        };
        if (argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out || method is null || HandsOutAReference(method))
        {
            return false;
        }

        var definition = method.OriginalDefinition;
        return ConstructionSets.IsTrusted(definition, compilation) ||
            SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly) && !IsChosenAtRunTime(definition);
    }

    private static bool HandsOutAReference(IMethodSymbol method) =>
        ReturnsAReference(method) || method.ReturnType.IsRefLikeType || IsOfAReferenceMaker(method.ContainingType) ||
        method.Parameters.Any(p => p.RefKind is RefKind.Ref or RefKind.Out && p.Type.IsRefLikeType);

    private static bool IsOfAReferenceMaker(INamedTypeSymbol declaring) => declaring.IsRefLikeType || declaring.Name is "Unsafe" or "MemoryMarshal";

    private static string? WhyNotWritten(ISymbol written, RuleReads reads)
    {
        if (written is INamedTypeSymbol)
        {
            return "its code assigns `this`, or passes it by `ref`, outside a constructor, which replaces the whole value: remove that";
        }

        if (reads.Reads(written))
        {
            return $"`{written.Name}`, which the rule reads, is written (or handed out by `ref`) outside a constructor: write it only in " +
                "a constructor, before its check, and change it by building a new value";
        }

        return CarriesAFact(written)
            ? $"`{written.Name}` is written outside a constructor, and may get a value its type does not allow: write it only in a constructor"
            : null;
    }
}
