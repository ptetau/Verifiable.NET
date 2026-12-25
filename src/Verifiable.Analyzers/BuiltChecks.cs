using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// The one list of what a construction check reads of the parts of a type, one level down: <see cref="EntryGuardEmitter"/>
/// writes the run-time check from it and the prover asks the same of a proved caller. The type's own <c>[Invariant]</c>
/// members follow the parts in both. A string is not listed as not null: no proof assumes it (#268).
/// </summary>
internal static class BuiltChecks
{
    internal static IEnumerable<BuiltPart> Parts(ITypeSymbol holder, CageEntrySettings settings)
    {
        foreach (var part in CageEntryContract.Describe(holder, settings).Parts)
        {
            if (part is not { Kind: ValuePartKind.Field, Member: IFieldSymbol field } || field.Type.IsRefLikeType)
            {
                continue;
            }

            var check = Of(field, part.Type, part.Declared, part.AllowsNull, part.NonDefaultMember, settings);
            if (check is not null)
            {
                yield return check;
            }
        }
    }

    /// <summary>
    /// The same of the parts a library's check names (<paramref name="names"/>): its private fields are not imported, so
    /// each is read as the property or field of that name, and one that may be an <c>ImmutableArray</c> asks its own fact.
    /// </summary>
    internal static IEnumerable<BuiltPart> Named(INamedTypeSymbol holder, IEnumerable<string> names, CageEntrySettings settings)
    {
        foreach (var name in names)
        {
            ISymbol? member = null;
            for (var type = holder; type is not null && member is null; type = type.BaseType)
            {
                member = type.GetMembers(name).FirstOrDefault(m => m is IPropertySymbol or IFieldSymbol);
            }

            var (memberType, declared) = member switch
            {
                IPropertySymbol property => (property.Type, property.OriginalDefinition.Type),
                IFieldSymbol field => (field.Type, field.OriginalDefinition.Type),
                _ => (null, null),
            };
            if (member is not null && Of(member, memberType!, declared!, allowsNull: false, nonDefaultMember: true, settings) is { } check)
            {
                yield return check;
            }
        }
    }

    /// <summary>What is read of the stored <paramref name="member"/> of type <paramref name="stored"/>, or null when it has no fact.</summary>
    private static BuiltPart? Of(ISymbol member, ITypeSymbol stored, ITypeSymbol declared, bool allowsNull, bool nonDefaultMember, CageEntrySettings settings)
    {
        var type = stored is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : stored;
        var own = CageEntryContract.Describe(type, settings).Own;
        var check = new BuiltPart(
            member,
            stored,
            type,
            NotNull: !allowsNull && type is not ITypeParameterSymbol && type.TypeKind != TypeKind.Delegate &&
                CageEntryContract.IsNonNull(type, declared),
            DeclaredEnum: own.Contains(CageEntryFact.ClosedEnum),
            InitializedArray: VerifiableSymbolHelpers.IsImmutableArrayType(type) &&
                (nonDefaultMember || own.Contains(CageEntryFact.NonDefaultArray)),
            Rules: SmtTypeSystem.TryGetIsValidMethod(type, out _) || SmtTypeSystem.GetInvariantMembers(type).Count > 0);
        return check is { NotNull: false, DeclaredEnum: false, InitializedArray: false, Rules: false } ? null : check;
    }
}
