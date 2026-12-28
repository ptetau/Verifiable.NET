using System.Collections.Generic;
using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Values whose type is a checked interface (decision 0019). Such a value is null or some object, known by a number only: nothing
/// is known of its parts, as any proved type may be behind it.
/// </summary>
internal sealed partial class SmtTypeSystem
{
    /// <summary>
    /// The sort of a type nothing is known of the parts of, or <see langword="null"/>. A delegate is opaque code: its Method and Target lead back to
    /// delegate types, so it is never unfolded.
    /// </summary>
    private string? SortWithNoParts(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Delegate) return Cache(type, "Int");
        return CheckedInterfaces.Is(type) ? DeclareCheckedInterface(type) : null;
    }

    private string DeclareCheckedInterface(ITypeSymbol type)
    {
        var sort = $"Dt_{SymbolPart(type.Name)}_{(++_typeCounter).ToString(CultureInfo.InvariantCulture)}";
        var info = new SmtCompositeInfo(sort, $"mk-{sort}", [], type) { NullConstructorName = $"null-{sort}" };
        _declarations.Add(SmtPrinter.Print(SmtTerm.Terms.DeclareDatatype(sort, [(info.Constructor, [($"object-{sort}", "Int")]), (info.NullConstructorName, [])])));
        _compositesBySort[sort] = info;
        return Cache(type, sort);
    }

    /// <summary>
    /// <paramref name="term"/>, a value of <paramref name="from"/>, seen as the checked interface <paramref name="to"/>: null where it is null, and an
    /// object otherwise. Null when <paramref name="to"/> is not one. Refused when either type cannot be followed.
    /// </summary>
    public string? AsCheckedInterface(string term, ITypeSymbol from, ITypeSymbol to)
    {
        from = Resolve(from);
        to = Resolve(to);
        // Seen as an object, for `rule == null` say, it stays what it is, as any other class does.
        if (!CheckedInterfaces.Is(to) && (!CheckedInterfaces.Is(from) || to.SpecialType == SpecialType.System_Object))
        {
            return null;
        }

        if (!CheckedInterfaces.Is(to) || from is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface } ||
            !TryGetComposite(from, out var source))
        {
            throw new ContractLoweringException($"The conversion of '{from.ToDisplayString()}' to '{to.ToDisplayString()}' is not modelled.");
        }

        var key = (source!.SortName, GetSort(to));
        if (!_upcasts.TryGetValue(key, out var function))
        {
            function = $"upcast_{key.SortName}_{key.Item2}";
            _declarations.Add(SmtPrinter.Print(SmtTerm.Terms.DeclareFun($"object-of-{function}", [key.SortName], "Int")));
            _declarations.Add(InterfaceViewFunction(function, source, _compositesBySort[key.Item2]));
            _upcasts[key] = function;
            _upcastsByFunction[function] = key;
        }

        return SmtPrinter.Print(SmtTerm.Terms.Call(function, SmtSort.Datatype(key.Item2), SmtTerm.Raw(term, SmtSort.Datatype(key.SortName))));
    }

    private static string InterfaceViewFunction(string function, SmtCompositeInfo from, SmtCompositeInfo to)
    {
        var toSort = SmtSort.Datatype(to.SortName);
        var seen = SmtTerm.Terms.Built(to.Constructor, toSort, SmtTerm.Terms.Call($"object-of-{function}", SmtSort.Int, ValueOf(from)));
        var body = from.NullConstructorName is { } isNull
            ? SmtTerm.Terms.Ite(SmtTerm.Terms.Eq(ValueOf(from), SmtTerm.Terms.Var(isNull, SmtSort.Datatype(from.SortName))), SmtTerm.Terms.Var(to.NullConstructorName!, toSort), seen)
            : seen;
        return SmtPrinter.Print(SmtTerm.Terms.DefineFun(function, [(Value, from.SortName)], to.SortName, body));
    }
}
