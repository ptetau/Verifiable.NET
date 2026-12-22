using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// ImmutableStack<T>, ImmutableQueue<T> and the sorted collections (#202, part 3).
//
// A stack or a queue is its items and their number (SmtTypeSystem: Sq_n); a stack's top is the last item, a queue's front the
// first. Pop, Peek and Dequeue of an empty one throw InvalidOperationException, an obligation that it is not empty.
//
// ImmutableSortedSet<T> and ImmutableSortedDictionary<TKey, TValue> are a set and a map (the same sorts as ImmutableHashSet and
// ImmutableDictionary). They compare with Comparer<T>.Default, which is exact (equal means the same value, and the order is the
// values' order) only for the integer types, char, bool and enums; for a string it is culture-sensitive, and for a double it puts
// NaN first. So their members are modelled only for those key types (ThrowIfOrderUnmodeled), and refused (VER101) for any other.

internal sealed partial class CfgSsaLowerer
{
    /// <summary><c>Push</c>, <c>Pop</c>, <c>Peek</c>, <c>Clear</c> of an <c>ImmutableStack</c>, <c>Enqueue</c>, <c>Dequeue</c>, <c>Peek</c>, <c>Clear</c> of an <c>ImmutableQueue</c>, and <c>IsEmpty</c> of both.</summary>
    internal bool LowerImmutableStackQueueMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableStackQueue);
        result = default!;
        if (site.Receiver is not { } recv || !_types.TryGetStackQueueInfo(recv.Type, out var sort, out var id, out var elemType, out var isQueue))
        {
            return false;
        }

        var elems = $"(sq_elems_{id} {recv.Term})";
        var count = $"(sq_count_{id} {recv.Term})";
        if (site.Invocation is not { } inv)
        {
            if (site.Member is IPropertySymbol { Name: "IsEmpty" })
            {
                result = new SmtTypedTerm($"(= {count} 0)", _compilation.GetSpecialType(SpecialType.System_Boolean));
                return true;
            }

            return false;
        }

        var name = inv.TargetMethod.Name;
        var args = site.Arguments;
        if (name is "Pop" or "Peek" or "Dequeue" && args.Count == 0 && ChecksThrowingOperations(site.EmitObligations))
        {
            EmitSafetyObligation("CollectionBounds", $"{recv.Type.Name.Replace("Immutable", "")} not empty for {name}", site.Location, site.Gamma, $"(> {count} 0)",
                $"{name} of an empty {recv.Type.Name} throws InvalidOperationException.");
        }

        switch (name)
        {
            case "Push" or "Enqueue" when args.Count == 1:
            {
                var v = _translator.ConvertTo(args[0], elemType!);
                result = BindSsaValue(name == "Push" ? "stackPush" : "queueEnqueue",
                    new SmtTypedTerm($"(mk-{sort} (store {elems} {count} {v.Term}) (+ {count} 1))", recv.Type));
                return true;
            }

            case "Pop" when args.Count == 0 && !isQueue:
                result = BindSsaValue("stackPop", new SmtTypedTerm($"(mk-{sort} {elems} (- {count} 1))", recv.Type));
                return true;

            case "Dequeue" when args.Count == 0 && isQueue:
            {
                var k = $"__ver_deq_{++_quantifierCounter}";
                result = BindSsaValue("queueDequeue", new SmtTypedTerm($"(mk-{sort} (lambda (({k} Int)) (select {elems} (+ {k} 1))) (- {count} 1))", recv.Type));
                return true;
            }

            case "Peek" when args.Count == 0:
                result = new SmtTypedTerm(isQueue ? $"(select {elems} 0)" : $"(select {elems} (- {count} 1))", elemType!);
                return true;

            case "Clear" when args.Count == 0:
                result = new SmtTypedTerm(_types.GetDefaultTerm(recv.Type), recv.Type);
                return true;
        }

        return false;
    }

    private static bool IsSortedCollection(ITypeSymbol type) =>
        Verifiable.Shared.CheckedCodeRules.FrameworkName(type.OriginalDefinition) is "System.Collections.Immutable.ImmutableSortedSet<T>" or "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>";

    /// <summary>
    /// A sorted collection is modelled only where <c>Comparer&lt;T&gt;.Default</c> is exact for its keys: the integer types, <c>char</c>,
    /// <c>bool</c> and enums. A string compares by the current culture, a double puts NaN first, a record has no default order.
    /// </summary>
    private void ThrowIfOrderUnmodeled(ITypeSymbol collectionType, ITypeSymbol keyType, string what)
    {
        if (IsSortedCollection(collectionType) && !HasExactDefaultOrder(keyType))
        {
            throw new ContractLoweringException(
                $"{what} is not modelled: '{collectionType.Name}' orders its keys with Comparer<{keyType.ToDisplayString()}>.Default, which the model holds only for the integer types, char, bool and enums (a string compares by the current culture).");
        }
    }

    private static bool HasExactDefaultOrder(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum ||
        type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Char or SpecialType.System_Boolean;

    /// <summary><c>a &lt;= b</c> in <c>Comparer&lt;T&gt;.Default</c>'s order, for a type with an exact default order.</summary>
    private string OrderLessOrEqual(string a, string b, ITypeSymbol type) =>
        _types.GetSort(type) switch
        {
            "Bool" => $"(=> {a} {b})",
            "(_ BitVec 32)" or "(_ BitVec 64)" => $"(bvsle {a} {b})",
            _ => $"(<= {a} {b})",
        };

    /// <summary>
    /// <c>Min</c> or <c>Max</c> of an <c>ImmutableSortedSet</c>: the least (greatest) member, or <c>default(T)</c> for an empty set. A fresh
    /// value with its definition. Every set a program holds is finite, so a non-empty one has a least and a greatest member; the
    /// definition says so, which rules out only the infinite sets the solver could otherwise pick for a set that came in.
    /// </summary>
    private SmtTypedTerm SortedSetExtreme(SmtTypedTerm set, int setId, ITypeSymbol elemType, bool max, string what, Location loc)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(set.Term))
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; read it before the query.");
        }

        var eSort = _types.GetSort(elemType);
        var has = $"(set_has_{setId} {set.Term})";
        var m = NewTermName(max ? "max" : "min", definedBy: null);
        var x = $"__ver_ext_{++_quantifierCounter}";
        _decls.Add($"(declare-const {m} {eSort})");
        var none = $"(= {has} ((as const (Array {eSort} Bool)) false))";
        var before = max ? OrderLessOrEqual(x, m, elemType) : OrderLessOrEqual(m, x, elemType);
        AssumeModelled($"(ite {none} (= {m} {_types.GetDefaultTerm(elemType)}) (and (select {has} {m}) (forall (({x} {eSort})) (=> (select {has} {x}) {before}))))",
            PremiseKind.CollectionAxiom, max ? "Max: the greatest member, or default" : "Min: the least member, or default", loc);
        return new SmtTypedTerm(m, elemType);
    }
}
