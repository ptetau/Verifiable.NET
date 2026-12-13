using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// ReadOnlySpan<T>, ReadOnlyMemory<T>, System.Index and System.Range (#203).
//
// A span or a memory is a pure immutable sequence: its length and its items. Span<T> is banned (VER002), so nothing aliases a span or
// changes the items under it. A ReadOnlySpan<char> and a ReadOnlyMemory<char> are strings that are never null (the span of a null
// string is empty, as is default); the other element types use the sequence sort of an ImmutableList, without the identity (== on a
// span or a memory is refused).
//
// System.Index is one Int: n from the start is n, ^n is ~n (-n - 1), as the struct stores it, so default(Index) is 0. System.Range is
// a pair of them. The compiler gives a type that has a Length (or Count) and an int indexer the Index indexer s[^k] (it reads
// s[s.Length - k]), and a type with a Length and a Slice(int, int) the range indexer s[a..b] (it reads s.Slice(a, b - a)); a string's
// range is Substring. An IImplicitIndexerReferenceOperation is that call, and is lowered here from the length and the offsets, with
// the bounds the member checks: an index in 0..Length-1, a range with 0 <= start <= end <= Length. The member the compiler calls
// (the indexer, Slice or Substring) and the length must be listed in the manifest, as for a call written out.

internal sealed partial class CfgSsaLowerer
{
    private ITypeSymbol IntSortType => _compilation.GetSpecialType(SpecialType.System_UInt32);

    /// <summary>The text of a value that is a string, or a span or memory of char (a string that is never null).</summary>
    private static bool IsText(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String || SmtTypeSystem.IsCharSpanOrMemory(type);

    /// <summary>An int-typed value from an Int term that is within the range of an int.</summary>
    private SmtTypedTerm IntFromInt(string intTerm)
    {
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        return new SmtTypedTerm(_types.GetSort(intType) == "(_ BitVec 32)" ? $"((_ int2bv 32) {intTerm})" : intTerm, intType);
    }

    /// <summary>The length of a string, span or memory, as an Int term. A string must be non-null, which the caller has proved.</summary>
    private string SequenceLength(SmtTypedTerm value)
    {
        if (IsText(value.Type)) return $"(str.len (str-text {value.Term}))";
        if (_types.TryGetSequenceInfo(value.Type, out _, out var id, out _, out _)) return $"(seq_count_{id} {value.Term})";
        throw new ContractLoweringException($"The length of a '{value.Type.Name}' is not modelled.");
    }

    /// <summary>The item at <paramref name="index"/> of a string, span or memory (a char as its code unit); unknown outside its bounds (the caller has proved them).</summary>
    private SmtTypedTerm SequenceItem(SmtTypedTerm value, string index, string inBounds)
    {
        if (IsText(value.Type))
        {
            // Out of range (a path where the call throws) the value is 0, not str.at's -1: a char is in 0..65535 on every path.
            return new SmtTypedTerm($"(ite {inBounds} (str.to_code (str.at (str-text {value.Term}) {index})) 0)", _compilation.GetSpecialType(SpecialType.System_Char));
        }

        _types.TryGetSequenceInfo(value.Type, out _, out var id, out var elem, out _);
        return new SmtTypedTerm($"(select (seq_elems_{id} {value.Term}) {index})", elem!);
    }

    /// <summary>The items <paramref name="start"/> up to <paramref name="start"/> + <paramref name="count"/> of a string, span or memory, as a value of <paramref name="resultType"/>.</summary>
    private SmtTypedTerm SequenceSlice(SmtTypedTerm value, string start, string count, ITypeSymbol resultType)
    {
        if (IsText(value.Type))
        {
            if (!IsText(resultType)) throw new ContractLoweringException($"A slice of a '{value.Type.Name}' is a '{resultType.Name}', which is not modelled.");
            return new SmtTypedTerm($"(str-val (str.substr (str-text {value.Term}) {start} {count}))", resultType);
        }

        _types.TryGetSequenceInfo(value.Type, out _, out var id, out _, out var isImmArr);
        if (!_types.TryGetSequenceInfo(resultType, out var toSort, out _, out _, out var toImmArr))
        {
            throw new ContractLoweringException($"A slice of a '{value.Type.Name}' is a '{resultType.Name}', which is not modelled.");
        }

        var k = $"__ver_slc_{++_quantifierCounter}";
        var elems = $"(lambda (({k} Int)) (select (seq_elems_{id} {value.Term}) (+ {k} {start})))";
        var built = new SmtTypedTerm(_types.BuildSequenceTerm(toSort, elems, count, toImmArr, identity: toImmArr ? null : NewCollectionIdentity()), resultType);
        var bound = BindSsaValue("seqSlice", built);
        if (_trustedContainers.Contains(value.Term)) _trustedContainers.Add(bound.Term);
        return bound;
    }

    /// <summary>The same items as <paramref name="value"/> (a sequence, string, span or memory) as a value of <paramref name="resultType"/>, with <paramref name="count"/> if given.</summary>
    private SmtTypedTerm ReinterpretSequence(SmtTypedTerm value, ITypeSymbol resultType, string? count = null)
    {
        if (IsText(value.Type))
        {
            return new SmtTypedTerm(value.Term, resultType);
        }

        _types.TryGetSequenceInfo(value.Type, out _, out var id, out var sourceElement, out _);
        if (!_types.TryGetSequenceInfo(resultType, out var toSort, out _, out _, out var toImmArr))
        {
            throw new ContractLoweringException($"A '{value.Type.Name}' as a '{resultType.Name}' is not modelled.");
        }

        // The same items, so an item is not null only where the value's own element type says so (#347): the span of an
        // ImmutableArray<Square?> stored in an ImmutableArray<Square> is a ReadOnlySpan<Square?>.
        resultType = resultType is INamedTypeSymbol { TypeArguments.Length: 1 } sequence && sourceElement is not null
            ? _translator.PartsAsKnown(sequence.OriginalDefinition.Construct([sourceElement], [sourceElement.NullableAnnotation]), resultType)
            : _translator.PartsAsKnown(value.Type, resultType);

        var built = new SmtTypedTerm(_types.BuildSequenceTerm(toSort, $"(seq_elems_{id} {value.Term})", count ?? $"(seq_count_{id} {value.Term})", toImmArr,
            identity: toImmArr ? null : NewCollectionIdentity()), resultType);
        var bound = BindSsaValue("seqAs", built);
        if (_trustedContainers.Contains(value.Term)) _trustedContainers.Add(bound.Term);
        return bound;
    }

    /// <summary>The text of a string argument as an SMT String: the empty string for null (<c>AsSpan</c> and <c>AsMemory</c> of a null string are empty).</summary>
    private static string TextOrEmpty(SmtTypedTerm value) =>
        value.Type.SpecialType == SpecialType.System_String ? $"(ite (= {value.Term} str-null) \"\" (str-text {value.Term}))" : $"(str-text {value.Term})";

    /// <summary>Members of a span or memory, of <c>ImmutableArray&lt;T&gt;.AsSpan()</c> and <c>AsMemory()</c>, and <c>string.AsSpan</c> and <c>AsMemory</c>.</summary>
    internal bool LowerSpanMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.SpanMember);
        result = default!;
        var sym = site.Member ?? site.Invocation?.TargetMethod;
        if (sym is null)
        {
            return false;
        }

        var gamma = site.Gamma;
        var loc = site.Location;
        var checks = ChecksThrowingOperations(site.EmitObligations);
        var what = site.Syntax.Length > 0 ? site.Syntax : site.Invocation?.Syntax.ToString() ?? sym.Name;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        void Require(string description, string goal)
        {
            if (checks) EmitSafetyObligation("CollectionBounds", $"{description} for '{what}'", loc, gamma, goal);
        }

        // string.AsSpan and AsMemory: the text of the string argument, null being empty.
        if (sym.ContainingType?.Name == "MemoryExtensions")
        {
            var text = site.Arguments[0];
            var raw = TextOrEmpty(text);
            var length = $"(str.len {raw})";
            var resultType = ((IMethodSymbol)sym).ReturnType;
            if (site.Arguments.Count == 1)
            {
                result = new SmtTypedTerm($"(str-val {raw})", resultType);
                return true;
            }

            var start = _translator.IntTermForIndex(ShareTerm("start", site.Arguments[1]));
            if (site.Arguments.Count == 2)
            {
                Require("Start within 0..Length", $"(and (<= 0 {start}) (<= {start} {length}))");
                result = new SmtTypedTerm($"(str-val (str.substr {raw} {start} (- {length} {start})))", resultType);
                return true;
            }

            var count = _translator.IntTermForIndex(ShareTerm("length", site.Arguments[2]));
            Require("Range within the string", $"(and (<= 0 {start}) (<= 0 {count}) (<= (+ {start} {count}) {length}))");
            result = new SmtTypedTerm($"(str-val (str.substr {raw} {start} {count}))", resultType);
            return true;
        }

        var recv = site.Receiver!;
        switch (sym is IPropertySymbol { IsIndexer: true } ? "Item" : sym.Name)
        {
            case "Length":
                result = SizeAsInt(SequenceLength(recv));
                return true;

            case "IsEmpty":
                result = new SmtTypedTerm($"(= {SequenceLength(recv)} 0)", boolType);
                return true;

            case "Item" when site.Arguments.Count == 1:
            {
                recv = ShareTerm("span", recv);
                var idx = _translator.IntTermForIndex(ShareTerm("index", site.Arguments[0]));
                var inBounds = $"(and (<= 0 {idx}) (< {idx} {SequenceLength(recv)}))";
                Require("Span index within bounds", inBounds);
                var item = SequenceItem(recv, idx, inBounds);
                if (!IsText(recv.Type)) EmitElementAssumptionsIfTrusted(recv, inBounds, item, loc);
                result = item;
                return true;
            }

            case "Slice" when site.Arguments.Count is 1 or 2:
            {
                recv = ShareTerm("span", recv);
                var length = SequenceLength(recv);
                var start = _translator.IntTermForIndex(ShareTerm("start", site.Arguments[0]));
                string count;
                if (site.Arguments.Count == 1)
                {
                    Require("Slice start within 0..Length", $"(and (<= 0 {start}) (<= {start} {length}))");
                    count = $"(- {length} {start})";
                }
                else
                {
                    count = _translator.IntTermForIndex(ShareTerm("length", site.Arguments[1]));
                    Require("Slice range within the sequence", $"(and (<= 0 {start}) (<= 0 {count}) (<= (+ {start} {count}) {length}))");
                }

                result = SequenceSlice(recv, start, count, recv.Type);
                return true;
            }

            case "Span" when sym is IPropertySymbol spanProp:
                result = ReinterpretSequence(recv, spanProp.Type);
                return true;

            case "AsSpan" or "AsMemory" when sym is IMethodSymbol asMethod && site.Arguments.Count == 0:
            {
                // A default ImmutableArray gives an empty span: AsSpan reads nothing of it (it does not throw as Length does).
                _types.TryGetSequenceInfo(recv.Type, out _, out var arrId, out _, out _);
                result = ReinterpretSequence(recv, asMethod.ReturnType, $"(ite (seq_is_default_{arrId} {recv.Term}) 0 (seq_count_{arrId} {recv.Term}))");
                return true;
            }

        }

        return false;
    }

    // ---- Index and Range

    /// <summary>The encoded value of <c>^k</c> (<c>~k</c>), with the obligation that <c>k</c> is not negative (the Index constructor throws).</summary>
    private SmtTypedTerm LowerHat(IUnaryOperation un, SmtTypedTerm operand, string gamma, bool emitObligations)
    {
        if (!SmtTypeSystem.IsIndexType(un.Type) || operand.Type.SpecialType != SpecialType.System_Int32)
        {
            throw new ContractLoweringException($"The expression '{un.Syntax}' is not modelled: only ^ on an int is.");
        }

        var k = _translator.IntTermForIndex(ShareTerm("hat", operand));
        if (ChecksThrowingOperations(emitObligations))
        {
            EmitSafetyObligation("Precondition", $"The value after ^ must not be negative in '{un.Syntax}'", un.Syntax.GetLocation(), gamma, $"(>= {k} 0)",
                "^k throws ArgumentOutOfRangeException when k is negative.");
        }

        return new SmtTypedTerm($"(- (- {k}) 1)", un.Type!);
    }

    /// <summary>A range value <c>a..b</c>: its two encoded indexes; a missing start is the start (0), a missing end is ^0.</summary>
    private SmtTypedTerm LowerRangeOperation(IRangeOperation range, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (range.IsLifted || !SmtTypeSystem.IsRangeType(range.Type))
        {
            throw new ContractLoweringException($"The range '{range.Syntax}' is not modelled: only one of two Index values is.");
        }

        string End(IOperation? op, string missing)
        {
            if (op is null) return missing;
            var v = LowerExpression(op, gamma, env, emitObligations, inlineDepth);
            if (!SmtTypeSystem.IsIndexType(v.Type)) throw new ContractLoweringException($"The range '{range.Syntax}' is not modelled: its ends must be Index values.");
            return v.Term;
        }

        var start = End(range.LeftOperand, "0");
        var end = End(range.RightOperand, "(- 1)");
        return new SmtTypedTerm($"(mk-VerRange {start} {end})", range.Type!);
    }

    /// <summary>The members of <c>System.Index</c> and <c>System.Range</c>.</summary>
    internal bool LowerIndexRangeMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.IndexRangeMember);
        result = default!;
        var gamma = site.Gamma;
        var loc = site.Location;
        var checks = ChecksThrowingOperations(site.EmitObligations);
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var indexType = _compilation.GetTypeByMetadataName("System.Index");
        var rangeType = _compilation.GetTypeByMetadataName("System.Range");

        void NotNegative(string term, string what)
        {
            if (checks)
            {
                EmitSafetyObligation("Precondition", $"The value must not be negative for '{what}'", loc, gamma, $"(>= {term} 0)",
                    "Index construction throws ArgumentOutOfRangeException when the value is negative.");
            }
        }

        // The implicit conversion int to Index.
        if (site.Operand is { } operand)
        {
            var v = _translator.IntTermForIndex(ShareTerm("index", operand));
            NotNegative(v, site.Syntax);
            result = new SmtTypedTerm(v, site.Target ?? indexType!);
            return true;
        }

        var sym = site.Member ?? site.Invocation?.TargetMethod;
        if (sym is null)
        {
            return false;
        }

        switch (sym.ContainingType.Name, sym.Name)
        {
            case ("Index", "FromStart") when site.Arguments.Count == 1:
            {
                var v = _translator.IntTermForIndex(ShareTerm("index", site.Arguments[0]));
                NotNegative(v, $"Index.FromStart({v})");
                result = new SmtTypedTerm(v, indexType!);
                return true;
            }

            case ("Index", "FromEnd") when site.Arguments.Count == 1:
            {
                var v = _translator.IntTermForIndex(ShareTerm("index", site.Arguments[0]));
                NotNegative(v, $"Index.FromEnd({v})");
                result = new SmtTypedTerm($"(- (- {v}) 1)", indexType!);
                return true;
            }

            case ("Index", "Start") when site.Receiver is null:
                result = new SmtTypedTerm("0", indexType!);
                return true;

            case ("Index", "End") when site.Receiver is null:
                result = new SmtTypedTerm("(- 1)", indexType!);
                return true;

            case ("Index", "IsFromEnd") when site.Receiver is { } recv:
                result = new SmtTypedTerm($"(< {recv.Term} 0)", boolType);
                return true;

            case ("Index", "Value") when site.Receiver is { } recv:
                result = SizeAsInt($"(ite (< {recv.Term} 0) (- (- {recv.Term}) 1) {recv.Term})");
                return true;

            case ("Index", "GetOffset") when site.Receiver is { } recv && site.Arguments.Count == 1:
            {
                // The value, or for an index from the end the CLR's unchecked _value + length + 1. length is any int (negative too), and _value is
                // in int.MinValue..-1 there, so the sum is in -2^32..2^31-1 and wraps to 32 bits when it is below int.MinValue. In [CheckedArithmetic]
                // IntFromInt's int2bv wraps it as well (the BCL itself is unchecked).
                var length = _translator.IntTermForIndex(ShareTerm("length", site.Arguments[0]));
                var fromEnd = $"(+ {length} {recv.Term} 1)";
                result = IntFromInt($"(ite (< {recv.Term} 0) (ite (< {fromEnd} (- 2147483648)) (+ {fromEnd} 4294967296) {fromEnd}) {recv.Term})");
                return true;
            }

            case ("Range", "Start") when site.Receiver is { } recv:
                result = new SmtTypedTerm($"(rng_start {recv.Term})", indexType!);
                return true;

            case ("Range", "End") when site.Receiver is { } recv:
                result = new SmtTypedTerm($"(rng_end {recv.Term})", indexType!);
                return true;

            case ("Range", "All") when site.Receiver is null:
                result = new SmtTypedTerm("(mk-VerRange 0 (- 1))", rangeType!);
                return true;
        }

        return false;
    }

    // ---- s[^k], s[a..b]

    /// <summary>The offset in a sequence of length <paramref name="length"/> that an Index operand stands for.</summary>
    private string IndexOffset(IOperation operand, string length, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var op = operand;
        while (op is IParenthesizedOperation paren) op = paren.Operand;

        // ^k reads length - k: the compiler does not build the Index, so the bounds below are the only check (k < 0 puts the offset beyond the length).
        if (op is IUnaryOperation { OperatorKind: UnaryOperatorKind.Hat } hat && SmtTypeSystem.IsIndexType(hat.Type) && hat.Operand.Type?.SpecialType == SpecialType.System_Int32)
        {
            var k = _translator.IntTermForIndex(ShareTerm("hat", LowerExpression(hat.Operand, gamma, env, emitObligations, inlineDepth)));
            return $"(- {length} {k})";
        }

        // An int converted to an Index is that offset: a negative one is out of the bounds below, as the Index conversion throws.
        if (op is IConversionOperation { Conversion.IsUserDefined: true, Operand.Type.SpecialType: SpecialType.System_Int32 } conv && SmtTypeSystem.IsIndexType(conv.Type) &&
            BclManifest.Find(conv.OperatorMethod!) is { Model: BclModel.IndexRangeMember })
        {
            return _translator.IntTermForIndex(ShareTerm("index", LowerExpression(conv.Operand, gamma, env, emitObligations, inlineDepth)));
        }

        var value = ShareTerm("index", LowerExpression(op, gamma, env, emitObligations, inlineDepth));
        if (!SmtTypeSystem.IsIndexType(value.Type))
        {
            throw new ContractLoweringException($"The index '{operand.Syntax}' is not modelled: it must be an Index value.");
        }

        return IndexOffsetOf(value.Term, length);
    }

    private static string IndexOffsetOf(string encoded, string length) => $"(ite (< {encoded} 0) (+ {length} {encoded} 1) {encoded})";

    /// <summary><c>s[i]</c> with an Index <c>i</c>, and <c>s[r]</c> with a Range <c>r</c>, on a string, an ImmutableArray or ImmutableList, or a span or memory.</summary>
    private SmtTypedTerm LowerImplicitIndexer(IImplicitIndexerReferenceOperation op, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var what = op.Syntax.ToString();
        var loc = op.Syntax.GetLocation();
        var checks = ChecksThrowingOperations(emitObligations);

        // The members the compiler calls must be modelled: the length, and the indexer, Slice or Substring.
        if (op.LengthSymbol is null || op.IndexerSymbol is null ||
            BclManifest.Find(op.LengthSymbol) is null || BclManifest.Find(op.IndexerSymbol) is null)
        {
            throw new ContractLoweringException(
                $"'{what}' is not modelled: it calls '{op.IndexerSymbol?.ToDisplayString()}' of '{op.Instance.Type?.ToDisplayString()}', which is not a modelled member. Indexing with ^ or a range works on a string, ImmutableArray<T>, ImmutableList<T>, ReadOnlySpan<T> and ReadOnlyMemory<T>.");
        }

        var recv = LowerExpression(op.Instance, gamma, env, emitObligations, inlineDepth);
        recv = _translator.UnwrapRefinedIfApplicable(recv);
        if (recv.Type.SpecialType == SpecialType.System_String)
        {
            if (checks) EmitStringNonNullObligation(recv, $"Receiver must be non-null for '{what}'", loc, gamma);
        }
        else if (_types.TryGetSequenceInfo(recv.Type, out _, out _, out _, out var isImmArr))
        {
            if (isImmArr)
            {
                if (checks) EmitImmutableArrayNonDefaultObligation(recv, $"ImmutableArray must not be default for '{what}'", loc, gamma);
            }
            else
            {
                CheckReceiverNotNull(recv, op.Instance, op.Syntax, "Index", gamma, emitObligations);
            }
        }
        else if (!IsText(recv.Type))
        {
            throw new ContractLoweringException($"'{what}' is not modelled: '{recv.Type.Name}' has no model of its length and items.");
        }

        recv = ShareTerm("seq", recv);
        var length = SequenceLength(recv);

        if (SmtTypeSystem.IsIndexType(op.Argument.Type))
        {
            if (op.IndexerSymbol is not IPropertySymbol)
            {
                throw new ContractLoweringException($"'{what}' is not modelled.");
            }

            var offset = IndexOffset(op.Argument, length, gamma, env, emitObligations, inlineDepth);
            offset = _translator.IntTermForIndex(ShareTerm("offset", new SmtTypedTerm(offset, IntSortType)));
            var inBounds = $"(and (<= 0 {offset}) (< {offset} {length}))";
            if (checks)
            {
                EmitSafetyObligation("CollectionBounds", $"Index within bounds for '{what}'", loc, gamma, inBounds,
                    "An index from the start, or from the end (^k), must be in 0..Length-1.");
            }

            var item = SequenceItem(recv, offset, inBounds);
            if (!IsText(recv.Type)) EmitElementAssumptionsIfTrusted(recv, inBounds, item, loc);
            return item;
        }

        if (SmtTypeSystem.IsRangeType(op.Argument.Type))
        {
            if (op.IndexerSymbol is not IMethodSymbol slice)
            {
                throw new ContractLoweringException($"'{what}' is not modelled.");
            }

            string start;
            string end;
            var arg = op.Argument;
            while (arg is IParenthesizedOperation paren) arg = paren.Operand;
            if (arg is IRangeOperation range && !range.IsLifted)
            {
                start = range.LeftOperand is null ? "0" : IndexOffset(range.LeftOperand, length, gamma, env, emitObligations, inlineDepth);
                end = range.RightOperand is null ? length : IndexOffset(range.RightOperand, length, gamma, env, emitObligations, inlineDepth);
            }
            else
            {
                var r = ShareTerm("range", LowerExpression(arg, gamma, env, emitObligations, inlineDepth));
                start = IndexOffsetOf($"(rng_start {r.Term})", length);
                end = IndexOffsetOf($"(rng_end {r.Term})", length);
            }

            start = _translator.IntTermForIndex(ShareTerm("start", new SmtTypedTerm(start, IntSortType)));
            end = _translator.IntTermForIndex(ShareTerm("end", new SmtTypedTerm(end, IntSortType)));
            if (checks)
            {
                EmitSafetyObligation("CollectionBounds", $"Range within bounds for '{what}'", loc, gamma, $"(and (<= 0 {start}) (<= {start} {end}) (<= {end} {length}))",
                    "A range a..b must have 0 <= a <= b <= Length.");
            }

            return SequenceSlice(recv, start, $"(- {end} {start})", slice.ReturnType);
        }

        throw new ContractLoweringException($"'{what}' is not modelled: only an Index or a Range indexes a sequence this way.");
    }
}
