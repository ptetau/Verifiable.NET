using System;

namespace Verifiable.Analyzers.Bcl;

internal static partial class BclManifest
{
    // System.Collections.Immutable
    private static BclEntry[] Area9() => Area("System.Collections.Immutable",
    [
        E("F:System.Collections.Immutable.ImmutableArray`1.Empty", BclModel.ImmutableEmpty),
        E("F:System.Collections.Immutable.ImmutableDictionary`2.Empty", BclModel.ImmutableEmpty),
        E("F:System.Collections.Immutable.ImmutableHashSet`1.Empty", BclModel.ImmutableEmpty),
        E("F:System.Collections.Immutable.ImmutableList`1.Empty", BclModel.ImmutableEmpty),
        E("F:System.Collections.Immutable.ImmutableSortedDictionary`2.Empty", BclModel.ImmutableEmpty),
        E("F:System.Collections.Immutable.ImmutableSortedSet`1.Empty", BclModel.ImmutableEmpty),
        E("P:System.Collections.Immutable.ImmutableQueue`1.Empty", BclModel.ImmutableEmpty),
        E("P:System.Collections.Immutable.ImmutableStack`1.Empty", BclModel.ImmutableEmpty),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(``0)", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0)", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0,``0)", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0,``0,``0)", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableDictionary.Create``2", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableHashSet.Create``1", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableList.Create``1", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableList.Create``1(``0)", BclModel.ImmutableCreate),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(``0[])", BclModel.ImmutableCreate, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))"),
        E("M:System.Collections.Immutable.ImmutableArray.Create``1(System.ReadOnlySpan{``0})", BclModel.ImmutableCreate, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))"),
        E("M:System.Collections.Immutable.ImmutableList.Create``1(``0[])", BclModel.ImmutableCreate, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "int[] a = null!; _ = ImmutableList.Create(a);")]),
        E("M:System.Collections.Immutable.ImmutableList.Create``1(System.ReadOnlySpan{``0})", BclModel.ImmutableCreate, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))"),
        // #272: an ImmutableArray holds an array, and one longer than Array.MaxLength throws OutOfMemoryException,
        // or OverflowException on some OSes (see BclThrow.SizeLimit).
        E("M:System.Collections.Immutable.ImmutableArray`1.Add(`0)", BclModel.ImmutableSequenceUpdate, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Add(1);"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = a.Add(0);", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableArray`1.Insert(System.Int32,`0)", BclModel.ImmutableSequenceUpdate, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Insert(0, 1);"),
            T(Aoore, Bounds, "var a = ImmutableArray.Create(1); _ = a.Insert(2, 1);"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = a.Insert(0, 0);", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableArray`1.RemoveAt(System.Int32)", BclModel.ImmutableSequenceUpdate, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.RemoveAt(0);"),
            T(Aoore, Bounds, "var a = ImmutableArray.Create(1); _ = a.RemoveAt(1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.SetItem(System.Int32,`0)", BclModel.ImmutableSequenceUpdate, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.SetItem(0, 1);"),
            T(Aoore, Bounds, "var a = ImmutableArray.Create(1); _ = a.SetItem(1, 1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.Add(`0)", BclModel.ImmutableSequenceUpdate, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.Add(1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.Insert(System.Int32,`0)", BclModel.ImmutableSequenceUpdate, throws: [T(Aoore, Bounds, "var a = ImmutableList.Create(1); _ = a.Insert(2, 1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.RemoveAt(System.Int32)", BclModel.ImmutableSequenceUpdate, throws: [T(Aoore, Bounds, "var a = ImmutableList.Create(1); _ = a.RemoveAt(1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.SetItem(System.Int32,`0)", BclModel.ImmutableSequenceUpdate, throws: [T(Aoore, Bounds, "var a = ImmutableList.Create(1); _ = a.SetItem(1, 1);")]),
        E("P:System.Collections.Immutable.ImmutableArray`1.IsDefault", BclModel.ImmutableSequenceProperty),
        E("M:System.Collections.Immutable.ImmutableArray`1.op_Equality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})", BclModel.ImmutableSequenceProperty, gate: "one operand must be default (the default check)"),
        E("M:System.Collections.Immutable.ImmutableArray`1.op_Inequality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0})", BclModel.ImmutableSequenceProperty, gate: "one operand must be default (the default check)"),
        E("P:System.Collections.Immutable.ImmutableArray`1.IsDefaultOrEmpty", BclModel.ImmutableSequenceProperty),
        E("P:System.Collections.Immutable.ImmutableArray`1.IsEmpty", BclModel.ImmutableSequenceProperty, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.IsEmpty;")]),
        E("P:System.Collections.Immutable.ImmutableArray`1.Length", BclModel.ImmutableSequenceProperty, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Length;")]),
        E("P:System.Collections.Immutable.ImmutableList`1.Count", BclModel.ImmutableSequenceProperty),
        E("P:System.Collections.Immutable.ImmutableList`1.IsEmpty", BclModel.ImmutableSequenceProperty),
        E("P:System.Collections.Immutable.ImmutableArray`1.Item(System.Int32)", BclModel.ImmutableIndexer, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a[0];"),
            T(Ioor, Bounds, "var a = ImmutableArray.Create(1); _ = a[1];")]),
        E("P:System.Collections.Immutable.ImmutableDictionary`2.Item(`0)", BclModel.ImmutableIndexer, throws: [
            T(Knf, Bounds, "var d = ImmutableDictionary<int, int>.Empty; _ = d[1];"),
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d[null!];")]),
        E("P:System.Collections.Immutable.ImmutableList`1.Item(System.Int32)", BclModel.ImmutableIndexer, throws: [T(Aoore, Bounds, "var l = ImmutableList.Create(1); _ = l[1];")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.Add(`0,`1)", BclModel.ImmutableDictionaryOperation, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.Add(null!, 1);"),
            T(Ae, Bounds, "var d = ImmutableDictionary<int, int>.Empty.Add(1, 1); _ = d.Add(1, 2);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.ContainsKey(`0)", BclModel.ImmutableDictionaryOperation, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.ContainsKey(null!);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.ContainsKey(1);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.Remove(`0)", BclModel.ImmutableDictionaryOperation, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.Remove(null!);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.Remove(1);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.SetItem(`0,`1)", BclModel.ImmutableDictionaryOperation, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.SetItem(null!, 1);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.SetItem(1, 1);")]),
        E("P:System.Collections.Immutable.ImmutableDictionary`2.Count", BclModel.ImmutableDictionaryOperation),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Add(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Add(1);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Contains(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Contains(1);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Remove(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Remove(1);")]),
        E("P:System.Collections.Immutable.ImmutableHashSet`1.Count", BclModel.ImmutableSetOperation),

        // #202, part 1: the sequence operations. Items are compared as EqualityComparer<T>.Default compares them.
        E("M:System.Collections.Immutable.ImmutableArray`1.Contains(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Contains(1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.IndexOf(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.IndexOf(1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.LastIndexOf(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.LastIndexOf(1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.Remove(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Remove(1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.RemoveRange(System.Int32,System.Int32)", BclModel.ImmutableSequenceOperation, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.RemoveRange(0, 0);"),
            T(Aoore, Bounds, "var a = ImmutableArray.Create(1, 2); _ = a.RemoveRange(1, 2);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32)", BclModel.ImmutableSequenceOperation, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Slice(0, 0);"),
            T(Aoore, Bounds, "var a = ImmutableArray.Create(1, 2); _ = a.Slice(2, 1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.Clear", BclModel.ImmutableSequenceOperation),
        E("M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Immutable.ImmutableArray{`0})", BclModel.ImmutableSequenceOperation, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.AddRange(ImmutableArray.Create(1));"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableArray.Create(1).AddRange(a);"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = a.AddRange(ImmutableArray.Create((byte)0));", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableArray.Create(1).AddRange((IEnumerable<int>)a);"),
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = ImmutableArray.Create(1).AddRange(l);"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = a.AddRange(ImmutableList.Create((byte)0));", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableList`1.Contains(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.Contains(1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.IndexOf(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.IndexOf(1);")]),
        E("M:System.Collections.Immutable.ImmutableList.IndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = ImmutableList.IndexOf(l, 1);")]),
        E("M:System.Collections.Immutable.ImmutableList.LastIndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0)", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = l.LastIndexOf(1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.Remove(`0)", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.Remove(1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.RemoveRange(System.Int32,System.Int32)", BclModel.ImmutableSequenceOperation, throws: [
            T(Aoore, Bounds, "var l = ImmutableList.Create(1, 2); _ = l.RemoveRange(1, 2);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.GetRange(System.Int32,System.Int32)", BclModel.ImmutableSequenceOperation, throws: [
            T(Aoore, Bounds, "var l = ImmutableList.Create(1, 2); _ = l.GetRange(2, 1);")]),
        E("M:System.Collections.Immutable.ImmutableList`1.Clear", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.Clear();")]),
        E("M:System.Collections.Immutable.ImmutableList`1.Reverse", BclModel.ImmutableSequenceOperation, throws: [T(Nre, Pre, "ImmutableList<int>? l = null; _ = l.Reverse();")]),
        E("M:System.Collections.Immutable.ImmutableList`1.AddRange(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableList.Create(1).AddRange(a);"),
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = ImmutableList.Create(1).AddRange(l);")]),
        E("M:System.Collections.Immutable.ImmutableArray.CreateRange``1(System.Collections.Generic.IEnumerable{``0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableArray.CreateRange(a);"),
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = ImmutableArray.CreateRange(l);"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = ImmutableArray.CreateRange(a.Append((byte)0));", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableList.CreateRange``1(System.Collections.Generic.IEnumerable{``0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableList.CreateRange(a);"),
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = ImmutableList.CreateRange(l);")]),
        E("M:System.Collections.Immutable.ImmutableArray.ToImmutableArray``1(System.Collections.Generic.IEnumerable{``0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = l.ToImmutableArray();"),
            TooLarge("var a = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(new byte[Array.MaxLength]); _ = a.Append((byte)0).ToImmutableArray();", LongArray)]),
        E("M:System.Collections.Immutable.ImmutableList.ToImmutableList``1(System.Collections.Generic.IEnumerable{``0})", BclModel.ImmutableSequenceOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = a.ToImmutableList();"),
            T(Ane, Pre, "ImmutableList<int>? l = null; _ = l.ToImmutableList();")]),

        // #202, part 2: maps and set algebra (keys compared as the default comparer compares them).
        E("P:System.Collections.Immutable.ImmutableDictionary`2.IsEmpty", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.IsEmpty;")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.Clear", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.Clear();")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.TryGetValue(`0,`1@)", BclModel.ImmutableDictionaryOperation, BclUse.Code, gate: BclTrust.OutLocalGate, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.TryGetValue(null!, out var v);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.TryGetValue(1, out var v);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0)", BclModel.ImmutableDictionaryOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.GetValueOrDefault(null!);"),
            T(Ane, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.GetValueOrDefault(1);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0,``1)", BclModel.ImmutableDictionaryOperation, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "var d = ImmutableDictionary<string, int>.Empty; _ = d.GetValueOrDefault(null!, 2);"),
            T(Ane, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.GetValueOrDefault(1, 2);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.SetItems(System.Collections.Generic.IEnumerable{System.Collections.Generic.KeyValuePair{`0,`1}})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableDictionary<int, int>? o = null; _ = ImmutableDictionary<int, int>.Empty.SetItems(o);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.SetItems(ImmutableDictionary<int, int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableDictionary`2.RemoveRange(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? o = null; _ = ImmutableDictionary<int, int>.Empty.RemoveRange(o);"),
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableDictionary<int, int>.Empty.RemoveRange(a);"),
            T(Nre, Pre, "ImmutableDictionary<int, int>? d = null; _ = d.RemoveRange(ImmutableList<int>.Empty);")]),
        E("P:System.Collections.Immutable.ImmutableHashSet`1.IsEmpty", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.IsEmpty;")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Clear", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Clear();")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Union(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.Union(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Union(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Intersect(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.Intersect(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Intersect(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Except(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.Except(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Except(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.SymmetricExcept(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.SymmetricExcept(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.SymmetricExcept(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.IsSubsetOf(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.IsSubsetOf(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.IsSubsetOf(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.IsSupersetOf(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.IsSupersetOf(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.IsSupersetOf(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSubsetOf(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.IsProperSubsetOf(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.IsProperSubsetOf(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSupersetOf(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.IsProperSupersetOf(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.IsProperSupersetOf(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.Overlaps(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.Overlaps(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.Overlaps(ImmutableHashSet<int>.Empty);")]),
        E("M:System.Collections.Immutable.ImmutableHashSet`1.SetEquals(System.Collections.Generic.IEnumerable{`0})", BclModel.ImmutableSetAlgebra, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ane, Pre, "ImmutableHashSet<int>? o = null; _ = ImmutableHashSet<int>.Empty.SetEquals(o);"),
            T(Nre, Pre, "ImmutableHashSet<int>? h = null; _ = h.SetEquals(ImmutableHashSet<int>.Empty);")]),

        // #202, part 3: stacks and queues, and the sorted collections (keys of an integer type, char, bool or an enum only: VER101 for
        // any other, whose Comparer<T>.Default the model does not hold, a string's being culture-sensitive).
        E("P:System.Collections.Immutable.ImmutableStack`1.IsEmpty", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableStack<int>? s = null; _ = s.IsEmpty;")]),
        E("M:System.Collections.Immutable.ImmutableStack`1.Push(`0)", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableStack<int>? s = null; _ = s.Push(1);")]),
        E("M:System.Collections.Immutable.ImmutableStack`1.Pop", BclModel.ImmutableStackQueue, throws: [
            T(Ioe, Bounds, "_ = ImmutableStack<int>.Empty.Pop();"),
            T(Nre, Pre, "ImmutableStack<int>? s = null; _ = s.Pop();")]),
        E("M:System.Collections.Immutable.ImmutableStack`1.Peek", BclModel.ImmutableStackQueue, throws: [
            T(Ioe, Bounds, "_ = ImmutableStack<int>.Empty.Peek();"),
            T(Nre, Pre, "ImmutableStack<int>? s = null; _ = s.Peek();")]),
        E("M:System.Collections.Immutable.ImmutableStack`1.Clear", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableStack<int>? s = null; _ = s.Clear();")]),
        E("P:System.Collections.Immutable.ImmutableQueue`1.IsEmpty", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableQueue<int>? q = null; _ = q.IsEmpty;")]),
        E("M:System.Collections.Immutable.ImmutableQueue`1.Enqueue(`0)", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableQueue<int>? q = null; _ = q.Enqueue(1);")]),
        E("M:System.Collections.Immutable.ImmutableQueue`1.Dequeue", BclModel.ImmutableStackQueue, throws: [
            T(Ioe, Bounds, "_ = ImmutableQueue<int>.Empty.Dequeue();"),
            T(Nre, Pre, "ImmutableQueue<int>? q = null; _ = q.Dequeue();")]),
        E("M:System.Collections.Immutable.ImmutableQueue`1.Peek", BclModel.ImmutableStackQueue, throws: [
            T(Ioe, Bounds, "_ = ImmutableQueue<int>.Empty.Peek();"),
            T(Nre, Pre, "ImmutableQueue<int>? q = null; _ = q.Peek();")]),
        E("M:System.Collections.Immutable.ImmutableQueue`1.Clear", BclModel.ImmutableStackQueue, throws: [T(Nre, Pre, "ImmutableQueue<int>? q = null; _ = q.Clear();")]),
        E("P:System.Collections.Immutable.ImmutableSortedSet`1.Count", BclModel.ImmutableSetOperation),
        E("P:System.Collections.Immutable.ImmutableSortedSet`1.IsEmpty", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.IsEmpty;")]),
        E("P:System.Collections.Immutable.ImmutableSortedSet`1.Min", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Min;")]),
        E("P:System.Collections.Immutable.ImmutableSortedSet`1.Max", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Max;")]),
        E("M:System.Collections.Immutable.ImmutableSortedSet`1.Contains(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Contains(1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedSet`1.Add(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Add(1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedSet`1.Remove(`0)", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Remove(1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedSet`1.Clear", BclModel.ImmutableSetOperation, throws: [T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.Clear();")]),
        E("M:System.Collections.Immutable.ImmutableSortedSet`1.TryGetValue(`0,`0@)", BclModel.ImmutableSetOperation, BclUse.Code, gate: BclTrust.OutLocalGate, throws: [
            T(Nre, Pre, "ImmutableSortedSet<int>? s = null; _ = s.TryGetValue(1, out var v);")]),
        E("P:System.Collections.Immutable.ImmutableSortedDictionary`2.Count", BclModel.ImmutableDictionaryOperation),
        E("P:System.Collections.Immutable.ImmutableSortedDictionary`2.IsEmpty", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.IsEmpty;")]),
        E("P:System.Collections.Immutable.ImmutableSortedDictionary`2.Item(`0)", BclModel.ImmutableIndexer, throws: [T(Knf, Bounds, "var d = ImmutableSortedDictionary<int, int>.Empty; _ = d[1];")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.ContainsKey(`0)", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.ContainsKey(1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.Add(`0,`1)", BclModel.ImmutableDictionaryOperation, throws: [
            T(Ae, Bounds, "var d = ImmutableSortedDictionary<int, int>.Empty.Add(1, 1); _ = d.Add(1, 2);"),
            T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.Add(1, 1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.SetItem(`0,`1)", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.SetItem(1, 1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.Remove(`0)", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.Remove(1);")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.Clear", BclModel.ImmutableDictionaryOperation, throws: [T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.Clear();")]),
        E("M:System.Collections.Immutable.ImmutableSortedDictionary`2.TryGetValue(`0,`1@)", BclModel.ImmutableDictionaryOperation, BclUse.Code, gate: BclTrust.OutLocalGate, throws: [
            T(Nre, Pre, "ImmutableSortedDictionary<int, int>? d = null; _ = d.TryGetValue(1, out var v);")]),
    ]);

    // LINQ over immutable sequences
    private static BclEntry[] Area10() => Area("LINQ over immutable sequences",
    [
        E("M:System.Linq.Enumerable.All``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.All(x => x > 0);")]),
        E("M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Any();")]),
        E("M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Any(x => x > 0);")]),
        E("M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Count();")]),
        E("M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Count(x => x > 0);")]),
        E("M:System.Linq.Enumerable.GroupBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, gate: "the groups must be consumed at once by Any or All", throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.GroupBy(x => x).Any();")]),
        E("M:System.Linq.Enumerable.Select``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Select(x => x).Any();")]),
        E("M:System.Linq.Enumerable.Where``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Where(x => x > 0).Any();")]),
        E("M:System.Linq.ImmutableArrayExtensions.All``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.All(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.Any``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Any();")]),
        E("M:System.Linq.ImmutableArrayExtensions.Any``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Any(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.Select``2(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,``1})", BclModel.LinqQuery, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Select(x => x);")]),
        E("M:System.Linq.ImmutableArrayExtensions.Where``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Where(x => x > 0);")]),

        // #202, part 4: element access, the index-moving steps, Distinct, Min, Max, Sum. The probe's source is a default array.
        E("M:System.Linq.Enumerable.First``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.First();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.First();")]),
        E("M:System.Linq.Enumerable.First``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList.Create(1).First(x => x > 1);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.First(x => x > 0);")]),
        E("M:System.Linq.Enumerable.Last``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Last();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Last();")]),
        E("M:System.Linq.Enumerable.Last``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList.Create(1).Last(x => x > 1);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Last(x => x > 0);")]),
        E("M:System.Linq.Enumerable.Single``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Single();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Single();")]),
        E("M:System.Linq.Enumerable.Single``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList.Create(1).Single(x => x > 1);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Single(x => x > 0);")]),
        E("M:System.Linq.Enumerable.FirstOrDefault``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).FirstOrDefault();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.FirstOrDefault();")]),
        E("M:System.Linq.Enumerable.FirstOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).FirstOrDefault(x => x > 0);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.FirstOrDefault(x => x > 0);")]),
        E("M:System.Linq.Enumerable.LastOrDefault``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).LastOrDefault();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.LastOrDefault();")]),
        E("M:System.Linq.Enumerable.LastOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).LastOrDefault(x => x > 0);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.LastOrDefault(x => x > 0);")]),
        E("M:System.Linq.Enumerable.SingleOrDefault``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList.Create(1, 2).SingleOrDefault();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.SingleOrDefault();")]),
        E("M:System.Linq.Enumerable.SingleOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList.Create(1, 2).SingleOrDefault(x => x > 0);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.SingleOrDefault(x => x > 0);")]),
        E("M:System.Linq.Enumerable.ElementAt``1(System.Collections.Generic.IEnumerable{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Aoore, Bounds, "_ = ImmutableList.Create(1).ElementAt(1);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.ElementAt(0);")]),
        E("M:System.Linq.Enumerable.ElementAtOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).ElementAtOrDefault(0);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.ElementAtOrDefault(0);")]),
        E("M:System.Linq.Enumerable.Take``1(System.Collections.Generic.IEnumerable{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Take(1).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Take(1).Count();")]),
        E("M:System.Linq.Enumerable.Skip``1(System.Collections.Generic.IEnumerable{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Skip(1).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Skip(1).Count();")]),
        E("M:System.Linq.Enumerable.Concat``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ImmutableList.Create(1).Concat(a).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Concat(ImmutableList<int>.Empty).Count();")]),
        E("M:System.Linq.Enumerable.Append``1(System.Collections.Generic.IEnumerable{``0},``0)", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Append(1).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Append(1).Count();")]),
        E("M:System.Linq.Enumerable.Prepend``1(System.Collections.Generic.IEnumerable{``0},``0)", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Prepend(1).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Prepend(1).Count();")]),
        E("M:System.Linq.Enumerable.Reverse``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Reverse().Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = ((IEnumerable<int>)s).Reverse().Count();")]),
        E("M:System.Linq.Enumerable.Distinct``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Distinct().Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Distinct().Count();")]),
        E("M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).OrderBy(x => x).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => x).Count();")]),
        E("M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})", BclModel.LinqQuery, gate: BclTrust.OrdinalComparerGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).OrderBy(x => \"a\", StringComparer.Ordinal).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => \"a\", StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).OrderByDescending(x => x).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderByDescending(x => x).Count();")]),
        E("M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})", BclModel.LinqQuery, gate: BclTrust.OrdinalComparerGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).OrderByDescending(x => \"a\", StringComparer.Ordinal).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderByDescending(x => \"a\", StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, gate: BclTrust.ThenByGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => x).ThenBy(x => x).Count();")]),
        E("M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})", BclModel.LinqQuery, gate: BclTrust.ThenByOrdinalGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => x).ThenBy(x => \"a\", StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1})", BclModel.LinqQuery, gate: BclTrust.ThenByGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => x).ThenByDescending(x => x).Count();")]),
        E("M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1})", BclModel.LinqQuery, gate: BclTrust.ThenByOrdinalGate, throws: [
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderBy(x => x).ThenByDescending(x => \"a\", StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Order().Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Order().Count();")]),
        E("M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).OrderDescending().Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.OrderDescending().Count();")]),
        E("M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})", BclModel.LinqQuery, gate: BclTrust.OrdinalComparerGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<string>); _ = ((IEnumerable<string>)a).Order(StringComparer.Ordinal).Count();"),
            T(Ane, Pre, "ImmutableList<string>? s = null; _ = s.Order(StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0})", BclModel.LinqQuery, gate: BclTrust.OrdinalComparerGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<string>); _ = ((IEnumerable<string>)a).OrderDescending(StringComparer.Ordinal).Count();"),
            T(Ane, Pre, "ImmutableList<string>? s = null; _ = s.OrderDescending(StringComparer.Ordinal).Count();")]),
        E("M:System.Linq.Enumerable.Zip``2(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``1})", BclModel.LinqQuery, gate: BclTrust.CollectionArgumentGate, throws: [
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = ((IEnumerable<int>)a).Zip(ImmutableList.Create(1)).Count();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Zip(ImmutableList<int>.Empty).Count();")]),
        E("M:System.Linq.Enumerable.Sum(System.Collections.Generic.IEnumerable{System.Int32})", BclModel.LinqQuery, throws: [
            T(Ovf, Over, "_ = ImmutableList.Create(int.MaxValue, 1).Sum();"),
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = a.Sum();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Sum();")]),
        E("M:System.Linq.Enumerable.Sum``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32})", BclModel.LinqQuery, throws: [
            T(Ovf, Over, "_ = ImmutableList.Create(int.MaxValue, 1).Sum(x => x);"),
            T(Ioe, Bounds, "var a = default(ImmutableArray<int>); _ = a.Sum(x => x);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Sum(x => x);")]),
        E("M:System.Linq.Enumerable.Min(System.Collections.Generic.IEnumerable{System.Int32})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Min();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Min();")]),
        E("M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Min(x => x);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Min(x => x);")]),
        E("M:System.Linq.Enumerable.Max(System.Collections.Generic.IEnumerable{System.Int32})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Max();"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Max();")]),
        E("M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<int>.Empty.Max(x => x);"),
            T(Ane, Pre, "ImmutableList<int>? s = null; _ = s.Max(x => x);")]),
        E("M:System.Linq.Enumerable.Sum(System.Collections.Generic.IEnumerable{System.Int64})", BclModel.LinqQuery, throws: [
            T(Ovf, Over, "_ = ImmutableList.Create(long.MaxValue, 1L).Sum();"),
            T(Ioe, Bounds, "var a = default(ImmutableArray<long>); _ = a.Sum();"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Sum();")]),
        E("M:System.Linq.Enumerable.Sum``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64})", BclModel.LinqQuery, throws: [
            T(Ovf, Over, "_ = ImmutableList.Create(long.MaxValue, 1L).Sum(x => x);"),
            T(Ioe, Bounds, "var a = default(ImmutableArray<long>); _ = a.Sum(x => x);"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Sum(x => x);")]),
        E("M:System.Linq.Enumerable.Min(System.Collections.Generic.IEnumerable{System.Int64})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<long>.Empty.Min();"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Min();")]),
        E("M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<long>.Empty.Min(x => x);"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Min(x => x);")]),
        E("M:System.Linq.Enumerable.Max(System.Collections.Generic.IEnumerable{System.Int64})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<long>.Empty.Max();"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Max();")]),
        E("M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<long>.Empty.Max(x => x);"),
            T(Ane, Pre, "ImmutableList<long>? s = null; _ = s.Max(x => x);")]),
        E("M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<char>.Empty.Min();"),
            T(Ane, Pre, "ImmutableList<char>? s = null; _ = s.Min();")]),
        E("M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableList<char>.Empty.Max();"),
            T(Ane, Pre, "ImmutableList<char>? s = null; _ = s.Max();")]),
        E("M:System.Linq.ImmutableArrayExtensions.First``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray<int>.Empty.First();"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.First();")]),
        E("M:System.Linq.ImmutableArrayExtensions.First``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray.Create(1).First(x => x > 1);"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.First(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.Last``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray<int>.Empty.Last();"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Last();")]),
        E("M:System.Linq.ImmutableArrayExtensions.Last``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray.Create(1).Last(x => x > 1);"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Last(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.Single``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray<int>.Empty.Single();"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Single();")]),
        E("M:System.Linq.ImmutableArrayExtensions.Single``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray.Create(1).Single(x => x > 1);"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.Single(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.FirstOrDefault``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.FirstOrDefault();")]),
        E("M:System.Linq.ImmutableArrayExtensions.FirstOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.FirstOrDefault(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.LastOrDefault``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.LastOrDefault();")]),
        E("M:System.Linq.ImmutableArrayExtensions.LastOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.LastOrDefault(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.SingleOrDefault``1(System.Collections.Immutable.ImmutableArray{``0})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray.Create(1, 2).SingleOrDefault();"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.SingleOrDefault();")]),
        E("M:System.Linq.ImmutableArrayExtensions.SingleOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean})", BclModel.LinqQuery, throws: [
            T(Ioe, Bounds, "_ = ImmutableArray.Create(1, 2).SingleOrDefault(x => x > 0);"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.SingleOrDefault(x => x > 0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.ElementAt``1(System.Collections.Immutable.ImmutableArray{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Ioor, Bounds, "_ = ImmutableArray.Create(1).ElementAt(1);"),
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.ElementAt(0);")]),
        E("M:System.Linq.ImmutableArrayExtensions.ElementAtOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Int32)", BclModel.LinqQuery, throws: [
            T(Nre, Bounds, "var a = default(ImmutableArray<int>); _ = a.ElementAtOrDefault(0);")]),
    ]);

    // ReadOnlySpan<T>, ReadOnlyMemory<T>, System.Index and System.Range (#203). A span is a pure immutable sequence: Span<T> is banned (VER002), so
    // nothing aliases it or changes it. A span or memory of char is a string that is never null. The same facts hold on .NET 8 to 11.
    private static BclEntry[] AreaSpans() => Area("Spans, Index and Range",
    [
        E("P:System.ReadOnlySpan`1.Length", BclModel.SpanMember),
        E("P:System.ReadOnlySpan`1.IsEmpty", BclModel.SpanMember),
        E("P:System.ReadOnlySpan`1.Item(System.Int32)", BclModel.SpanMember, throws: [
            T(Ioor, Bounds, "ReadOnlySpan<int> s = default; _ = s[0];")]),
        E("M:System.ReadOnlySpan`1.Slice(System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "ReadOnlySpan<int> s = default; _ = s.Slice(1);")]),
        E("M:System.ReadOnlySpan`1.Slice(System.Int32,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "ReadOnlySpan<int> s = default; _ = s.Slice(0, 1);")]),
        E("P:System.ReadOnlyMemory`1.Length", BclModel.SpanMember),
        E("P:System.ReadOnlyMemory`1.IsEmpty", BclModel.SpanMember),
        E("P:System.ReadOnlyMemory`1.Span", BclModel.SpanMember),
        E("M:System.ReadOnlyMemory`1.Slice(System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "ReadOnlyMemory<int> m = default; _ = m.Slice(1);")]),
        E("M:System.ReadOnlyMemory`1.Slice(System.Int32,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "ReadOnlyMemory<int> m = default; _ = m.Slice(0, 1);")]),
        E("M:System.Collections.Immutable.ImmutableArray`1.AsSpan", BclModel.SpanMember),
        E("M:System.Collections.Immutable.ImmutableArray`1.AsMemory", BclModel.SpanMember),

        E("M:System.Index.op_Implicit(System.Int32)~System.Index", BclModel.IndexRangeMember, throws: [
            T(Aoore, Pre, "int k = -1; Index i = k; _ = i;")]),
        E("M:System.Index.FromStart(System.Int32)", BclModel.IndexRangeMember, throws: [
            T(Aoore, Pre, "int k = -1; _ = Index.FromStart(k);")]),
        E("M:System.Index.FromEnd(System.Int32)", BclModel.IndexRangeMember, throws: [
            T(Aoore, Pre, "int k = -1; _ = Index.FromEnd(k);")]),
        E("P:System.Index.Start", BclModel.IndexRangeMember),
        E("P:System.Index.End", BclModel.IndexRangeMember),
        E("P:System.Index.IsFromEnd", BclModel.IndexRangeMember),
        E("P:System.Index.Value", BclModel.IndexRangeMember),
        E("M:System.Index.GetOffset(System.Int32)", BclModel.IndexRangeMember),
        E("P:System.Range.Start", BclModel.IndexRangeMember),
        E("P:System.Range.End", BclModel.IndexRangeMember),
        E("P:System.Range.All", BclModel.IndexRangeMember),
        // Both compare their ints: an Index its value (^n is ~n), a Range its two Index values.
        E("M:System.Index.Equals(System.Index)", BclModel.StructEquality),
        E("M:System.Range.Equals(System.Range)", BclModel.StructEquality),
    ]);
}
