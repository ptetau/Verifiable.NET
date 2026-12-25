using System.Collections.Generic;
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
