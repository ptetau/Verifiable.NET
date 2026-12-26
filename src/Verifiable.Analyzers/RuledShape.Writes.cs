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
    private static void AddWriteReasons(Compilation compilation, INamedTypeSymbol type, RuleReads reads, List<string> reasons,
        CancellationToken cancellationToken)
    {
        var storage = OwnBodies(compilation, type, cancellationToken)
            .SelectMany(body => body.DescendantsAndSelf())
            .SelectMany(Written)
            .SelectMany(place => Storage(type, place));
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

    /// <summary>What an operation writes, or hands out so that it can be written.</summary>
    private static IEnumerable<IOperation> Written(IOperation operation)
    {
        // `ref x`: a ref local, a ref return or a ref assignment, through which `x` can be written.
        if (operation.Syntax.Parent is RefExpressionSyntax)
        {
            return [operation];
        }

        return operation switch
        {
            IAssignmentOperation assignment => [assignment.Target],
            IIncrementOrDecrementOperation step => [step.Target],
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => [argument.Value],
            IAddressOfOperation address => [address.Reference],
            IInvocationOperation call when CanChangeItsReceiver(call) => [call.Instance!],
            _ => [],
        };
    }

    /// <summary>
    /// A method of a struct that is not <see langword="readonly"/>, run on a <see langword="readonly"/> field where the field
    /// is not copied first: in an <see langword="init"/> accessor.
    /// </summary>
    private static bool CanChangeItsReceiver(IInvocationOperation call) =>
        call.Instance?.Type is { IsValueType: true, IsReadOnly: false, SpecialType: SpecialType.None } && !call.TargetMethod.IsReadOnly &&
        call.Syntax.Ancestors().OfType<AccessorDeclarationSyntax>().Any(a => a.IsKind(SyntaxKind.InitAccessorDeclaration));

    /// <summary>The members of the type a written place is stored in, or the type itself for <see langword="this"/>.</summary>
    private static IEnumerable<ISymbol> Storage(INamedTypeSymbol type, IOperation place) => place switch
    {
        ITupleOperation tuple => tuple.Elements.SelectMany(element => Storage(type, element)),
        IConditionalOperation choice => new[] { choice.WhenTrue, choice.WhenFalse! }.SelectMany(branch => Storage(type, branch)),
        IConversionOperation conversion => Storage(type, conversion.Operand),
        IFieldReferenceOperation field => Stored(type, field.Field.AssociatedSymbol ?? field.Field, field.Instance),
        // A property with code writes where its accessor does, which is looked at itself. Without a setter it cannot be written.
        IPropertyReferenceOperation property => Stored(type,
            property.Property.SetMethod is not null && IsAutoProperty(property.Property) ? property.Property : null, property.Instance),
        IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } self when IsOfType(type, self.Type) => [type],
        _ => [],
    };

    private static IEnumerable<ISymbol> Stored(INamedTypeSymbol type, ISymbol? member, IOperation? instance)
    {
        if (member is { IsStatic: false } && IsOfType(type, member.ContainingType))
        {
            yield return member.OriginalDefinition;
        }

        // A field of a struct is stored in what holds the struct.
        if (instance is { Type.IsValueType: true } and not IInstanceReferenceOperation)
        {
            foreach (var holder in Storage(type, instance))
            {
                yield return holder;
            }
        }
    }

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
