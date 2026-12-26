using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// What the rule of a type reads: its <c>[Invariant]</c> members, followed into what they call, to any depth. Code that
/// cannot be read here, or is chosen only at run time, is a reason: what it reads is not known.
/// </summary>
internal static partial class RuledShape
{
    /// <summary>What was found of the rule of one type.</summary>
    private sealed class RuleReads(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        public Compilation Compilation { get; } = compilation;

        public INamedTypeSymbol Type { get; } = type;

        public CancellationToken Cancel { get; } = cancellationToken;

        public Stack<IMethodSymbol> Pending { get; } = new();

        public HashSet<ISymbol> Members { get; } = [with(SymbolEqualityComparer.Default)];

        public HashSet<ISymbol> MutableStatics { get; } = [with(SymbolEqualityComparer.Default)];

        /// <summary>The calls whose code is not followed, and the collections asked through their comparer.</summary>
        public List<ShapeReason> Unknown { get; } = [];

        /// <summary>Whether the value itself is handed to code that is not followed, which may read all of it.</summary>
        public bool All { get; set; }

        /// <summary>Every instance member the rule reads, of its own type and of any part, at any depth.</summary>
        public HashSet<ISymbol> AtAnyDepth { get; } = [with(SymbolEqualityComparer.Default)];

        /// <summary>Whether the rule calls a member the compiler wrote, such as a record's <c>==</c>, which reads every member.</summary>
        public bool Whole { get; set; }

        /// <summary>Whether the rule may read <paramref name="member"/>: it names it, or takes the whole value.</summary>
        public bool Reads(ISymbol member) => All || Names(member);

        /// <summary>Whether the rule is seen to read <paramref name="member"/>. Only that can refuse the type.</summary>
        public bool Names(ISymbol member) => Members.Contains(member.OriginalDefinition);
    }

    private static void AddReadReasons(RuleReads reads, List<ShapeReason> reasons)
    {
        foreach (var used in reads.MutableStatics)
        {
            reasons.Add(new ShapeReason(ShapeReasonKind.MutableStatic,
                $"the rule reads the static `{used.Name}`, which can change after the check: make it `static readonly` or a `const`",
                Refuses: false));
        }

        reasons.AddRange(reads.Unknown);
    }

    /// <summary>
    /// Whether a rule of <paramref name="type"/>, of this compilation, that held of a value still holds of it while its
    /// content cannot change: what the rules answer follows from the value alone, and the <c>IsValid</c> of an alias is
    /// proved, judged the same in a generator's view (<c>StandsForTheCheck</c>). And nothing it reads can be set but by a
    /// constructor: a member with a setter can be written by a caller that gets hold of an unfinished part.
    /// </summary>
    internal static bool RulesStillHold(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var definition = type.OriginalDefinition;
        var isValid = StorageAnalysis.TryGetConstrainedUnderlying(definition, out var underlying, out _)
            ? IsValidOf(definition, underlying!).OfType<IMethodSymbol>().ToList()
            : [];
        var context = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);
        if (!isValid.TrueForAll(rule => StandsForTheCheck(rule, definition, context)))
        {
            return false;
        }

        var reads = Read(compilation, definition, cancellationToken, isValid);
        var reasons = new List<ShapeReason>();
        AddReadReasons(reads, reasons);
        return reasons.Count == 0 && !reads.All && !reads.Whole && reads.AtAnyDepth.All(m => IsSetOnce(compilation, m));
    }

    private static bool IsSetOnce(Compilation compilation, ISymbol member) =>
        ConstructionSets.IsTrusted(member.ContainingType, compilation) ||
        // The generated `Value` of an alias, which a generator's view does not have.
        IsAlias(member.ContainingType) && IsAliasValue(member) || member switch
        {
            IPropertySymbol property => property.SetMethod is null,
            IFieldSymbol field => field.IsReadOnly && !field.ContainingType.GetMembers().OfType<IPropertySymbol>().Any(HasAnInitBody),
            _ => true,
        };

    /// <summary>An init-only setter with a body may write a field that only constructors otherwise write.</summary>
    internal static bool HasAnInitBody(IPropertySymbol property) =>
        property.SetMethod is { IsInitOnly: true } init &&
        init.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null });

    private static RuleReads Read(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken,
        IEnumerable<IMethodSymbol>? alsoRun = null)
    {
        var reads = new RuleReads(compilation, type, cancellationToken);
        foreach (var rule in StorageAnalysis.GetInvariantMembers(type))
        {
            Call(reads, rule as IMethodSymbol ?? (rule as IPropertySymbol)?.GetMethod);
        }

        foreach (var method in alsoRun ?? [])
        {
            Call(reads, method);
        }

        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        while (reads.Pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = reads.Pending.Pop();
            if (visited.Add(current))
            {
                foreach (var operation in StorageAnalysis.Bodies(compilation, current, cancellationToken).SelectMany(Run))
                {
                    ReadBy(reads, operation);
                }
            }
        }

        return reads;
    }

    /// <summary>The operation and what is in it, but for a <see langword="nameof"/>, whose argument is never read.</summary>
    private static IEnumerable<IOperation> Run(IOperation operation) => operation is INameOfOperation
        ? []
        : new[] { operation }.Concat(operation.ChildOperations.SelectMany(Run));

    /// <summary>Follows a call into source, or records that what it runs is not known.</summary>
    private static void Call(RuleReads reads, IMethodSymbol? method)
    {
        if (method is null)
        {
            return;
        }

        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        if (ConstructionSets.IsTrusted(definition, reads.Compilation))
        {
            return;
        }

        if (!IsChosenAtRunTime(definition) && CanFollow(reads, definition))
        {
            return;
        }

        reads.Unknown.Add(new ShapeReason(ShapeReasonKind.UnfollowedCall,
            $"the rule calls `{definition.ContainingType?.Name}.{definition.Name}`, whose code cannot be read here (no body, " +
            "another assembly, or chosen at run time), so what it reads is not known: call code of this assembly, not through an interface",
            Refuses: false));
    }

    private static bool CanFollow(RuleReads reads, IMethodSymbol definition)
    {
        if (!SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, reads.Compilation.Assembly))
        {
            // Recorded by that build as a member the compiler or a generator wrote, so it runs no code of the project.
            return CheckedCodeRules.IsRecordedCompilerWritten(definition) || CheckedCodeRules.IsRecordedGenerated(definition);
        }

        if (StorageAnalysis.Bodies(reads.Compilation, definition, reads.Cancel).Any())
        {
            reads.Pending.Push(definition);
            return true;
        }

        reads.Whole |= definition is { IsImplicitlyDeclared: true, MethodKind: MethodKind.Ordinary or MethodKind.UserDefinedOperator };
        return definition.IsImplicitlyDeclared || CheckedCodeRules.IsTrivialCompilerWritten(definition) || OnlyStoresItsValues(definition);
    }

    /// <summary>
    /// The primary constructor of a record that has no base record and initializes no member: it stores what it is given.
    /// </summary>
    private static bool OnlyStoresItsValues(IMethodSymbol constructor) =>
        constructor.MethodKind == MethodKind.Constructor &&
        constructor.ContainingType is { IsRecord: true, BaseType.SpecialType: SpecialType.System_Object or SpecialType.System_ValueType } record &&
        constructor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax) &&
        !record.DeclaringSyntaxReferences.SelectMany(r => ((TypeDeclarationSyntax)r.GetSyntax()).Members).Any(HasInitializer);

    private static bool HasInitializer(MemberDeclarationSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Initializer is not null,
        BaseFieldDeclarationSyntax field => field.Declaration.Variables.Any(v => v.Initializer is not null),
        _ => false,
    };

    private static bool IsChosenAtRunTime(IMethodSymbol method) =>
        method.IsAbstract ||
        (method.IsVirtual || method.IsOverride) && method.ContainingType is { IsSealed: false, IsValueType: false };

    private static void ReadBy(RuleReads reads, IOperation operation)
    {
        switch (operation)
        {
            case IFieldReferenceOperation or IPropertyReferenceOperation:
                ReadReference(reads, operation);
                break;
            case IEventReferenceOperation raised:
                ReadMember(reads, raised.Event, mutableStatic: false);
                break;
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } self:
                reads.All |= IsOfType(reads.Type, self.Type) && !ReadsOneMember(reads, self);
                break;
            case IInvocationOperation call:
                ReadLookup(reads, call);
                Call(reads, call.TargetMethod);
                break;
            default:
                ReadHiddenCall(reads, operation);
                break;
        }
    }

    /// <summary>The calls an operation makes that are not written as calls.</summary>
    private static void ReadHiddenCall(RuleReads reads, IOperation operation)
    {
        switch (operation)
        {
            case IMethodReferenceOperation method:
                Call(reads, method.Method);
                break;
            case IObjectCreationOperation { Constructor.IsImplicitlyDeclared: false } creation:
                Call(reads, creation.Constructor);
                break;
            case IBinaryOperation binary:
                Call(reads, binary.OperatorMethod);
                break;
            case IUnaryOperation unary:
                Call(reads, unary.OperatorMethod);
                break;
            case IConversionOperation conversion:
                Call(reads, conversion.OperatorMethod);
                break;
            case IInterpolationOperation { Expression.Type: INamedTypeSymbol formatted }:
                Call(reads, formatted.GetMembers(nameof(ToString)).OfType<IMethodSymbol>().FirstOrDefault(m => m.Parameters.IsEmpty && !m.IsImplicitlyDeclared));
                break;
            default:
                ReadPattern(reads, operation);
                break;
        }
    }

    private static readonly HashSet<OperationKind> NotFollowed =
        [OperationKind.Using, OperationKind.UsingDeclaration, OperationKind.Await, OperationKind.DynamicInvocation, OperationKind.DynamicMemberReference];

    /// <summary>The collections that find an item through a comparer they were built with.</summary>
    private static readonly HashSet<string> Keyed = [with(StringComparer.Ordinal),
        "ImmutableHashSet", "ImmutableDictionary", "ImmutableSortedSet", "ImmutableSortedDictionary", "FrozenSet", "FrozenDictionary"];

    /// <summary>The calls a loop over a collection and a deconstruction make without naming them; and what is not followed at all.</summary>
    private static void ReadPattern(RuleReads reads, IOperation operation)
    {
        var model = reads.Compilation.GetSemanticModel(operation.Syntax.SyntaxTree);
        switch (operation)
        {
            case IForEachLoopOperation when operation.Syntax is CommonForEachStatementSyntax loop:
                var each = model.GetForEachStatementInfo(loop);
                Call(reads, each.GetEnumeratorMethod);
                Call(reads, each.MoveNextMethod);
                Call(reads, each.CurrentProperty?.GetMethod);
                break;
            case IDeconstructionAssignmentOperation when operation.Syntax is AssignmentExpressionSyntax assignment:
                Call(reads, model.GetDeconstructionInfo(assignment).Method);
                break;
            case IRecursivePatternOperation pattern:
                Call(reads, pattern.DeconstructSymbol as IMethodSymbol);
                break;
            case var other when NotFollowed.Contains(other.Kind):
                reads.Unknown.Add(new ShapeReason(ShapeReasonKind.UnfollowedCode,
                    "the rule runs code that is not followed (`using`, `await` or `dynamic`): write it without", Refuses: false));
                break;
        }
    }

    private static void ReadReference(RuleReads reads, IOperation operation)
    {
        if (operation is IFieldReferenceOperation { Field: var field })
        {
            var changes = field.IsStatic && !field.IsConst && (!field.IsReadOnly || ChangesInside(reads, field, field.Type));
            ReadMember(reads, field.AssociatedSymbol ?? field, changes);
            return;
        }

        var reference = (IPropertyReferenceOperation)operation;
        var property = reference.Property;
        ReadMember(reads, property, property.IsStatic && (property.SetMethod is not null || ChangesInside(reads, property, property.Type)));
        if (property.IsIndexer && IsKeyed(reference.Instance))
        {
            AddLookup(reads, reference.Instance!);
        }

        // An assignment's target runs the setter, and reads nothing.
        if (operation.Parent is not ISimpleAssignmentOperation assignment || assignment.Target != operation)
        {
            Call(reads, property.GetMethod);
        }
    }

    /// <summary>A static that stays the same object, but holds content that can change.</summary>
    private static bool ChangesInside(RuleReads reads, ISymbol member, ITypeSymbol held) =>
        !ConstructionSets.IsTrusted(member, reads.Compilation) && !NeverChanges(reads.Compilation, held);

    private static void ReadMember(RuleReads reads, ISymbol member, bool mutableStatic)
    {
        if (mutableStatic)
        {
            reads.MutableStatics.Add(member.OriginalDefinition);
        }
        else if (!member.IsStatic)
        {
            reads.AtAnyDepth.Add(member.OriginalDefinition);
            if (IsOfType(reads.Type, member.ContainingType))
            {
                reads.Members.Add(member.OriginalDefinition);
            }
        }
    }

    /// <summary>
    /// A lookup in a stored hashed or sorted collection asks the comparer it was built with, which the type does not show and
    /// which may answer differently later. Its count and its items do not.
    /// </summary>
    private static void ReadLookup(RuleReads reads, IInvocationOperation call)
    {
        var asked = IsKeyed(call.Instance)
            ? call.Instance
            : call.Arguments.Select(a => a.Value).FirstOrDefault(v => call.TargetMethod.Name == "Contains" && IsKeyed(v));
        if (asked is not null)
        {
            AddLookup(reads, asked);
        }
    }

    private static void AddLookup(RuleReads reads, IOperation asked) =>
        reads.Unknown.Add(new ShapeReason(ShapeReasonKind.ComparerLookup,
            $"the rule looks up in `{asked.Syntax}`, through the comparer it was built with, which may answer differently later: " +
            "search its items instead (`Any(item => item == key)`)", Refuses: false));

    private static bool IsKeyed(IOperation? value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        return value is IMemberReferenceOperation { Type: INamedTypeSymbol type } && Keyed.Contains(type.OriginalDefinition.Name);
    }

    private static bool IsOfType(INamedTypeSymbol type, ITypeSymbol? declared)
    {
        for (var cur = type; cur is { SpecialType: not SpecialType.System_Object }; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declared?.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <see langword="this"/> is used only to reach one member whose reading is followed.</summary>
    private static bool ReadsOneMember(RuleReads reads, IInstanceReferenceOperation self) => self.Parent switch
    {
        IFieldReferenceOperation field => field.Instance == self,
        IPropertyReferenceOperation property => property.Instance == self,
        // A method the compiler wrote (a record's `Equals`, `ToString`) has no body to follow, and reads every member.
        IInvocationOperation call => call.Instance == self &&
            StorageAnalysis.Bodies(reads.Compilation, call.TargetMethod.OriginalDefinition, reads.Cancel).Any(),
        _ => false,
    };
}
