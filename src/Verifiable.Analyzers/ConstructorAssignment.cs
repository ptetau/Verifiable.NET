using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// Definite assignment of a member by a constructor (#428): whether every path of its control-flow graph to the normal exit
/// assigns the member itself, of <see langword="this"/> for an instance member. Whatever the walk does not know does not
/// assign. The compiler's own constructor, a primary constructor and a constructor with no body assign nothing.
/// </summary>
internal static class ConstructorAssignment
{
    internal static bool Assigns(IMethodSymbol constructor, ISymbol member, Compilation compilation, CancellationToken cancellationToken) =>
        Assigns(constructor, member, compilation, [with(SymbolEqualityComparer.Default)], cancellationToken);

    private static bool Assigns(IMethodSymbol constructor, ISymbol member, Compilation compilation, HashSet<IMethodSymbol> delegating,
        CancellationToken cancellationToken)
    {
        if (!delegating.Add(constructor) || Body(constructor, compilation, cancellationToken) is not { } body)
        {
            return false;
        }

        var graph = ControlFlowGraph.Create(body, cancellationToken);
        var walk = new Walk(graph, member, constructor.ContainingType,
            other => Assigns(other, member, compilation, delegating, cancellationToken));
        return !walk.LeavesUnassigned(0, graph.Blocks.Length - 1) ||
               ImplicitBase(constructor, cancellationToken) is { } basis && Assigns(basis, member, compilation, delegating, cancellationToken);
    }

    /// <summary>The base constructor a constructor runs without naming it, which its operation does not show, or null.</summary>
    private static IMethodSymbol? ImplicitBase(IMethodSymbol constructor, CancellationToken cancellationToken) =>
        constructor.IsStatic || Declaration(constructor, cancellationToken) is not { Initializer: null }
            ? null
            : constructor.ContainingType.BaseType?.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty);

    /// <summary>The declaration with the body: of a partial constructor, its implementation part.</summary>
    private static ConstructorDeclarationSyntax? Declaration(IMethodSymbol constructor, CancellationToken cancellationToken) =>
        (constructor.PartialImplementationPart ?? constructor).DeclaringSyntaxReferences
        .Select(r => r.GetSyntax(cancellationToken)).OfType<ConstructorDeclarationSyntax>().FirstOrDefault();

    private static IConstructorBodyOperation? Body(IMethodSymbol constructor, Compilation compilation, CancellationToken cancellationToken)
    {
        var declaration = Declaration(constructor, cancellationToken);
        return declaration is null || !compilation.ContainsSyntaxTree(declaration.SyntaxTree)
            ? null
            : compilation.GetSemanticModel(declaration.SyntaxTree).GetOperation(declaration, cancellationToken) as IConstructorBodyOperation;
    }

    private sealed class Walk
    {
        private readonly ControlFlowGraph _graph;
        private readonly ISymbol _member;
        private readonly INamedTypeSymbol _type;
        private readonly Func<IMethodSymbol, bool> _delegated;
        private readonly Dictionary<CaptureId, IOperation?> _captures = [];

        public Walk(ControlFlowGraph graph, ISymbol member, INamedTypeSymbol type, Func<IMethodSymbol, bool> delegated)
        {
            _graph = graph;
            _member = member;
            _type = type;
            _delegated = delegated;
            foreach (var capture in graph.Blocks.SelectMany(Operations).SelectMany(o => o.DescendantsAndSelf()).OfType<IFlowCaptureOperation>())
            {
                // Captured more than once: which value a reference stands for is not known.
                _captures[capture.Id] = _captures.ContainsKey(capture.Id) ? null : capture.Value;
            }
        }

        private static IEnumerable<IOperation> Operations(BasicBlock block) =>
            block.BranchValue is { } value ? block.Operations.Add(value) : block.Operations;

        /// <summary>Whether a path from block <paramref name="first"/> leaves the blocks up to <paramref name="last"/> with the member unassigned.</summary>
        public bool LeavesUnassigned(int first, int last)
        {
            HashSet<int> seen = [];
            var pending = new Stack<int>([first]);
            while (pending.Count > 0)
            {
                var ordinal = pending.Pop();
                if (ordinal < first || ordinal > last || !seen.Add(ordinal))
                {
                    continue;
                }

                var block = _graph.Blocks[ordinal];
                if (block.Kind == BasicBlockKind.Exit || Step(block, first, last, pending))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Follows a block met with the member unassigned: true when a way out of the blocks is found.</summary>
        private bool Step(BasicBlock block, int first, int last, Stack<int> pending)
        {
            // A throw may come before the block assigns, so its handlers start unassigned.
            foreach (var handler in Handlers(block))
            {
                pending.Push(handler);
            }

            if (Operations(block).Any(o => o.DescendantsAndSelf().Any(Writes)))
            {
                return false;
            }

            return Leaves(block, block.ConditionalSuccessor, first, last, pending) ||
                   Leaves(block, block.FallThroughSuccessor, first, last, pending);
        }

        private bool Leaves(BasicBlock from, ControlFlowBranch? branch, int first, int last, Stack<int> pending)
        {
            if (branch is null || branch.FinallyRegions.Any(r => !LeavesUnassigned(r.FirstBlockOrdinal, r.LastBlockOrdinal)))
            {
                return false;
            }

            if (branch.Destination is not { } destination)
            {
                // The end of a finally block goes on where it came from; a filter or a throw does not.
                return branch.Semantics == ControlFlowBranchSemantics.StructuredExceptionHandling &&
                       from.EnclosingRegion.Kind != ControlFlowRegionKind.Filter;
            }

            pending.Push(destination.Ordinal);
            return destination.Ordinal < first || destination.Ordinal > last;
        }

        private static IEnumerable<int> Handlers(BasicBlock block)
        {
            for (var region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
            {
                if (region is { Kind: ControlFlowRegionKind.Try, EnclosingRegion: { Kind: ControlFlowRegionKind.TryAndCatch } around })
                {
                    foreach (var handler in around.NestedRegions.Where(r => r.Kind != ControlFlowRegionKind.Try))
                    {
                        yield return handler.FirstBlockOrdinal;
                    }
                }
            }
        }

        private bool Writes(IOperation operation) => operation switch
        {
            // A `with` initializer writes the copy, though the copied value was `this`.
            ISimpleAssignmentOperation { IsRef: false, Syntax.Parent: not InitializerExpressionSyntax } assignment =>
                IsTheMember(assignment.Target) || ReplacesThis(assignment),
            IDeconstructionAssignmentOperation deconstruction => Deconstructs(deconstruction.Target),
            IArgumentOperation { Parameter.RefKind: RefKind.Out } argument => IsTheMember(argument.Value),
            IInvocationOperation { TargetMethod: { MethodKind: MethodKind.Constructor } other } =>
                IsSelfOrBase(other.ContainingType) && _delegated(other),
            _ => false,
        };

        private bool IsSelfOrBase(INamedTypeSymbol other)
        {
            for (var type = _type; type is not null; type = type.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(other, type))
                {
                    return true;
                }
            }

            return false;
        }

        private bool Deconstructs(IOperation target) => target is ITupleOperation tuple
            ? tuple.Elements.Any(Deconstructs)
            : IsTheMember(target);

        private IOperation Captured(IOperation operation)
        {
            while (operation is IFlowCaptureReferenceOperation reference && _captures.TryGetValue(reference.Id, out var value) && value is not null)
            {
                operation = value;
            }

            return operation;
        }

        private bool IsTheMember(IOperation target) => Captured(target) switch
        {
            IFieldReferenceOperation field => IsSame(field.Field) && IsOfThis(field.Instance),
            IPropertyReferenceOperation property => IsSame(property.Property) && IsOfThis(property.Instance) && !Drops(property.Property),
            _ => false,
        };

        /// <summary>A static of another instantiation of a generic type is other storage.</summary>
        private bool IsSame(ISymbol symbol) =>
            SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, _member.OriginalDefinition) &&
            (!_member.IsStatic || SymbolEqualityComparer.Default.Equals(symbol.ContainingType, _member.ContainingType));

        /// <summary>Whether a property's hand-written setter never writes its <c>field</c>, so what it is given is not stored.</summary>
        private static bool Drops(IPropertySymbol property) =>
            property.SetMethod?.DeclaringSyntaxReferences.Any(r =>
                r.GetSyntax() is AccessorDeclarationSyntax accessor && (accessor.Body is not null || accessor.ExpressionBody is not null) &&
                !accessor.DescendantTokens().Any(t => string.Equals(t.ValueText, "field", StringComparison.Ordinal))) == true;

        private bool IsOfThis(IOperation? instance) => _member.IsStatic
            ? instance is null
            : instance is not null && Captured(instance) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };

        /// <summary><c>this = other</c> in a struct sets every member, unless the value is a default.</summary>
        private bool ReplacesThis(ISimpleAssignmentOperation assignment) =>
            !_member.IsStatic && Captured(assignment.Target) is IInstanceReferenceOperation &&
            Captured(assignment.Value) is not (IDefaultValueOperation or IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true });
    }
}
