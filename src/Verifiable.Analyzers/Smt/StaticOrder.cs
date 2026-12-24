using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// The order in which a type's statics are set (#366). C# runs the static initializers of one part of a type as written,
/// the parts of a partial type in no stated order, and then the static constructor. Code that runs there and reads a
/// static before it is set reads <see langword="default"/>, a value nothing checked. So the calls an initialization makes
/// are followed, through other types and back; and while a later static is unset it may not hand code that is not
/// followed a value that could carry code of this compilation.
/// </summary>
internal static class StaticOrder
{
    /// <summary>The kinds of find: a read, a call that cannot be followed, and a value handed to code that is not.</summary>
    internal enum Kind
    {
        Read,
        Unfollowed,
        HandedOn,
    }

    /// <summary>What may see a static unset, where, how, and a static that is unset there.</summary>
    internal readonly record struct Found(string What, IOperation At, Kind How, string Unset);

    /// <summary>The first way the initialization of <paramref name="type"/> may see one of its statics unset, or null.</summary>
    internal static Found? ReadBeforeSet(INamedTypeSymbol type, Compilation compilation, CageEntrySettings settings, CancellationToken cancellationToken)
    {
        var unset = type.GetMembers()
            .Where(m => m.IsStatic && !m.IsImplicitlyDeclared && StorageAnalysis.StoredType(m) is { } stored && StorageAnalysis.DefaultMayBreakAFact(m, stored, settings))
            .ToImmutableHashSet(SymbolEqualityComparer.Default);
        if (unset.Count == 0)
        {
            return null;
        }

        var steps = StaticInitialization.Code(type)
            .Where(s => s.Code is EqualsValueClauseSyntax && compilation.ContainsSyntaxTree(s.Code.SyntaxTree))
            .OrderBy(s => s.Code.SpanStart)
            .ToList();
        var walk = new Walk(type, compilation, cancellationToken);
        // Only what an earlier initializer of the same part set is sure to be set.
        foreach (var part in steps.GroupBy(s => s.Code.FirstAncestorOrSelf<TypeDeclarationSyntax>()!))
        {
            walk.Forget();
            var pending = unset;
            foreach (var (member, code) in part)
            {
                if (walk.Read(code, pending, pending.Remove(member)) is { } read)
                {
                    return read;
                }

                pending = pending.Remove(member);
            }
        }

        return walk.ReadInConstructor(unset.Except(steps.Select(s => s.Member)));
    }

    /// <summary>
    /// One search of what an initialization of <paramref name="root"/> runs. What was searched without a find stays
    /// searched while the unset statics only become fewer, so shared code is walked once.
    /// </summary>
    private sealed class Walk(INamedTypeSymbol root, Compilation compilation, CancellationToken cancellationToken)
    {
        private readonly Queue<SyntaxNode> _queue = new();
        private readonly HashSet<SyntaxNode> _seen = [];
        private readonly HashSet<ISymbol> _initialized = [with(SymbolEqualityComparer.Default)];
        private readonly HashSet<IMethodSymbol> _written = [with(SymbolEqualityComparer.Default)];
        private ImmutableHashSet<ISymbol> _pending = ImmutableHashSet<ISymbol>.Empty;
        private ImmutableHashSet<ISymbol> _later = ImmutableHashSet<ISymbol>.Empty;
        private IMethodSymbol? _unlisted;

        internal void Forget()
        {
            _seen.Clear();
            _initialized.Clear();
            _written.Clear();
        }

        /// <summary>The statements of the static constructor run in order: each assignment of a static sets it for the rest.</summary>
        internal Found? ReadInConstructor(ImmutableHashSet<ISymbol> pending)
        {
            foreach (var syntax in root.StaticConstructors.SelectMany(c => c.DeclaringSyntaxReferences).Select(r => r.GetSyntax(cancellationToken)))
            {
                var operation = compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, cancellationToken) as IConstructorBodyOperation;
                foreach (var statement in Statements(operation?.BlockBody ?? operation?.ExpressionBody))
                {
                    var after = statement switch
                    {
                        IExpressionStatementOperation { Operation: ISimpleAssignmentOperation set } => pending.Except(Written(set.Target)),
                        IExpressionStatementOperation { Operation: IDeconstructionAssignmentOperation set } => pending.Except(Written(set.Target)),
                        _ => pending,
                    };
                    if (Read(statement.Syntax, pending, after) is { } read)
                    {
                        return read;
                    }

                    pending = after;
                }
            }

            return null;
        }

        private static IEnumerable<IOperation> Statements(IOperation? body) => body switch
        {
            null => [],
            IBlockOperation block => block.Operations.SelectMany(Statements),
            _ => [body],
        };

        private static IEnumerable<ISymbol> Written(IOperation target) => target switch
        {
            ITupleOperation tuple => tuple.Elements.SelectMany(Written),
            IMemberReferenceOperation member => [member.Member],
            _ => [],
        };

        /// <summary>The target of an assignment, alone or in a tuple: it is written, not read.</summary>
        private static bool IsWritten(IOperation op)
        {
            while (op.Parent is ITupleOperation tuple)
            {
                op = tuple;
            }

            return op.Parent is IAssignmentOperation assignment && assignment.Target == op &&
                assignment is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation;
        }

        /// <summary>
        /// What <paramref name="code"/> may see of <paramref name="pending"/>; <paramref name="later"/> are those it does
        /// not itself set, which a value handed on could be called back to read.
        /// </summary>
        internal Found? Read(SyntaxNode code, ImmutableHashSet<ISymbol> pending, ImmutableHashSet<ISymbol> later)
        {
            if (pending.Count == 0)
            {
                return null;
            }

            _pending = pending;
            _later = later;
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

                foreach (var op in operation.DescendantsAndSelf().Where(o => !ExecutedCalls.IsNamedOnly(o)))
                {
                    if (Visit(op) is { } found)
                    {
                        return found;
                    }

                    if (_unlisted is { } member)
                    {
                        return Find($"{member.ContainingType.Name}.{member.Name}", op, Kind.Unfollowed);
                    }
                }
            }

            return null;
        }

        private Found Find(string what, IOperation at, Kind how) =>
            new(what, at, how, (how == Kind.HandedOn ? _later : _pending).Select(m => m.Name).OrderBy(n => n, System.StringComparer.Ordinal).First());

        private bool IsStoredDelegate(SyntaxNode code) =>
            code is EqualsValueClauseSyntax &&
            compilation.GetSemanticModel(code.SyntaxTree).GetOperation(code, cancellationToken) is ISymbolInitializerOperation
            {
                Value: IDelegateCreationOperation { Target: IAnonymousFunctionOperation or IMethodReferenceOperation { Instance: null } },
            };

        /// <summary>
        /// Reads of an unset static, and what starts a type's initialization. The calls an operation runs are those of
        /// <see cref="ExecutedCalls.Of"/>.
        /// </summary>
        private Found? Visit(IOperation op)
        {
            if (op is IMemberReferenceOperation reference && Referenced(reference) is { } read)
            {
                return read;
            }

            if (IsChosenAtRunTime(op))
            {
                return Find(op.Syntax.ToString(), op, Kind.Unfollowed);
            }

            foreach (var call in ExecutedCalls.Of(op))
            {
                if (Run(call) is { } unfollowed)
                {
                    return unfollowed;
                }
            }

            return null;
        }

        private static bool IsChosenAtRunTime(IOperation op) => op switch
        {
            ITypeParameterObjectCreationOperation => true,
            IDynamicInvocationOperation or IDynamicObjectCreationOperation => true,
            IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation => true,
            _ => false,
        };

        private Found? Referenced(IMemberReferenceOperation reference)
        {
            var member = reference.Member.OriginalDefinition;
            member = (member as IFieldSymbol)?.AssociatedSymbol ?? member;
            if (member.IsStatic)
            {
                Initialize(member.ContainingType);
            }

            if (_pending.Contains(member) && !IsWritten(reference))
            {
                return Find($"{member.ContainingType.Name}.{member.Name}", reference, Kind.Read);
            }

            // Not a call of the shared list: a method a delegate is made of may run.
            if (reference is IMethodReferenceOperation { Method: var method })
            {
                Queue(method);
            }

            return null;
        }

        /// <summary>
        /// Follows one call. A call with no known target may run any code, so while a static is unset it counts as a find;
        /// a call of code that is not followed counts when a later static is unset and it is handed what could call back.
        /// </summary>
        private Found? Run(ExecutedCall call)
        {
            if (call.Method is not { MethodKind: not MethodKind.DelegateInvoke } method || MayBeAnother(call, method))
            {
                return Find(call.Shown, call.Site, Kind.Unfollowed);
            }

            Initialize(method.ContainingType);
            if (method.MethodKind == MethodKind.Constructor)
            {
                Construct(method.ContainingType.OriginalDefinition);
            }

            if (IsFollowed(method))
            {
                Queue(method);
                return null;
            }

            // `object`'s constructor, which every constructor calls, runs nothing on `this`.
            if (_later.Count == 0 || method is { MethodKind: MethodKind.Constructor, ContainingType.SpecialType: SpecialType.System_Object })
            {
                return null;
            }

            var handed = call.Site.ChildOperations.Where(c => c is not IObjectOrCollectionInitializerOperation)
                .Select(Unconverted).FirstOrDefault(v => v.Type is { } type && !CarriesNoCode(type));
            return handed is null ? null : Find(handed.Type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), handed, Kind.HandedOn);
        }

        /// <summary>The value an operand hands on, under the conversions that show what it is.</summary>
        private static IOperation Unconverted(IOperation operand)
        {
            var value = operand is IArgumentOperation argument ? argument.Value : operand;
            while (value is IConversionOperation { OperatorMethod: null } conversion)
            {
                value = conversion.Operand;
            }

            return value;
        }

        /// <summary>A primitive, a string, an enum, or a sealed .NET type over such types: it carries no code of this compilation.</summary>
        private static bool CarriesNoCode(ITypeSymbol type) => type switch
        {
            { TypeKind: TypeKind.Enum } or { SpecialType: >= SpecialType.System_Boolean and <= SpecialType.System_String } => true,
            { SpecialType: SpecialType.System_Enum } => true,
            { TypeKind: TypeKind.Delegate } => false,
            IArrayTypeSymbol array => CarriesNoCode(array.ElementType),
            INamedTypeSymbol { DeclaringSyntaxReferences.IsDefaultOrEmpty: true } named =>
                (named.IsSealed || named.IsValueType) && named.TypeArguments.All(CarriesNoCode),
            _ => false,
        };

        /// <summary>Whether a member other than the one named may run in its place.</summary>
        private static bool MayBeAnother(ExecutedCall call, IMethodSymbol method)
        {
            var receiver = call.Site switch
            {
                IInvocationOperation invocation => invocation.Instance,
                IMemberReferenceOperation reference => reference.Instance,
                _ => null,
            };
            var replaceable = IsFollowed(method) && (method.IsAbstract || method.IsVirtual || method.IsOverride);
            return !call.KnownExactly && replaceable &&
                receiver?.Type is not ({ IsSealed: true } or { IsValueType: true, TypeKind: not TypeKind.TypeParameter });
        }

        /// <summary>A member of a type of this compilation, written or compiler-written, is followed (<see cref="Queue"/>).</summary>
        private static bool IsFollowed(IMethodSymbol method) => !method.ContainingType.DeclaringSyntaxReferences.IsDefaultOrEmpty;

        /// <summary>A construction runs the type's instance initializers, and its base's.</summary>
        private void Construct(INamedTypeSymbol type)
        {
            for (var current = type; current is not null && !current.DeclaringSyntaxReferences.IsDefaultOrEmpty; current = current.BaseType?.OriginalDefinition)
            {
                Initialize(current);
                foreach (var initializer in current.GetMembers().Where(m => !m.IsStatic).SelectMany(m => Verifiable.Shared.CheckedCodeRules.Initializers(m, cancellationToken)))
                {
                    Enqueue(initializer);
                }

                foreach (var basis in BaseCalls(current))
                {
                    Enqueue(basis);
                }

                if (!SymbolEqualityComparer.Default.Equals(current, type))
                {
                    QueueUnwrittenConstructors(current);
                }
            }
        }

        /// <summary>A base constructor the derived one calls without writing it.</summary>
        private void QueueUnwrittenConstructors(INamedTypeSymbol basis)
        {
            foreach (var constructor in basis.InstanceConstructors.Where(c => c.Parameters.All(p => p.IsOptional || p.IsParams)))
            {
                Queue(constructor);
            }
        }

        /// <summary>The <c>: Base(...)</c> of a primary constructor.</summary>
        private IEnumerable<PrimaryConstructorBaseTypeSyntax> BaseCalls(INamedTypeSymbol type) =>
            type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)).OfType<TypeDeclarationSyntax>()
                .SelectMany(declaration => declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>() ?? []);

        private void Initialize(INamedTypeSymbol type)
        {
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, root) || !_initialized.Add(type.OriginalDefinition))
            {
                return;
            }

            foreach (var (_, code) in StaticInitialization.Code(type.OriginalDefinition))
            {
                Enqueue(code);
            }
        }

        /// <summary>Runs <paramref name="method"/>: its code, or for one the compiler wrote, what that code calls.</summary>
        private void Queue(IMethodSymbol? method)
        {
            var definition = method?.ReducedFrom ?? method?.OriginalDefinition;
            definition = definition?.PartialImplementationPart ?? definition;
            if (definition is not null && IsCompilerWritten(definition))
            {
                QueueCallees(definition);
                return;
            }

            foreach (var reference in definition?.DeclaringSyntaxReferences ?? [])
            {
                Enqueue(reference.GetSyntax(cancellationToken));
            }
        }

        private static bool IsCompilerWritten(IMethodSymbol method) =>
            method.IsImplicitlyDeclared && IsFollowed(method) &&
            method.MethodKind is not (MethodKind.StaticConstructor or MethodKind.PropertyGet or MethodKind.PropertySet);

        /// <summary>
        /// The callees of a member the compiler wrote (#250). One that cannot be named, or a library's on a value that may
        /// carry code of this compilation, cannot be followed.
        /// </summary>
        private void QueueCallees(IMethodSymbol method)
        {
            if (!_written.Add(method))
            {
                return;
            }

            if (!Verifiable.Shared.CheckedCodeRules.TryGetSynthesizedCallees(method, out var callees, out _))
            {
                _unlisted = method;
                return;
            }

            foreach (var callee in callees.Select(c => c.OriginalDefinition))
            {
                if (IsFollowed(callee))
                {
                    Initialize(callee.ContainingType);
                    Queue(callee);
                }
                else if (callee.ContainingType.SpecialType != SpecialType.System_Object && !CarriesNoCode(callee.ContainingType))
                {
                    _unlisted = callee;
                }
            }
        }

        /// <summary>Code of another compilation is not followed: it cannot name a static of this one.</summary>
        private void Enqueue(SyntaxNode code)
        {
            if (compilation.ContainsSyntaxTree(code.SyntaxTree))
            {
                _queue.Enqueue(code);
            }
        }
    }
}
