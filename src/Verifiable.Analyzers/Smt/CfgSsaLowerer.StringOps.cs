using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// The ordinal string operations of #201: Substring, IndexOf, LastIndexOf, ordinal Equals and Compare, Replace, the trims, the
// pads, Concat and the invariant casing. A string is a VerStr (str-null or str-val of a Z3 String whose characters are the
// UTF-16 code units), so ordinal operations are Z3's string operations on the code units:
// - str.substr, str.indexof, str.replace_all and str.++ are exact: str.indexof with an empty needle returns its start, as
//   IndexOf(""[, start], Ordinal) does, and str.replace_all replaces the leftmost occurrences without overlap, left to right, as
//   Replace does.
// - str.< orders by code unit, which is the order of CompareOrdinal; only the sign of CompareOrdinal is stated, because its
//   magnitude (a difference of code units or of lengths) is not specified.
// - LastIndexOf, the trims and the pads are fresh values pinned by an axiom that has exactly one solution.
// - ToUpperInvariant and ToLowerInvariant keep the length (they map each code unit, or each surrogate pair, to one of the same
//   width: checked on .NET 8 to 11 for every code unit and every pair) and map each ASCII code unit by the ASCII rule. A
//   non-ASCII code unit is left unknown: its mapping comes from Unicode tables, and can even be ASCII (U+212A to 'k').
// Every throw is an obligation: a null receiver or argument (Precondition), an index or count out of range (CollectionBounds),
// a negative width and an empty old value of Replace (Precondition), and a result longer than the longest string (Precondition,
// see CfgSsaLowerer.SizeLimits.cs, #272) for Concat, the pads and Replace(string, string).

internal sealed partial class CfgSsaLowerer
{
    private const string CompareOrdinalDecl = "(declare-fun ver-cmp-ord (VerStr VerStr) Int)";
    private readonly Dictionary<string, string> _stringOpResults = new(StringComparer.Ordinal);

    private bool TryLowerStringOperation(
        StringIntrinsicKind kind,
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        var loc = inv.Syntax.GetLocation();
        var syntax = inv.Syntax.ToString();
        var method = inv.TargetMethod;
        var ps = method.Parameters;
        var checks = ChecksThrowingOperations(emitObligations);
        var strType = _compilation.GetSpecialType(SpecialType.System_String);
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        SmtTypedTerm Arg(int k) => _translator.UnwrapRefinedIfApplicable(LowerExpression(GetOrderedArgOp(inv, k), gamma, env, emitObligations, inlineDepth));
        string IntArg(int k) => _translator.IntTermForIndex(ShareTerm("arg", Arg(k)));
        string CharArg(int k) => LowerCharAsSmtString(GetOrderedArgOp(inv, k), gamma, env, emitObligations, inlineDepth);
        bool IsChar(int k) => ps[k].Type.SpecialType == SpecialType.System_Char;
        void Require(string obligationKind, string what, string goal)
        {
            if (checks)
            {
                EmitSafetyObligation(obligationKind, $"{what} for '{syntax}'", loc, gamma, goal);
            }
        }

        string? receiverValue = null;
        string Receiver()
        {
            var recv = ShareTerm("str", _translator.UnwrapRefinedIfApplicable(recvTerm!));
            Require("Precondition", "Receiver must be non-null", $"(not (= {recv.Term} str-null))");
            receiverValue = recv.Term;
            return $"(str-text {recv.Term})";
        }

        string NonNullText(int k, string what)
        {
            var v = ShareTerm("str", Arg(k));
            Require("Precondition", what, $"(not (= {v.Term} str-null))");
            return $"(str-text {v.Term})";
        }

        switch (kind)
        {
            case StringIntrinsicKind.Substring:
            {
                var raw = Receiver();
                var start = IntArg(0);
                var len = $"(str.len {raw})";
                if (ps.Length == 1)
                {
                    Require("CollectionBounds", "Substring start within 0..Length", $"(and (<= 0 {start}) (<= {start} {len}))");
                    result = new SmtTypedTerm($"(str-val (str.substr {raw} {start} (- {len} {start})))", strType);
                    return true;
                }

                var count = IntArg(1);
                Require("CollectionBounds", "Substring range within the string", $"(and (<= 0 {start}) (<= 0 {count}) (<= (+ {start} {count}) {len}))");
                result = new SmtTypedTerm($"(str-val (str.substr {raw} {start} {count}))", strType);
                return true;
            }

            case StringIntrinsicKind.IndexOf:
            {
                var raw = Receiver();
                var code = IsChar(0) ? IntArg(0) : null;
                var needle = code is not null ? $"(str.from_code {code})" : NonNullText(0, "Value must be non-null");
                var len = $"(str.len {raw})";
                var ints = ps.Count(p => p.Type.SpecialType == SpecialType.System_Int32);
                if (ints == 0)
                {
                    AddIndexOfLemma(raw, needle, code, "0", loc);
                    result = Int32Result($"(str.indexof {raw} {needle} 0)", -1);
                    return true;
                }

                var start = IntArg(1);
                if (ints == 1)
                {
                    Require("CollectionBounds", "Start index within 0..Length", $"(and (<= 0 {start}) (<= {start} {len}))");
                    AddIndexOfLemma(raw, needle, code, start, loc);
                    result = Int32Result($"(str.indexof {raw} {needle} {start})", -1);
                    return true;
                }

                var count = IntArg(2);
                Require("CollectionBounds", "Search range within the string",
                    $"(and (<= 0 {start}) (<= {start} {len}) (<= 0 {count}) (<= (+ {start} {count}) {len}))");
                var window = $"(str.substr {raw} {start} {count})";
                AddIndexOfLemma(window, needle, code, "0", loc);
                var found = $"(str.indexof {window} {needle} 0)";
                result = Int32Result($"(ite (< {found} 0) (- 1) (+ {found} {start}))", -1);
                return true;
            }

            case StringIntrinsicKind.LastIndexOf:
            {
                var raw = Receiver();
                var code = IsChar(0) ? IntArg(0) : null;
                var needle = code is not null ? $"(str.from_code {code})" : NonNullText(0, "Value must be non-null");
                RefuseFreshValueInQuantifier(syntax);
                var r = FreshStringOpResult("lastidx", "Int", $"{raw}|{needle}", out var isNew);
                if (isNew)
                {
                    var len = $"(str.len {raw})";
                    var last =
                        $"(ite (str.contains {raw} {needle}) " +
                        $"(and (<= 0 {r}) (<= (+ {r} (str.len {needle})) {len}) (= (str.substr {raw} {r} (str.len {needle})) {needle}) " +
                        (code is null ? "" : $"(= (str.to_code (str.at {raw} {r})) {code}) ") +
                        $"(not (str.contains (str.substr {raw} (+ {r} 1) {len}) {needle}))) " +
                        $"(= {r} (- 1)))";
                    // LastIndexOf("") is the length (.NET 5 and later; probed on 8 to 11).
                    AddAssertion(IsChar(0) ? last : $"(ite (= {needle} \"\") (= {r} {len}) {last})", "StringAxiom", "string.LastIndexOf specification", loc);
                }

                result = Int32Result(r, -1);
                return true;
            }

            case StringIntrinsicKind.EqualsOrdinal:
            {
                var raw = Receiver();
                var other = ShareTerm("str", Arg(0));
                result = new SmtTypedTerm($"(and (not (= {other.Term} str-null)) (= {raw} (str-text {other.Term})))", boolType);
                return true;
            }

            case StringIntrinsicKind.StaticEquals:
            {
                var a = Arg(0);
                var b = Arg(1);
                result = new SmtTypedTerm($"(= {a.Term} {b.Term})", boolType);
                return true;
            }

            case StringIntrinsicKind.CompareOrdinal:
            {
                var a = ShareTerm("str", Arg(0)).Term;
                var b = ShareTerm("str", Arg(1)).Term;
                EnsureDeclaration(CompareOrdinalDecl);
                string Less(string x, string y) =>
                    $"(ite (= {x} str-null) (not (= {y} str-null)) (and (not (= {y} str-null)) (str.< (str-text {x}) (str-text {y}))))";
                // The magnitude is unknown but in 1..int.MaxValue (a difference of two code units or of two lengths).
                var u = $"(ver-cmp-ord {a} {b})";
                var magnitude = $"(ite (and (<= 1 {u}) (<= {u} 2147483647)) {u} 1)";
                result = Int32Result($"(ite (= {a} {b}) 0 (ite {Less(a, b)} (- {magnitude}) {magnitude}))", -int.MaxValue);
                return true;
            }

            case StringIntrinsicKind.Replace:
            {
                var raw = Receiver();
                if (IsChar(0))
                {
                    var from = CharArg(0);
                    var to = CharArg(1);
                    // Each code unit equal to the old char becomes the new one: as a fresh string of the same length, with
                    // that rule at each index, which Z3 reasons about far better than str.replace_all of one-char strings.
                    RefuseFreshValueInQuantifier(syntax);
                    var swapped = FreshStringOpResult("replchar", "String", $"{raw}|{from}|{to}", out var isNewSwap);
                    if (isNewSwap)
                    {
                        AddAssertion(
                            $"(and (= (str.len {swapped}) (str.len {raw})) (forall ((strop_i Int)) (! (=> (and (<= 0 strop_i) (< strop_i (str.len {raw}))) " +
                            $"(= (str.at {swapped} strop_i) (ite (= (str.at {raw} strop_i) {from}) {to} (str.at {raw} strop_i)))) " +
                            $":pattern ((str.at {swapped} strop_i)) :pattern ((str.at {raw} strop_i)))))",
                            "StringAxiom", "string.Replace(char, char) specification", loc);
                    }

                    result = new SmtTypedTerm($"(str-val {swapped})", strType);
                    return true;
                }

                var old = ShareTerm("str", Arg(0));
                var replacement = Arg(1);
                Require("Precondition", "The old value must be non-null", $"(not (= {old.Term} str-null))");
                Require("Precondition", "The old value must not be empty", $"(=> (not (= {old.Term} str-null)) (< 0 (str.len (str-text {old.Term}))))");
                var newText = TextOrEmptyIfNull(replacement.Term);
                var replaced = $"(str.replace_all {raw} (str-text {old.Term}) {newText})";
                // #272: a replacement no longer than the old value cannot grow the receiver. A longer one adds at most
                // (new - old) chars per occurrence, and there are at most Length occurrences of a non-empty old value; that bound is
                // linear arithmetic for constant values, where the length of str.replace_all is hard for Z3. A null or empty old
                // value throws before any string is built, and the two obligations above cover that, as the receiver's obligation
                // covers a null receiver (whose text is unconstrained, so Z3 would search it for a long string).
                var (lenRaw, lenOld, lenNew) = ($"(str.len {raw})", $"(str.len (str-text {old.Term}))", $"(str.len {newText})");
                RequireStringWithinLimit($"(str.len {replaced})", syntax, loc, gamma, emitObligations,
                    $"(or (= {receiverValue} str-null) (= {old.Term} str-null) (= {lenOld} 0) (<= {lenNew} {lenOld}) {StringLengthFits($"(+ {lenRaw} (* {lenRaw} (- {lenNew} {lenOld})))")})");
                // The same bounds as facts of str.replace_all itself, true for any values: a replacement no longer than the
                // pattern never grows the text, and a longer one adds (new - old) chars for each of at most Length non-overlapping
                // occurrences of a non-empty pattern. A later length bound then follows from arithmetic, where Z3 would otherwise
                // search for a long result.
                if (CanStateFactsAbout(replaced))
                {
                    AddAssertion(
                        $"(and (=> (<= {lenNew} {lenOld}) (<= (str.len {replaced}) {lenRaw})) " +
                        $"(=> (and (< 0 {lenOld}) (< {lenOld} {lenNew})) (<= (str.len {replaced}) (+ {lenRaw} (* {lenRaw} (- {lenNew} {lenOld}))))))",
                        "StringAxiom", "a replacement grows its text by at most (new - old) chars per char", loc);
                }
                result = new SmtTypedTerm($"(str-val {replaced})", strType);
                return true;
            }

            case StringIntrinsicKind.TrimChar:
            case StringIntrinsicKind.TrimStart:
            case StringIntrinsicKind.TrimEnd:
            {
                var raw = Receiver();
                string set;
                if (ps.Length == 1)
                {
                    set = $"(str.to_re {CharArg(0)})";
                }
                else
                {
                    EnsureWhitespaceRegexDeclared();
                    set = "ver-ws-char";
                }

                RefuseFreshValueInQuantifier(syntax);
                result = new SmtTypedTerm($"(str-val {TrimmedText(kind, raw, set, loc)})", strType);
                return true;
            }

            case StringIntrinsicKind.PadLeft:
            case StringIntrinsicKind.PadRight:
            {
                var raw = Receiver();
                var width = IntArg(0);
                var padChar = ps.Length == 2 ? CharArg(1) : "\" \"";
                Require("Precondition", "The total width must not be negative", $"(<= 0 {width})");
                // The result is max(Length, width) chars and the receiver is a string, so the call throws OutOfMemoryException
                // exactly when the width is past the longest string (#272).
                RequireStringWithinLimit(width, syntax, loc, gamma, emitObligations);
                RefuseFreshValueInQuantifier(syntax);
                var pad = FreshStringOpResult("pad", "String", $"{raw}|{width}|{padChar}", out var isNew);
                if (isNew)
                {
                    // Where the width is past the limit the call throws, and the pad is empty: a pad that long is never built, and
                    // Z3 could not build it either.
                    var len = $"(str.len {raw})";
                    AddAssertion($"(ite {StringLengthFits(width)} (and (str.in_re {pad} (re.* (str.to_re {padChar}))) (= (str.len {pad}) (ite (< {len} {width}) (- {width} {len}) 0))) (= {pad} \"\"))",
                        "StringAxiom", "string padding specification", loc);
                }

                result = new SmtTypedTerm(kind == StringIntrinsicKind.PadLeft ? $"(str-val (str.++ {pad} {raw}))" : $"(str-val (str.++ {raw} {pad}))", strType);
                return true;
            }

            case StringIntrinsicKind.Concat:
            {
                var parts = new List<string>();
                if (ps.Length == 1)
                {
                    if (!TryExtractBoundedJoinElements(GetOrderedArgOp(inv, 0), out var elemOps, out var err))
                    {
                        throw new ContractLoweringException(err ?? "string.Concat requires the strings to be written out at the call.");
                    }

                    if (elemOps.Count > StringIntrinsics.MaxBoundedJoinElements)
                    {
                        throw new ContractLoweringException($"string.Concat with {elemOps.Count} strings exceeds the bounded limit of {StringIntrinsics.MaxBoundedJoinElements}.");
                    }

                    parts.AddRange(elemOps.Select(e => TextOrEmptyIfNull(_translator.UnwrapRefinedIfApplicable(LowerExpression(e, gamma, env, emitObligations, inlineDepth)).Term)));
                }
                else
                {
                    for (var k = 0; k < ps.Length; k++)
                    {
                        parts.Add(TextOrEmptyIfNull(Arg(k).Term));
                    }
                }

                var text = parts.Count switch { 0 => "\"\"", 1 => parts[0], _ => $"(str.++ {string.Join(" ", parts)})" };
                if (parts.Count > 1)
                {
                    RequireStringWithinLimit($"(str.len {text})", syntax, loc, gamma, emitObligations);
                }

                result = new SmtTypedTerm($"(str-val {text})", strType);
                return true;
            }

            case StringIntrinsicKind.ToUpperInvariant:
            case StringIntrinsicKind.ToLowerInvariant:
            {
                var upper = kind == StringIntrinsicKind.ToUpperInvariant;
                if (inv.Instance is not null && ExtractConstantStringArg(inv.Instance) is { } constant && constant.All(ch => ch <= 0x7F))
                {
                    var mapped = new string(constant.Select(ch => upper ? (ch is >= 'a' and <= 'z' ? (char)(ch - 32) : ch) : (ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch)).ToArray());
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(mapped)})", strType);
                    return true;
                }

                var raw = Receiver();
                RefuseFreshValueInQuantifier(syntax);
                var res = FreshStringOpResult(upper ? "upper" : "lower", "String", raw, out var isNew);
                if (isNew)
                {
                    var at = $"(str.to_code (str.at {raw} strop_i))";
                    var (lo, hi, delta) = upper ? ("97", "122", "(- 32)") : ("65", "90", "32");
                    var axiom =
                        $"(and (= (str.len {res}) (str.len {raw})) " +
                        $"(forall ((strop_i Int)) (! (=> (and (<= 0 strop_i) (< strop_i (str.len {raw})) (<= {at} 127)) " +
                        $"(= (str.at {res} strop_i) (ite (and (<= {lo} {at}) (<= {at} {hi})) (str.from_code (+ {at} {delta})) (str.at {raw} strop_i)))) " +
                        $":pattern ((str.at {res} strop_i)) :pattern ((str.at {raw} strop_i)))))";
                    AddAssertion(axiom, "StringAxiom", upper ? "string.ToUpperInvariant specification" : "string.ToLowerInvariant specification", loc);
                }

                result = new SmtTypedTerm($"(str-val {res})", strType);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What <c>str.indexof</c> means, which Z3 does not derive by itself: for a start in 0..|s|, the result is -1 and the needle
    /// does not occur from the start on, or it is an index from the start on where the needle occurs. A true fact about the
    /// term, stated where it can be (not under a quantifier).
    /// </summary>
    private void AddIndexOfLemma(string haystack, string needle, string? charCode, string start, Location loc)
    {
        var k = $"(str.indexof {haystack} {needle} {start})";
        var len = $"(str.len {haystack})";
        // For a char, also the code unit at the index: Z3 does not connect str.from_code and str.to_code by itself.
        var atK = charCode is null ? "" : $" (= (str.to_code (str.at {haystack} {k})) {charCode})";
        AddStringLemma(
            $"(=> (and (<= 0 {start}) (<= {start} {len})) (or (and (= {k} (- 1)) (not (str.contains (str.substr {haystack} {start} (- {len} {start})) {needle}))) " +
            $"(and (<= {start} {k}) (<= (+ {k} (str.len {needle})) {len}) (= (str.substr {haystack} {k} (str.len {needle})) {needle}){atK})))",
            "string.IndexOf result", loc);
    }

    /// <summary>A fact that holds of Z3's string operations, added to help the solver; skipped where it could mention a bound name.</summary>
    private void AddStringLemma(string formula, string label, Location loc)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(formula))
        {
            return;
        }

        AddAssertion(formula, "StringAxiom", label, loc);
    }

    /// <summary>
    /// The text of a trimmed string: <c>Trim(c)</c>, <c>TrimStart()</c>, <c>TrimEnd()</c> and their one-char forms. A fresh string
    /// pinned by its unique solution: the input is (prefix, result, suffix) with the removed parts made of the set and the result
    /// empty or neither starting (TrimStart, Trim) nor ending (TrimEnd, Trim) with a char of the set.
    /// </summary>
    private string TrimmedText(StringIntrinsicKind kind, string raw, string set, Location loc)
    {
        var res = FreshStringOpResult("trim" + (int)kind, "String", $"{raw}|{set}", out var isNew);
        if (!isNew)
        {
            return res;
        }

        var id = ++_ssaCounter;
        var pre = $"trim_pre_{id}";
        var suf = $"trim_suf_{id}";
        _decls.Add($"(declare-const {pre} String)");
        _decls.Add($"(declare-const {suf} String)");
        var start = kind != StringIntrinsicKind.TrimEnd;
        var end = kind != StringIntrinsicKind.TrimStart;
        var parts = new List<string>
        {
            $"(= {raw} (str.++ {(start ? pre : "\"\"")} {res} {(end ? suf : "\"\"")}))",
        };
        if (start)
        {
            parts.Add($"(str.in_re {pre} (re.* {set}))");
            parts.Add($"(not (str.in_re (str.at {res} 0) {set}))");
        }

        if (end)
        {
            parts.Add($"(str.in_re {suf} (re.* {set}))");
            parts.Add($"(not (str.in_re (str.at {res} (- (str.len {res}) 1)) {set}))");
        }

        AddAssertion($"(ite (str.in_re {raw} (re.* {set})) (= {res} \"\") (and {string.Join(" ", parts)}))", "StringAxiom", "string trim specification", loc);
        // Implied by the axiom above, but stated as plain arithmetic: a length bound on a later result (#272) then follows
        // from the lengths alone, where Z3 would otherwise search for a long trimmed string through the regex.
        AddAssertion($"(<= (str.len {res}) (str.len {raw}))", "StringAxiom", "a trim never grows its text", loc);
        return res;
    }

    /// <summary>
    /// A fresh constant for the result of an operation, the same one for the same operation on the same terms (its axiom has one
    /// solution, so two names would only be equal anyway). <paramref name="isNew"/> says the caller must state its axiom.
    /// </summary>
    private string FreshStringOpResult(string prefix, string sort, string key, out bool isNew)
    {
        var fullKey = $"{prefix}|{key}";
        if (_stringOpResults.TryGetValue(fullKey, out var existing) && _decls.Contains($"(declare-const {existing} {sort})"))
        {
            isNew = false;
            return existing;
        }

        var name = $"strop_{++_ssaCounter}_{prefix}";
        _decls.Add($"(declare-const {name} {sort})");
        _stringOpResults[fullKey] = name;
        isNew = true;
        return name;
    }

    /// <summary>A model that names a fresh value cannot be used under a quantifier, where its argument may mention the bound name.</summary>
    private void RefuseFreshValueInQuantifier(string syntax)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"'{syntax}' inside a quantified predicate is not supported: compute it before the quantifier.");
        }
    }

    /// <summary>
    /// An Int known to lie in <paramref name="min"/>..int.MaxValue as an <c>int</c> of the scope's sort: the Int itself, or under
    /// <c>[CheckedArithmetic]</c> a 32-bit vector tied to it (see <c>ToBitVec</c>).
    /// </summary>
    private SmtTypedTerm Int32Result(string intTerm, long min)
    {
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        if (_types.GetSort(intType) != "(_ BitVec 32)")
        {
            return new SmtTypedTerm(intTerm, intType);
        }

        if (_inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(intTerm))
        {
            return new SmtTypedTerm($"((_ int2bv 32) {intTerm})", intType);
        }

        return new SmtTypedTerm(ToBitVec(intTerm, 32, new BigInteger(min), int.MaxValue), intType);
    }
}
