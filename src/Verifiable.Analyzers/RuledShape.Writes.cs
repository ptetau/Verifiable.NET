using System.Collections.Generic;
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
    private static void AddWriteReasons(Compilation compilation, INamedTypeSymbol type, RuleReads reads, List<ShapeReason> reasons,
        CancellationToken cancellationToken)
    {
        var storage = OwnBodies(compilation, type, cancellationToken)
            .SelectMany(body => body.DescendantsAndSelf())
            .SelectMany(operation => Written(type, operation));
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

    /// <summary>The storage of the type an operation writes: a field, auto-property or <see langword="this"/> of a struct.</summary>
    private static IEnumerable<ISymbol> Written(INamedTypeSymbol type, IOperation operation) => operation switch
    {
        IFieldReferenceOperation field when IsHandedOut(field) => Stored(type, field.Field.AssociatedSymbol ?? field.Field),
        // A property is read by value, so only an assignment writes it. One with code writes where its accessor does.
        IPropertyReferenceOperation property when IsAssigned(property) && property.Property.SetMethod is not null && IsAutoProperty(property.Property) =>
            Stored(type, property.Property),
        IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance, Type.IsValueType: true } self
            when IsOfType(type, self.Type) && IsHandedOut(self) => [type],
        _ => [],
    };

    private static IEnumerable<ISymbol> Stored(INamedTypeSymbol type, ISymbol member) =>
        !member.IsStatic && IsOfType(type, member.ContainingType) ? [member.OriginalDefinition] : [];

    private static bool IsAssigned(IOperation use) => use.Parent switch
    {
        IAssignmentOperation assignment => assignment.Target == use,
        IIncrementOrDecrementOperation => true,
        ITupleOperation tuple => IsAssigned(tuple),
        _ => false,
    };

    /// <summary>
    /// Whether the variable itself is handed out, not its value. A struct that passes is <see langword="readonly"/>, so code
    /// run on a variable cannot change it: only the places where the language names the variable can.
    /// </summary>
    private static bool IsHandedOut(IOperation use)
    {
        if (IsTakenByRef(use.Syntax))
        {
            return true;
        }

        var parent = use.Parent;
        while (parent is IParenthesizedOperation or IConversionOperation { Conversion.IsIdentity: true })
        {
            use = parent;
            parent = use.Parent;
        }

        // `fixed` hands out a pointer into the variable.
        if (Unwrapped(use.Syntax).Parent is EqualsValueClauseSyntax { Parent.Parent.Parent: FixedStatementSyntax })
        {
            return use.Type is { IsReferenceType: false };
        }

        return parent switch
        {
            // The compiler may call an extension on the variable itself, by `ref`, with no operation that shows it. Which member it
            // takes is not predicted: only `IEnumerable` always comes before an extension.
            ISpreadOperation => use.Type is { IsReferenceType: false } type &&
                !type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable),
            IImplicitIndexerReferenceOperation element when element.Instance == use =>
                IsExtensionReceiver(use, element.LengthSymbol) || IsExtensionReceiver(use, element.IndexerSymbol),
            // A field of a struct, or a tuple element, is stored in it. `this.X` is judged as `X`.
            IFieldReferenceOperation field => use is not IInstanceReferenceOperation && use.Type is { IsReferenceType: false } && IsHandedOut(field),
            IArgumentOperation { Parameter: { } taken } => IsByReference(taken),
            IInvocationOperation call => call.Instance == use && IsExtensionReceiver(use, call.TargetMethod),
            IPropertyReferenceOperation property when property.Instance == use => IsExtensionReceiver(use, property.Property),
            IAddressOfOperation => true,
            _ => IsAssigned(use),
        };
    }

    /// <summary>The expression, with what around it is still the same variable: parentheses, <c>!</c> and <see langword="checked"/>.</summary>
    private static SyntaxNode Unwrapped(SyntaxNode node)
    {
        while (node.Parent is ParenthesizedExpressionSyntax or CheckedExpressionSyntax ||
            node.Parent?.IsKind(SyntaxKind.SuppressNullableWarningExpression) == true)
        {
            node = node.Parent;
        }

        return node;
    }

    private static bool IsTakenByRef(SyntaxNode node)
    {
        var parent = Unwrapped(node).Parent;
        return parent is RefExpressionSyntax or MakeRefExpressionSyntax ||
            parent is ArgumentSyntax argument && argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword;
    }

    /// <summary>A <see langword="ref"/> or <see langword="out"/> parameter; and an <see langword="in"/> one that is made writable.</summary>
    private static bool IsByReference(IParameterSymbol parameter) =>
        parameter.RefKind is RefKind.Ref or RefKind.Out ||
        parameter.RefKind != RefKind.None && parameter.ContainingType.Name is "Unsafe" or "MemoryMarshal";

    /// <summary>A member of an extension block, which may take a value receiver by <see langword="ref"/>.</summary>
    private static bool IsExtensionReceiver(IOperation receiver, ISymbol member)
    {
        var declaring = member.ContainingType;
        if (receiver.Type is not { IsReferenceType: false } type || declaring.TypeKind == TypeKind.Interface ||
            declaring.SpecialType == SpecialType.System_Object)
        {
            return false;
        }

        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declaring.OriginalDefinition))
            {
                return false;
            }
        }

        return true;
    }

    private static ShapeReason? WhyNotWritten(ISymbol written, RuleReads reads)
    {
        if (written is INamedTypeSymbol)
        {
            return new ShapeReason(ShapeReasonKind.AssignsThis,
                "its code assigns `this`, or passes it by `ref`, outside a constructor, which replaces the whole value: remove that",
                Refuses: true);
        }

        if (reads.Reads(written))
        {
            return new ShapeReason(ShapeReasonKind.ReadMemberWritten,
                $"`{written.Name}`, which the rule reads, is written (or handed out by `ref`) outside a constructor: write it only in " +
                "a constructor, before its check, and change it by building a new value", Refuses: reads.Names(written));
        }

        return CarriesAFact(written)
            ? new ShapeReason(ShapeReasonKind.FreeMemberWritten,
                $"`{written.Name}` is written outside a constructor, and may get a value its type does not allow: write it only in a constructor",
                Refuses: false)
            : null;
    }
}
