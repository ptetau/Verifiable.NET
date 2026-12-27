using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// What a guard does not ask again (#366). Every value of a class that passes <see cref="RuledShape"/> was built by a
/// constructor that ran the type's construction check, and never changed. So the guard drops the rules of such a class,
/// and of each stored part what <see cref="BuiltChecks"/> read of it, the list the check itself is written from. It drops
/// nothing else: it still walks into the parts. A struct drops nothing of its own, since no constructor runs for its
/// <see langword="default"/>; a type of another assembly drops nothing, since its private parts and the settings of its
/// check are not known here.
/// </summary>
internal static partial class EntryGuardEmitter
{
    /// <summary>What a construction check already read of the value at a place.</summary>
    [Flags]
    private enum BuiltRead
    {
        None = 0,
        NotNull = 1,
        Enum = 2,
        Array = 4,
        Invariants = 8,
        TypeRule = 16,
    }

    private sealed partial class GuardWriter
    {
        private readonly Dictionary<ITypeSymbol, bool> _fixed = [with(SymbolEqualityComparer.Default)];

        private readonly Dictionary<ITypeSymbol, Dictionary<IFieldSymbol, BuiltRead>?> _covered = [with(SymbolEqualityComparer.IncludeNullability)];

        private static bool WasRead(CageEntryFact fact, ITypeSymbol type, BuiltRead read) => fact switch
        {
            CageEntryFact.ClosedEnum => read.HasFlag(BuiltRead.Enum),
            CageEntryFact.NonDefaultArray => read.HasFlag(BuiltRead.Array),
            // A rule the guard may not run is still asked, so that the gap it makes is still reported.
            CageEntryFact.Invariant => read.HasFlag(BuiltRead.Invariants) && RuleProblem(type, fact) is null,
            // Judged where it was read (RulesRead): a generator does not see the mark it puts on an alias.
            CageEntryFact.TypeRule => read.HasFlag(BuiltRead.TypeRule),
            _ => false,
        };

        /// <summary>
        /// What was read of <paramref name="part"/>: of a <c>Nullable</c>'s payload, what was read of the <c>Nullable</c>; of
        /// a stored part of a covered class, what its construction check reads.
        /// </summary>
        private static BuiltRead ReadOfPart(ValuePart part, BuiltRead holder, Dictionary<IFieldSymbol, BuiltRead>? covered)
        {
            if (part.Kind == ValuePartKind.Payload)
            {
                return holder & ~BuiltRead.NotNull;
            }

            return part is { Kind: ValuePartKind.Field, Member: IFieldSymbol field } && covered is not null &&
                covered.TryGetValue(field.OriginalDefinition, out var read)
                    ? read
                    : BuiltRead.None;
        }

        /// <summary>What the construction check of <paramref name="type"/> read of each part, or null when a guard may not stop there.</summary>
        private Dictionary<IFieldSymbol, BuiltRead>? Covered(ITypeSymbol type)
        {
            if (!_covered.TryGetValue(type, out var found))
            {
                found = IsCovered(type) ? ReadByTheCheck(((INamedTypeSymbol)type).OriginalDefinition) : null;
                _covered.Add(type, found);
            }

            return found;
        }

        private bool IsCovered(ITypeSymbol type) =>
            type is INamedTypeSymbol { TypeKind: TypeKind.Class } named && CanHaveACheckHere(named) &&
            RuledShape.Of(compilation, named, CancellationToken.None).Passes;

        private bool CanHaveACheckHere(INamedTypeSymbol type) =>
            IsOfThisAssembly(type) && !SmtTypeSystem.TryGetConstrainedUnderlying(type, out _) && HolderProblem(type) is null &&
            // A member of that name may take the check's place.
            type.GetMembers(BuiltName).All(m => m.Locations.All(l => VerifiableSymbolHelpers.IsEntryGuardOutput(l.SourceTree)));

        private bool RulesAreDropped(ITypeSymbol type) => Covered(type) is not null && CannotBeWritten(type);

        /// <summary>
        /// Whether nothing a value of <paramref name="type"/> can reach can be written after its construction. Only then may
        /// its rules be dropped: a caller that gets hold of an unfinished part can write what is left open, and a rule may
        /// read it without naming it.
        /// </summary>
        private bool CannotBeWritten(ITypeSymbol type)
        {
            if (!_fixed.TryGetValue(type, out var found))
            {
                found = IsFixed(type, [with(SymbolEqualityComparer.Default)]);
                _fixed.Add(type, found);
            }

            return found;
        }

        private bool IsFixed(ITypeSymbol type, HashSet<ITypeSymbol> visited)
        {
            // `Nullable<T>` is not declared `readonly`, and holds no more than its value.
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            if (IsScalar(type))
            {
                return true;
            }

            if (type is not INamedTypeSymbol named)
            {
                return false;
            }

            if (RuledShape.IsPastTheWalk(named, visited))
            {
                return false;
            }

            if (!visited.Add(named))
            {
                return true;
            }

            if (SmtTypeSystem.TryGetConstrainedUnderlying(named, out var underlying))
            {
                return IsFixed(underlying!, visited) && AreFixed(StorageAnalysis.InstanceFields(named)
                    .Where(f => !RuledShape.IsAliasValue(f.AssociatedSymbol ?? f)), visited);
            }

            return ConstructionSets.IsTrusted(named, compilation) ? IsFixedOfAnotherMaker(named, visited) : IsFixedOfThisAssembly(named, visited);
        }

        private static bool IsScalar(ITypeSymbol type) =>
            type.TypeKind == TypeKind.Enum ||
            type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_String or SpecialType.System_DateTime;

        /// <summary>A type of .NET or of the contracts library: one that cannot change, with arguments that cannot be written.</summary>
        private bool IsFixedOfAnotherMaker(INamedTypeSymbol type, HashSet<ITypeSymbol> visited) =>
            (RuledShape.IsUnchangeableContractsType(type) || RuledShape.IsUnchangeableFrameworkType(type)) &&
            type.TypeArguments.All(a => IsFixed(a, visited));

        private bool IsFixedOfThisAssembly(INamedTypeSymbol type, HashSet<ITypeSymbol> visited) =>
            IsAllThereIs(type) && AreFixed(StorageAnalysis.InstanceFields(type), visited);

        private bool AreFixed(IEnumerable<IFieldSymbol> fields, HashSet<ITypeSymbol> visited) =>
            fields.All(f => IsSetByConstructorsOnly(f.ContainingType, f) && IsFixed(f.Type, visited));

        /// <summary>Whether every field of a value of <paramref name="type"/> is seen here: none is of a derived type or another assembly.</summary>
        private bool IsAllThereIs(INamedTypeSymbol type) => IsOfThisAssembly(type) && IsNeverDerived(type) && HasNoForeignBase(type);

        private static bool IsNeverDerived(INamedTypeSymbol type) =>
            type.TypeKind == TypeKind.Struct || type is { TypeKind: TypeKind.Class, IsSealed: true };

        private bool HasNoForeignBase(INamedTypeSymbol type) =>
            type.BaseType is not { SpecialType: SpecialType.None } parent || IsOfThisAssembly(parent);

        private bool IsOfThisAssembly(ITypeSymbol type) =>
            SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);

        private Dictionary<IFieldSymbol, BuiltRead> ReadByTheCheck(INamedTypeSymbol type)
        {
            var read = new Dictionary<IFieldSymbol, BuiltRead>(SymbolEqualityComparer.Default);
            foreach (var part in BuiltChecks.Parts(type, SettingsOfType(type, settingsOf)))
            {
                var field = (IFieldSymbol)part.Member;
                if (FieldRead(type, field) is null || !IsSetByConstructorsOnly(type, field))
                {
                    continue;
                }

                // Whether an enum is closed is one setting for the whole build, so the check asked it wherever a guard does.
                var flags = BuiltRead.Enum | (part.NotNull ? BuiltRead.NotNull : BuiltRead.None) |
                    (part.InitializedArray ? BuiltRead.Array : BuiltRead.None) |
                    RulesRead(part);
                read.Add(field, flags);
            }

            return read;
        }

        private bool RulesStillHold(INamedTypeSymbol part) =>
            IsOfThisAssembly(part) && RuledShape.RulesStillHold(compilation, part, CancellationToken.None) && CannotBeWritten(part);

        /// <summary>
        /// The rules the check ran of <paramref name="part"/> that still hold of it: of an alias its <c>IsValid</c> and
        /// never an <c>[Invariant]</c> member of it, of any other type its <c>[Invariant]</c> members.
        /// </summary>
        private BuiltRead RulesRead(BuiltPart part)
        {
            if (!part.Rules || part.Type is not INamedTypeSymbol named || !RulesStillHold(named))
            {
                return BuiltRead.None;
            }

            return SmtTypeSystem.TryGetIsValidMethod(named, out _) ? BuiltRead.TypeRule : BuiltRead.Invariants;
        }

        /// <summary>
        /// Whether nothing but a constructor can have written <paramref name="field"/>: a `with` or an initializer changes a
        /// member after the check, also one no rule reads, so what such a member holds is asked whole.
        /// </summary>
        private static bool IsSetByConstructorsOnly(INamedTypeSymbol type, IFieldSymbol field)
        {
            if (field.AssociatedSymbol is IPropertySymbol property)
            {
                return property is { SetMethod: null, GetMethod: { } getter } && IsCompilerGetter(getter);
            }

            // An `init` accessor with a body may write a `readonly` field.
            return field.IsReadOnly && !type.GetMembers().OfType<IPropertySymbol>().Any(HasAnInitBody);
        }

        private static bool HasAnInitBody(IPropertySymbol property) =>
            property.SetMethod is { IsInitOnly: true } init &&
            init.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null });
    }
}
