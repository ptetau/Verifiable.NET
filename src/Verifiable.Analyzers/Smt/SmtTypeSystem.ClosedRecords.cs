using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Closed families of records (<see cref="ClosedFamily"/>). A value of one is null or one of its cases, so its datatype has
/// a constructor for each. That a value is one of the cases, and only one, and has all that case stores, is then how the
/// values are made up, not something assumed.
/// </summary>
internal sealed partial class SmtTypeSystem
{
    /// <summary>Why the base record's cases are not modelled, by its definition, for the message where one is tested.</summary>
    private readonly Dictionary<ITypeSymbol, string> _notClosed = [with(SymbolEqualityComparer.Default)];

    /// <summary>Why a value of <paramref name="baseType"/> can't be tested for its case, or null when it can or when it is not an abstract record.</summary>
    public string? WhyNotClosed(ITypeSymbol baseType)
    {
        baseType = Resolve(baseType);
        GetSort(baseType);
        return _notClosed.TryGetValue(baseType, out var reason) ? reason : null;
    }

    /// <summary>The case <paramref name="caseType"/> of the closed family <paramref name="baseType"/>, or null.</summary>
    public SmtCase? CaseOf(ITypeSymbol baseType, ITypeSymbol caseType)
    {
        caseType = Resolve(caseType);
        return TryGetComposite(baseType, out var family)
            ? family!.Cases.FirstOrDefault(c => SymbolEqualityComparer.Default.Equals(c.Symbol, caseType))
            : null;
    }

    /// <summary>The cases of <paramref name="type"/>, none when it is not a closed family.</summary>
    public IReadOnlyList<SmtCase> CasesOf(ITypeSymbol type) => TryGetComposite(type, out var family) ? family!.Cases : [];

    private readonly HashSet<string> _downcasts = [with(StringComparer.Ordinal)];

    /// <summary>Whether <paramref name="function"/> gives a value of a closed family as one of its cases.</summary>
    public bool IsDowncast(string function) => _downcasts.Contains(function);

    /// <summary>Declares <paramref name="info"/>'s datatype with a constructor for each case. False, with nothing declared, when it is not a closed family.</summary>
    private bool TryDeclareClosedFamily(INamedTypeSymbol family, ref SmtCompositeInfo info)
    {
        if (_compilation is not { } compilation || !ClosedFamily.CanBeOne(family))
        {
            return false;
        }

        if (!SymbolEqualityComparer.Default.Equals(family.ContainingAssembly, compilation.Assembly))
        {
            _notClosed[family] = $"'{family.Name}' is declared in another assembly, and which records derive from it is not known here";
            return false;
        }

        var members = ClosedFamily.DerivedFrom(family);
        if ((ClosedFamily.WhyOpen(family, members) ?? ClosedFamily.WhyRecursive(family, members) ?? WhyCaseNotStored(family, members, info)) is { } reason)
        {
            _notClosed[family] = reason;
            return false;
        }

        info = DeclareFamily(info, members);
        return true;
    }

    /// <summary>Why the fields of a case can't be the parts of the family's constructor for it, or null.</summary>
    private string? WhyCaseNotStored(INamedTypeSymbol family, List<INamedTypeSymbol> members, SmtCompositeInfo info)
    {
        foreach (var member in members)
        {
            // A field that no case holds of the family itself has the sort it has anywhere, so the base is declared after its cases.
            var sort = GetSort(member);
            if (!_compositesBySort.TryGetValue(sort, out var stored))
            {
                return $"'{member.Name}' is not modelled";
            }

            if (UpcastRefusal(member, family, stored, info) is { } reason)
            {
                return reason;
            }
        }
        return null;
    }

    private const string Value = "x";

    private SmtCompositeInfo DeclareFamily(SmtCompositeInfo info, List<INamedTypeSymbol> members)
    {
        var stored = members.Select(m => _compositesBySort[GetSort(m)]).ToList();
        var constructors = stored.Select(c => (CaseConstructor(info, c), c.Fields.Select((_, f) => (CaseSlot(info, c, f), c.FieldSorts[f]))));
        IEnumerable<(string, IEnumerable<(string, string)>)> all = constructors.Append((info.NullConstructorName!, []));
        _declarations.Add(SmtPrinter.Print(SmtTerm.Terms.DeclareDatatype(info.SortName, all)));

        // A field of the base record is read from whichever case the value is.
        for (var f = 0; f < info.Fields.Count; f++)
        {
            var sort = SmtSort.Datatype("Field");
            var read = stored.Select(c => (Case: c, Slot: ReadSlot(info, c, f, sort))).Reverse()
                .Aggregate((SmtTerm?)null, (rest, c) => rest is null ? c.Slot : SmtTerm.Terms.Ite(IsCase(info, c.Case), c.Slot, rest));
            Define(info.Fields[f].AccessorName, info, info.FieldSorts[f], read!);
        }

        var cases = stored.Select(c => new SmtCase((INamedTypeSymbol)c.Symbol, CaseConstructor(info, c), "as_" + c.SortName + "_" + info.SortName)).ToList();
        for (var i = 0; i < cases.Count; i++)
        {
            var c = stored[i];
            var sort = SmtSort.Datatype(c.SortName);
            var built = SmtTerm.Terms.Built(c.ConstructorName, sort, c.Fields.Select((_, f) => ReadSlot(info, c, f, SmtSort.Datatype("Field"))).ToArray());
            Define(cases[i].DowncastFunction, info, c.SortName, SmtTerm.Terms.Ite(IsCase(info, c), built, SmtTerm.Terms.Var(c.NullConstructorName!, sort)));
        }

        _downcasts.UnionWith(cases.Select(c => c.DowncastFunction));
        return info with { Cases = cases };
    }

    private void Define(string function, SmtCompositeInfo family, string resultSort, SmtTerm body) =>
        _declarations.Add(SmtPrinter.Print(SmtTerm.Terms.DefineFun(function, [(Value, family.SortName)], resultSort, body)));

    private static SmtTerm ValueOf(SmtCompositeInfo type) => SmtTerm.Terms.Var(Value, SmtSort.Datatype(type.SortName));

    private static SmtTerm IsCase(SmtCompositeInfo family, SmtCompositeInfo stored) =>
        SmtTerm.Terms.IsBuiltBy(CaseConstructor(family, stored), ValueOf(family));

    private static SmtTerm ReadSlot(SmtCompositeInfo family, SmtCompositeInfo stored, int field, SmtSort sort) =>
        SmtTerm.Terms.Call(CaseSlot(family, stored, field), sort, ValueOf(family));

    private static string CaseConstructor(SmtCompositeInfo family, SmtCompositeInfo stored) => "case_" + stored.SortName + "_" + family.SortName;

    private static string CaseSlot(SmtCompositeInfo family, SmtCompositeInfo stored, int field) =>
        CaseConstructor(family, stored) + "_" + field.ToString(CultureInfo.InvariantCulture);

    /// <summary>The function that upcasts a value to <paramref name="to"/>: null stays null, and an object is its case, or the base class's fields alone.</summary>
    private static string UpcastFunction(string function, SmtCompositeInfo from, SmtCompositeInfo to)
    {
        var inFamily = to.Cases.Any(c => SymbolEqualityComparer.Default.Equals(c.Symbol, from.Symbol));
        var toSort = SmtSort.Datatype(to.SortName);
        var fromSort = SmtSort.Datatype(from.SortName);
        var fields = from.Fields.Take(inFamily ? from.Fields.Count : to.Fields.Count)
            .Select(f => SmtTerm.Terms.Call(f.AccessorName, SmtSort.Datatype("Field"), ValueOf(from)));
        var isNull = SmtTerm.Terms.Eq(ValueOf(from), SmtTerm.Terms.Var(from.NullConstructorName!, fromSort));
        var built = SmtTerm.Terms.Built(inFamily ? CaseConstructor(to, from) : to.ConstructorName, toSort, fields.ToArray());
        return SmtPrinter.Print(SmtTerm.Terms.DefineFun(function, [(Value, from.SortName)], to.SortName,
            SmtTerm.Terms.Ite(isNull, SmtTerm.Terms.Var(to.NullConstructorName!, toSort), built)));
    }
}
