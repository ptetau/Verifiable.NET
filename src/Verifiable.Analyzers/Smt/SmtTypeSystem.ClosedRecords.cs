using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Closed families of records (#368): an abstract record that nothing can derive from but the sealed records of this
/// project. A value of one is null or one of those records, so its datatype has a constructor for each. That a value is
/// one of the cases, and only one, and has all that case stores, is then how the values are made up, not something assumed.
/// </summary>
internal sealed partial class SmtTypeSystem
{
    private static readonly ConditionalWeakTable<Compilation, ILookup<ISymbol?, INamedTypeSymbol>> Derived = new();

    /// <summary>Why the base record's cases are not modelled, by its definition, for the message where one is tested.</summary>
    private readonly Dictionary<ITypeSymbol, string> _notClosed = new(SymbolEqualityComparer.Default);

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

    /// <summary>Declares <paramref name="info"/>'s datatype with a constructor for each case. False, with nothing declared, when it is not a closed family.</summary>
    private bool TryDeclareClosedFamily(INamedTypeSymbol family, ref SmtCompositeInfo info)
    {
        if (_compilation is not { } compilation || !family.IsRecord || !family.IsAbstract || family.TypeKind != TypeKind.Class)
        {
            return false;
        }

        var members = DerivedFrom(compilation, family).ToList();
        if ((WhyOpen(compilation, family, members) ?? WhyCaseNotStored(family, members, info)) is { } reason)
        {
            _notClosed[family] = reason;
            return false;
        }

        info = DeclareFamily(info, members);
        return true;
    }

    private static IEnumerable<INamedTypeSymbol> DerivedFrom(Compilation compilation, INamedTypeSymbol type) =>
        Derived.GetValue(compilation, c => TypesIn(c.Assembly.GlobalNamespace)
            .ToLookup(t => (ISymbol?)t.BaseType?.OriginalDefinition, SymbolEqualityComparer.Default))[type.OriginalDefinition];

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol scope) =>
        scope.GetMembers().OfType<INamespaceOrTypeSymbol>()
            .SelectMany(member => member is INamedTypeSymbol type ? TypesIn(type).Prepend(type) : TypesIn(member));

    /// <summary>Why a value of the family may be something other than one of <paramref name="members"/>, or null.</summary>
    private static string? WhyOpen(Compilation compilation, INamedTypeSymbol family, IReadOnlyList<INamedTypeSymbol> members)
    {
        if (!SymbolEqualityComparer.Default.Equals(family.ContainingAssembly, compilation.Assembly))
        {
            return $"'{family.Name}' is declared in another assembly, and which records derive from it is not known here";
        }

        if (members.Count == 0)
        {
            return $"no record derives from '{family.Name}'";
        }

        if (HasTypeParameters(family) || members.Any(HasTypeParameters))
        {
            return $"'{family.Name}' or a record that derives from it is generic, which is not supported yet";
        }

        if (members.FirstOrDefault(m => !m.IsSealed) is { } open)
        {
            return $"'{open.Name}' derives from '{family.Name}' and is not sealed, so other records can derive from it: write `sealed`";
        }

        // A private constructor is not enough: a record's copy constructor is protected, and a record elsewhere can call it.
        return CfgSsaLowerer.IsVisibleOutsideTheAssembly(family) && !HasMemberOnlyThisAssemblyCanOverride(family)
            ? $"another assembly can derive from '{family.Name}': make it `internal` with no [InternalsVisibleTo], or give it an " +
              "`internal abstract` member that each case overrides"
            : null;
    }

    private static bool HasTypeParameters(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.Arity > 0) return true;
        }
        return false;
    }

    /// <summary>An abstract member that code of another assembly can't see, so no record there can override it and be made.</summary>
    private static bool HasMemberOnlyThisAssemblyCanOverride(INamedTypeSymbol family) =>
        family.GetMembers().Any(m => m.IsAbstract &&
            m.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal &&
            !CfgSsaLowerer.IsVisibleOutsideTheAssembly(m));

    /// <summary>Why the fields of a case can't be the parts of the family's constructor for it, or null.</summary>
    private string? WhyCaseNotStored(INamedTypeSymbol family, IReadOnlyList<INamedTypeSymbol> members, SmtCompositeInfo info)
    {
        var ofFamily = new HashSet<ITypeSymbol>(members, SymbolEqualityComparer.Default) { family };
        foreach (var member in members)
        {
            if (Holds(member, ofFamily, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)))
            {
                return $"'{member.Name}' holds a value of '{family.Name}' again, directly or inside another type, which is not supported yet";
            }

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

    /// <summary>Whether a value of <paramref name="type"/> can hold, at any depth, a value of one of <paramref name="wanted"/>.</summary>
    private static bool Holds(ITypeSymbol type, HashSet<ITypeSymbol> wanted, HashSet<ITypeSymbol> seen)
    {
        if (!seen.Add(type))
        {
            return false;
        }

        IEnumerable<ITypeSymbol> parts = type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            INamedTypeSymbol named => named.TypeArguments.Concat(named.SpecialType == SpecialType.None ? FieldTypes(named) : []),
            _ => [],
        };
        return parts.Any(p => wanted.Contains(p) || Holds(p, wanted, seen));
    }

    private static IEnumerable<ITypeSymbol> FieldTypes(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers().Where(m => !m.IsStatic))
            {
                if (member is IFieldSymbol field) yield return field.Type;
                if (member is IPropertySymbol property) yield return property.Type;
            }
        }
    }

    private const string Value = "x";

    private SmtCompositeInfo DeclareFamily(SmtCompositeInfo info, IReadOnlyList<INamedTypeSymbol> members)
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
