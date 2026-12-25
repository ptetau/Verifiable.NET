using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// What a construction check reads of one stored part (#366): the facts it has at run time, and, the same, the goals
/// the prover asks where <c>new</c> calls the constructor. <see cref="Type"/> is the part's type, without
/// <c>Nullable</c>.
/// </summary>
internal sealed record BuiltPart(IFieldSymbol Field, ITypeSymbol Type, bool NotNull, bool DeclaredEnum, bool InitializedArray, bool Rules)
{
    /// <summary>Whether the part may hold no value, so that its other facts hold only where it has one.</summary>
    public bool Optional => !NotNull && (Type.IsReferenceType || !SymbolEqualityComparer.Default.Equals(Type, Field.Type));
}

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

            var type = part.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : part.Type;
            var own = CageEntryContract.Describe(type, settings).Own;
            var check = new BuiltPart(
                field,
                type,
                NotNull: !part.AllowsNull && type is not ITypeParameterSymbol && type.TypeKind != TypeKind.Delegate &&
                    CageEntryContract.IsNonNull(type, part.Declared),
                DeclaredEnum: own.Contains(CageEntryFact.ClosedEnum),
                InitializedArray: VerifiableSymbolHelpers.IsImmutableArrayType(type) &&
                    (part.NonDefaultMember || own.Contains(CageEntryFact.NonDefaultArray)),
                Rules: SmtTypeSystem.TryGetIsValidMethod(type, out _) || SmtTypeSystem.GetInvariantMembers(type).Count > 0);
            if (check.NotNull || check.DeclaredEnum || check.InitializedArray || check.Rules)
            {
                yield return check;
            }
        }
    }
}
