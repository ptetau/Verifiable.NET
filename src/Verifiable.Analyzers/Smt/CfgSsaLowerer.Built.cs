using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>Construction checks (#366): what <see langword="new"/> must show of a value whose constructor ends with the check.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The goals of <see langword="new"/> calling <paramref name="ctor"/>, which built <paramref name="constructed"/>: the run-time check
    /// throws unless the facts of <see cref="BuiltChecks"/> and the type's rules hold. A constructor that chains into a
    /// check, or a library's check this compilation cannot read whole, is refused, and so is a rule that is not proved.
    /// </summary>
    private void CheckBuiltRules(IMethodSymbol? ctor, SmtTypedTerm constructed, string gamma, SyntaxNode syntax, bool emitObligations)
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

        var location = syntax.GetLocation();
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
            CheckBuiltParts(ctor, type, constructed, gamma, syntax);
            RefuseUnprovedRules(constructed.Type, type.Name);
            EmitDeclaredRules(constructed, gamma, location);
        }
        finally
        {
            _validityBoundary = previous;
        }
    }

    /// <summary>A term of the value's model as an operand. The sort is one stand-in for both sides: it is not printed.</summary>
    private static SmtTerm Read(string term) => SmtTerm.Raw(term, SmtSort.Datatype("BuiltPart"));

    private static string Applied(string function, string operand) =>
        SmtPrinter.Print(SmtTerm.Terms.Call(function, SmtSort.Datatype("BuiltPart"), Read(operand)));

    private static string Differs(string left, string right) => SmtPrinter.Print(SmtTerm.Terms.Not(SmtTerm.Terms.Eq(Read(left), Read(right))));

    private void CheckBuiltParts(IMethodSymbol ctor, INamedTypeSymbol type, SmtTypedTerm constructed, string gamma, SyntaxNode syntax)
    {
        var location = syntax.GetLocation();
        var parts = CrossAssemblyContractCache.IsForeign(_compilation, ctor)
            ? BuiltChecks.Named(type, ListedNames(ctor, 0), EntrySettings)
            : BuiltChecks.Parts(type, EntrySettings);
        foreach (var part in parts)
        {
            var name = part.Member is IFieldSymbol field ? CageEntryContract.FieldName(field) : part.Member.Name;
            if (!_types.TryGetComposite(constructed.Type, out var comp) || comp!.SlotOf((part.Member as IFieldSymbol)?.AssociatedSymbol ?? part.Member) is not { } slot)
            {
                throw new ContractLoweringException(
                    $"'new {type.Name}(...)' checks '{type.Name}.{name}', which the prover does not see in the value, so it cannot show the check passes.");
            }

            var value = new SmtTypedTerm(Applied(slot.AccessorName, constructed.Term), slot.Type);

            // A member's own fact, an initialized array, is asked in the one place every write asks it (#364).
            if (part.InitializedArray)
            {
                AskMemberFacts(type, slot, value.Term, new DeconstructionSite(syntax, gamma, EmitObligations: true, InlineDepth: 0));
            }

            var present = gamma;
            if (_types.TryGetNullableInfo(value.Type, out _, out var id, out var inner))
            {
                var number = id.ToString(CultureInfo.InvariantCulture);
                present = CombineAnd(gamma, Differs(value.Term, "opt-none-" + number));
                value = new SmtTypedTerm(Applied("opt-val-" + number, value.Term), inner!);
            }
            else if (part.Optional && _types.TryGetNullTerm(value.Type, out var none))
            {
                present = CombineAnd(gamma, Differs(value.Term, none));
            }

            CheckBuiltPart(part, value, type.Name + "." + name, present, location);
        }
    }

    private void CheckBuiltPart(BuiltPart part, SmtTypedTerm value, string name, string gamma, Location location)
    {
        if (part.NotNull && NonNullGoal(value, part.Declared, () => MayGiveNull(location)) is { } goal)
        {
            EmitSafetyObligation("Precondition", $"non-null '{name}'", location, gamma, goal, "The construction check throws when this is null.");
        }

        if (part.DeclaredEnum && IsClosedEnum(value.Type, out var enumType, out var values))
        {
            AddValidityObligation("TypeInvariant", $"Closed enum domain for '{enumType!.Name}'", location, gamma,
                BuildClosedEnumFormula(value.Term, values), $"Values of closed enum '{enumType.Name}' must be one of its declared members.");
        }

        if (part.Rules)
        {
            RefuseUnprovedRules(value.Type, name);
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
            var seen = _types.TryGetComposite(type, out var comp) ? comp!.Fields.Select(f => f.Name).ToList() : [];
            unread ??= ListedNames(ctor, 0).FirstOrDefault(p => !seen.Contains(p, StringComparer.Ordinal))
                ?? ListedNames(ctor, 1).FirstOrDefault(r => !rules.Any(m => string.Equals(m.Name, r, StringComparison.Ordinal)));
        }

        if (unread is not null)
        {
            throw new ContractLoweringException(
                $"'new {type.Name}(...)' runs a construction check that reads '{type.Name}.{unread}', which this compilation cannot read, so it cannot show the check passes.");
        }
    }

    /// <summary>The names a library's <c>Builds</c> entry lists: its parts (0) or its rules (1). An entry without them names nothing readable.</summary>
    private static string[] ListedNames(IMethodSymbol ctor, int list)
    {
        var lists = (ConstructionChecks.Recorded(ctor)?.NamedArguments
            .FirstOrDefault(a => string.Equals(a.Key, "Field", StringComparison.Ordinal)).Value.Value as string ?? "?|?").Split('|');
        return lists.Length == 2 ? lists[list].Split([','], StringSplitOptions.RemoveEmptyEntries) : ["?"];
    }

    /// <summary>
    /// The goals assume a rule returns: one that is not proved may throw where its goal holds, and one with no body to read
    /// (a library's) is passed over by the goals, while the run-time check calls both.
    /// </summary>
    private void RefuseUnprovedRules(ITypeSymbol type, string name)
    {
        var rule = SmtTypeSystem.TryGetIsValidMethod(type, out var isValid) && isValid is not null && !MayRunUnthrown(isValid)
            ? isValid
            : SmtTypeSystem.GetInvariantMembers(type).FirstOrDefault(m => !IsProvedAndRead(m));
        if (rule is not null)
        {
            throw new ContractLoweringException(
                $"The construction check of '{name}' runs '{type.Name}.{rule.Name}', which is not proved or cannot be read here, so it cannot show the check passes.");
        }
    }

    private bool IsProvedAndRead(ISymbol rule) =>
        MayRunUnthrown(rule) && (rule is not IPropertySymbol { GetMethod: { } getter } || MayRunUnthrown(getter)) &&
        SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, rule, out _, out _);

    /// <summary>
    /// Whether a rule's code is checked not to throw. Another assembly's is left to whether its body can be read, which only
    /// a library's own checked build exports.
    /// </summary>
    private bool MayRunUnthrown(ISymbol rule) =>
        TrustContext.ForBuild(_compilation.Assembly, isRecorded: static (_, _) => false).Classify(rule) switch
        {
            TrustClass.ProvedHere or TrustClass.CompilerWritten or TrustClass.ProvedElsewhere or TrustClass.ModelledFramework or TrustClass.Unrecorded => true,
            TrustClass.Axiom or TrustClass.UnlistedDotNet or TrustClass.NoBody or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };
}
