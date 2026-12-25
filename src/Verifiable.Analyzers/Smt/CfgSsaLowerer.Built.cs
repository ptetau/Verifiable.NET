using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>Construction checks (#366): what <c>new</c> must show of a value whose constructor ends with the check.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The goals of <c>new</c> calling <paramref name="ctor"/>, which built <paramref name="constructed"/>: the run-time check
    /// throws unless the facts of <see cref="BuiltChecks"/> and the type's rules hold. A constructor that chains into a
    /// check, or a library's check this compilation cannot read whole, is refused.
    /// </summary>
    private void CheckBuiltRules(IMethodSymbol? ctor, SmtTypedTerm constructed, string gamma, Location location, bool emitObligations)
    {
        if (ctor is null || !ChecksThrowingOperations(emitObligations))
        {
            return;
        }

        var run = ConstructionChecks.Of(_compilation, ctor);
        if (run == ConstructionCheckRun.None)
        {
            return;
        }

        var type = constructed.Type as INamedTypeSymbol ?? ctor.ContainingType;
        if (run == ConstructionCheckRun.Chained)
        {
            throw new ContractLoweringException(
                $"'new {type.Name}(...)' chains into a constructor that ends with 'VerifiableEntry.Built', which checks a value the outer constructor has not finished. " +
                "Fix: End only the constructor that 'new' calls with the check.");
        }

        RefuseUnreadCheck(ctor, type);
        var previous = _validityBoundary;
        _validityBoundary = $"'new {type.Name}(...)' throws unless its rules hold";
        try
        {
            CheckBuiltParts(type, constructed, gamma, location);
            EmitDeclaredRules(constructed, gamma, location);
        }
        finally
        {
            _validityBoundary = previous;
        }
    }

    private void CheckBuiltParts(INamedTypeSymbol type, SmtTypedTerm constructed, string gamma, Location location)
    {
        foreach (var part in BuiltChecks.Parts(type, EntrySettings))
        {
            var name = CageEntryContract.FieldName(part.Field);
            if (!_types.TryGetComposite(constructed.Type, out var comp) || comp!.SlotOf(part.Field.AssociatedSymbol ?? part.Field) is not { } slot)
            {
                throw new ContractLoweringException(
                    $"'new {type.Name}(...)' checks '{type.Name}.{name}', which the prover does not see in the value, so it cannot show the check passes.");
            }

            var value = new SmtTypedTerm($"({slot.AccessorName} {constructed.Term})", slot.Type);
            var present = gamma;
            if (_types.TryGetNullableInfo(value.Type, out _, out var id, out var inner))
            {
                present = CombineAnd(gamma, $"(not (= {value.Term} opt-none-{id}))");
                value = new SmtTypedTerm($"(opt-val-{id} {value.Term})", inner!);
            }
            else if (part.Optional && _types.TryGetNullTerm(value.Type, out var none))
            {
                present = CombineAnd(gamma, $"(not (= {value.Term} {none}))");
            }

            CheckBuiltPart(part, value, type.Name + "." + name, present, location);
        }
    }

    private void CheckBuiltPart(BuiltPart part, SmtTypedTerm value, string name, string gamma, Location location)
    {
        if (part.NotNull && NonNullGoal(value, part.Field.Type, () => MayGiveNull(location)) is { } goal)
        {
            EmitSafetyObligation("Precondition", $"non-null '{name}'", location, gamma, goal, "The construction check throws when this is null.");
        }

        if (part.DeclaredEnum && IsClosedEnum(value.Type, out var enumType, out var values))
        {
            AddValidityObligation("TypeInvariant", $"Closed enum domain for '{enumType!.Name}'", location, gamma,
                BuildClosedEnumFormula(value.Term, values), $"Values of closed enum '{enumType.Name}' must be one of its declared members.");
        }

        if (part.InitializedArray && _types.TryGetSequenceInfo(value.Type, out _, out var sequence, out _, out var immutable) && immutable)
        {
            AddValidityObligation("TypeInvariant", $"[NonDefault] field '{name}'", location, gamma,
                $"(not (seq_is_default_{sequence} {value.Term}))", $"Field '{name}' must be an initialized ImmutableArray (not default).");
        }

        if (part.Rules)
        {
            EmitDeclaredRules(value, gamma, location);
        }
    }

    /// <summary>
    /// Refuses where a rule or a part that the check reads cannot be read here: a library's check names them, and a rule
    /// with no body to read would be passed over.
    /// </summary>
    private void RefuseUnreadCheck(IMethodSymbol ctor, INamedTypeSymbol type)
    {
        var rules = SmtTypeSystem.GetInvariantMembers(type);
        var unread = rules.FirstOrDefault(m => !SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, m, out _, out _))?.Name;
        if (CrossAssemblyContractCache.IsForeign(_compilation, ctor))
        {
            var listed = (ConstructionChecks.Recorded(ctor)?.NamedArguments
                .FirstOrDefault(a => string.Equals(a.Key, "Field", StringComparison.Ordinal)).Value.Value as string ?? "|?").Split('|');
            var seen = _types.TryGetComposite(type, out var comp) ? comp!.Fields.Select(f => f.Name).ToList() : [];
            unread ??= listed[0].Split([','], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => !seen.Contains(p, StringComparer.Ordinal))
                ?? listed[listed.Length - 1].Split([','], StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(r => !rules.Any(m => string.Equals(m.Name, r, StringComparison.Ordinal)));
        }

        if (unread is not null)
        {
            throw new ContractLoweringException(
                $"'new {type.Name}(...)' runs a construction check that reads '{type.Name}.{unread}', which this compilation cannot read, so it cannot show the check passes.");
        }
    }
}
