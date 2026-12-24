using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// The order in which a type's statics are set (#366). C# runs the static initializers of one part of a type in the order
/// they are written, the parts of a partial type in no stated order, and then the static constructor. Code that runs there
/// and reads a static before it is set reads <see langword="default"/>, a value nothing checked. So everything an
/// initialization can run is followed, through other types and back, and a read that cannot be ruled out counts.
/// </summary>
internal static class StaticOrder
{
    /// <summary>The first static of <paramref name="type"/>, or a call it cannot follow, that may be read unset, or null.</summary>
    internal static (ISymbol Member, IOperation At)? ReadBeforeSet(INamedTypeSymbol type, Compilation compilation, CageEntrySettings settings, CancellationToken cancellationToken)
    {
        var pending = type.GetMembers()
            .Where(m => m.IsStatic && StorageAnalysis.StoredType(m) is { } stored && StorageAnalysis.DefaultMayBreakAFact(m, stored, settings))
            .ToImmutableHashSet(SymbolEqualityComparer.Default);
        if (pending.Count == 0)
        {
            return null;
        }

        var steps = StaticInitialization.Code(type)
            .Where(s => s.Code is EqualsValueClauseSyntax && compilation.ContainsSyntaxTree(s.Code.SyntaxTree))
            .OrderBy(s => s.Code.SpanStart)
            .ToList();
        var walk = new Walk(type, compilation, cancellationToken);
        foreach (var (_, code) in steps)
        {
            // Only what an earlier initializer of the same part set is sure to be set.
            var part = code.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            var earlier = steps.Where(s => s.Code.SyntaxTree == code.SyntaxTree && s.Code.SpanStart < code.SpanStart &&
                part!.Equals(s.Code.FirstAncestorOrSelf<TypeDeclarationSyntax>())).Select(s => s.Member);
            if (walk.Read(code, pending.Except(earlier)) is { } read)
            {
                return read;
            }
        }

        return walk.ReadInConstructor(pending.Except(steps.Select(s => s.Member)));
    }

    /// <summary>One search of what an initialization of <paramref name="root"/> runs.</summary>
    private sealed class Walk(INamedTypeSymbol root, Compilation compilation, CancellationToken cancellationToken)
    {
        private readonly Queue<SyntaxNode> _queue = new();
        private readonly HashSet<SyntaxNode> _seen = [];
        private readonly HashSet<ISymbol> _types = [with(SymbolEqualityComparer.Default)];
        private ImmutableHashSet<ISymbol> _pending = ImmutableHashSet<ISymbol>.Empty;

        /// <summary>The statements of the static constructor run in order: each assignment of a static sets it for the rest.</summary>
        internal (ISymbol, IOperation)? ReadInConstructor(ImmutableHashSet<ISymbol> pending)
        {
            foreach (var syntax in root.StaticConstructors.SelectMany(c => c.DeclaringSyntaxReferences).Select(r => r.GetSyntax(cancellationToken)))
            {
                var operation = compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, cancellationToken) as IConstructorBodyOperation;
                var body = operation?.BlockBody ?? operation?.ExpressionBody;
                foreach (var statement in body?.Operations ?? [])
                {
                    if (Read(statement.Syntax, pending) is { } read)
                    {
                        return read;
                    }

                    if (statement is IExpressionStatementOperation { Operation: ISimpleAssignmentOperation { Target: IMemberReferenceOperation target } })
                    {
                        pending = pending.Remove(target.Member);
                    }
                }
            }

            return null;
        }

        internal (ISymbol, IOperation)? Read(SyntaxNode code, ImmutableHashSet<ISymbol> pending)
        {
            if (pending.Count == 0)
            {
                return null;
            }

            _pending = pending;
            _queue.Clear();
            _seen.Clear();
            _types.Clear();
            // A delegate that is only stored runs nothing here, and proved code cannot keep one to run later (VER006).
            if (!IsStoredDelegate(code))
            {
                _queue.Enqueue(code);
            }

            while (_queue.Count > 0)
            {
                var syntax = _queue.Dequeue();
                if (!_seen.Add(syntax) || compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, cancellationToken) is not { } operation)
                {
                    continue;
                }

                foreach (var op in operation.DescendantsAndSelf().Where(o => !IsInNameOf(o)))
                {
                    if (Visit(op) is { } read)
                    {
                        return (read, op);
                    }
                }
            }

            return null;
        }

        private bool IsStoredDelegate(SyntaxNode code) =>
            code is EqualsValueClauseSyntax &&
            compilation.GetSemanticModel(code.SyntaxTree).GetOperation(code, cancellationToken) is ISymbolInitializerOperation
            {
                Value: IDelegateCreationOperation { Target: IAnonymousFunctionOperation or IMethodReferenceOperation { Instance: null } },
            };

        private static bool IsInNameOf(IOperation op)
        {
            for (var current = op.Parent; current is not null; current = current.Parent)
            {
                if (current is INameOfOperation)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The unset static this operation reads, or the member it runs that cannot be followed; else what it runs is queued.</summary>
        private ISymbol? Visit(IOperation op)
        {
            Touch(op.Type);
            return op switch
            {
                IMemberReferenceOperation reference => Referenced(reference),
                IInvocationOperation call => Called(call.TargetMethod, call.Instance),
                IObjectCreationOperation creation => Made(creation),
                ITypeParameterObjectCreationOperation => root,
                IDynamicInvocationOperation or IDynamicObjectCreationOperation => root,
                IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation => root,
                IBinaryOperation binary => Run(binary.OperatorMethod),
                IUnaryOperation unary => Run(unary.OperatorMethod),
                IConversionOperation conversion => Run(conversion.OperatorMethod),
                ICompoundAssignmentOperation compound => Run(compound.OperatorMethod),
                IIncrementOrDecrementOperation increment => Run(increment.OperatorMethod),
                IWithOperation { Type: INamedTypeSymbol copied } => RunAll(copied.InstanceConstructors.Where(StorageAnalysis.IsCopyConstructor)),
                IForEachLoopOperation loop => RunNamed(loop.Collection, "GetEnumerator", "MoveNext", "Current"),
                IDeconstructionAssignmentOperation deconstruction => RunNamed(deconstruction.Value, "Deconstruct"),
                _ => null,
            };
        }

        private ISymbol? Referenced(IMemberReferenceOperation reference)
        {
            var member = reference.Member.OriginalDefinition;
            if (reference.Parent is ISimpleAssignmentOperation assignment && assignment.Target == reference)
            {
                return reference is IPropertyReferenceOperation { Property.SetMethod: { } setter } ? Called(setter, reference.Instance) : null;
            }

            if (_pending.Contains(member))
            {
                return member;
            }

            if (member.IsStatic)
            {
                Initialize(member.ContainingType);
            }

            return reference switch
            {
                IPropertyReferenceOperation { Property: var property } => Called(property.GetMethod, reference.Instance) ?? Run(property.SetMethod),
                IMethodReferenceOperation method => Called(method.Method, reference.Instance),
                _ => null,
            };
        }

        /// <summary>A call whose target is the member written, or, when another may run in its place, one that cannot be followed.</summary>
        private ISymbol? Called(IMethodSymbol? method, IOperation? instance)
        {
            if (method is null)
            {
                return null;
            }

            if (method.MethodKind == MethodKind.DelegateInvoke || IsOpen(method, instance?.Type))
            {
                return method;
            }

            if (method.IsStatic)
            {
                Initialize(method.ContainingType);
            }

            return Run(method);
        }

        private static bool IsOpen(IMethodSymbol method, ITypeSymbol? receiver) =>
            !method.DeclaringSyntaxReferences.IsDefaultOrEmpty && CanBeReplaced(method) && !IsExactly(receiver);

        private static bool CanBeReplaced(IMethodSymbol method) => method.IsAbstract || method.IsVirtual || method.IsOverride;

        private static bool IsExactly(ITypeSymbol? receiver) =>
            receiver is { IsSealed: true } or { IsValueType: true, TypeKind: not TypeKind.TypeParameter };

        private ISymbol? Made(IObjectCreationOperation creation)
        {
            if (creation.Constructor is not { } constructor || creation.Type is not INamedTypeSymbol type)
            {
                return null;
            }

            Construct(type.OriginalDefinition);
            return Run(constructor);
        }

        /// <summary>A construction runs the type's static initialization, its instance initializers, and its base's.</summary>
        private void Construct(INamedTypeSymbol type)
        {
            for (var current = type; current is not null && !current.DeclaringSyntaxReferences.IsDefaultOrEmpty; current = current.BaseType?.OriginalDefinition)
            {
                Initialize(current);
                foreach (var initializer in current.GetMembers().Where(m => !m.IsStatic).SelectMany(m => Verifiable.Shared.CheckedCodeRules.Initializers(m, cancellationToken)))
                {
                    Queue(initializer);
                }

                foreach (var declaration in current.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)).OfType<TypeDeclarationSyntax>())
                {
                    foreach (var basis in declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>() ?? [])
                    {
                        Queue(basis);
                    }
                }

                if (!SymbolEqualityComparer.Default.Equals(current, type))
                {
                    RunAll(current.InstanceConstructors.Where(c => c.Parameters.IsEmpty));
                }
            }
        }

        private void Initialize(INamedTypeSymbol type)
        {
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, root))
            {
                return;
            }

            foreach (var (_, code) in StaticInitialization.Code(type.OriginalDefinition))
            {
                Queue(code);
            }
        }

        /// <summary>
        /// A value of a type of this compilation may be handed to code that calls it back (a comparer, <c>ToString</c>), so
        /// its overrides and interface implementations count as run.
        /// </summary>
        private void Touch(ITypeSymbol? type)
        {
            if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } named ||
                named.DeclaringSyntaxReferences.IsDefaultOrEmpty || !_types.Add(named.OriginalDefinition))
            {
                return;
            }

            var definition = named.OriginalDefinition;
            var implemented = definition.AllInterfaces.SelectMany(i => i.GetMembers())
                .Select(definition.FindImplementationForInterfaceMember).OfType<IMethodSymbol>();
            RunAll(definition.GetMembers().OfType<IMethodSymbol>().Where(m => m.IsOverride).Concat(implemented));
        }

        private ISymbol? RunNamed(IOperation value, params string[] names)
        {
            var type = value is IConversionOperation conversion ? conversion.Operand.Type : value.Type;
            foreach (var member in (type?.GetMembers() ?? []).Where(m => System.Array.IndexOf(names, m.Name) >= 0))
            {
                Run(member as IMethodSymbol ?? (member as IPropertySymbol)?.GetMethod);
            }

            return null;
        }

        private ISymbol? RunAll(IEnumerable<IMethodSymbol> methods)
        {
            foreach (var method in methods)
            {
                Run(method);
            }

            return null;
        }

        private ISymbol? Run(IMethodSymbol? method)
        {
            var definition = method?.ReducedFrom ?? method?.OriginalDefinition;
            definition = definition?.PartialImplementationPart ?? definition;
            foreach (var reference in definition?.DeclaringSyntaxReferences ?? [])
            {
                Queue(reference.GetSyntax(cancellationToken));
            }

            return null;
        }

        /// <summary>Code of another compilation is not followed: it cannot name a static of this one.</summary>
        private void Queue(SyntaxNode code)
        {
            if (compilation.ContainsSyntaxTree(code.SyntaxTree))
            {
                _queue.Enqueue(code);
            }
        }
    }
}
