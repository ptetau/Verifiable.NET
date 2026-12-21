using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The hard size limits of the CLR (#272). A .NET string holds at most 0x3FFFFFDF (1,073,741,791) chars, and an array at most
/// <c>Array.MaxLength</c> (0x7FFFFFC7, 2,147,483,591) items. Making a longer one throws every time, however much memory is
/// free: <c>OutOfMemoryException</c>, or <c>OverflowException</c> on some OSes and sizes (macOS, for a
/// string of <c>int.MaxValue</c> chars). The obligation does not depend on which (and verified code cannot catch either, VER005),
/// so it is a throw like any other: every modelled operation that builds a string or an
/// <c>ImmutableArray</c> longer than its input is a <c>Precondition</c> obligation that the result is within the limit
/// (concatenation, <c>string.Concat</c>, <c>string.Join</c>, <c>PadLeft</c>, <c>PadRight</c>, <c>Replace(string, string)</c>,
/// <c>ImmutableArray</c>'s <c>Add</c>, <c>Insert</c>, <c>AddRange</c>, and a list or query made into an <c>ImmutableArray</c>).
/// An operation that keeps or shrinks the length (<c>Substring</c>, the trims, <c>Replace(char, char)</c>, the invariant casing)
/// needs none: its input exists, so it is within the limit.
/// <para>
/// The limits are also assumed where a length is read (<see cref="TryReadModelledMember"/>, <c>TryBoundNode</c>) and of an
/// <c>ImmutableArray</c> that comes from outside (<c>EmitTypeAssumptionsCore</c>). That is sound because every value the
/// model builds has met the obligation on the path where it is read.
/// </para>
/// <para>
/// Z3 cannot build a string as long as the limit (it unfolds a string one char at a time), so an obligation that only a longer
/// string refutes is reported as undecided (VER103) rather than refuted (VER102); both reject the code. A result whose length
/// comes from an argument (a pad's width) is refuted with a counterexample, because the model never builds the too-long
/// string: on the path where the call throws, the pad is empty.
/// </para>
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The longest .NET string, in UTF-16 code units: 0x3FFFFFDF.</summary>
    internal const int MaxStringLength = 0x3FFFFFDF;

    /// <summary>The most items a .NET array holds, <c>Array.MaxLength</c>: 0x7FFFFFC7.</summary>
    internal const int MaxArrayLength = 0x7FFFFFC7;

    /// <summary>The words every size-limit obligation's description contains, which <see cref="VerifiableSmtAnalyzer.UndecidedFixHint"/> looks for.</summary>
    internal const string StringLimitMarker = "the longest .NET string";

    internal const string ArrayLimitMarker = "the most items a .NET array holds";

    private const string StringLimitReason =
        "A .NET string holds at most 0x3FFFFFDF (1,073,741,791) chars: building a longer one throws OutOfMemoryException (or OverflowException), however much memory is free.";

    private const string ArrayLimitReason =
        "An ImmutableArray holds a .NET array, and an array holds at most Array.MaxLength (0x7FFFFFC7, 2,147,483,591) items: a longer one throws OutOfMemoryException (or OverflowException), however much memory is free.";

    private static readonly string MaxStringLengthTerm = MaxStringLength.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string MaxArrayLengthTerm = MaxArrayLength.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The SMT formula "<paramref name="lengthTerm"/> is at most the longest string".</summary>
    private static string StringLengthFits(string lengthTerm) => $"(<= {lengthTerm} {MaxStringLengthTerm})";

    /// <summary>
    /// A string that comes in from outside the code being lowered is a real string, so it holds at most 0x3FFFFFDF chars: a
    /// parameter, a call's result (bound only under the call's <paramref name="guard"/>), a field of such a value
    /// (<c>EmitTypeAssumptionsCore</c>), and a variable a loop carries, at the loop's head. Each is a fresh symbol, so the bound
    /// never assumes away the obligation of a term the code builds (#149). It is sound because every string the model builds
    /// has met its own size obligation, on its own path and before the read (an obligation's premises are the facts stated
    /// before it): every producer is checked, or is an exact concatenation inside one whose check covers it
    /// (<see cref="IsCoveredByEnclosingConcatenation"/>). So no reachable state holds a modelled string past the limit, and the
    /// bound is a fact of the CLR, true of every string that exists.
    /// </summary>
    private void AssumeStringReadInFits(SmtTypedTerm value, string guard, Location loc)
    {
        if (value.Type.SpecialType != SpecialType.System_String || !CanStateFactsAbout(value.Term) || !CanStateFactsAbout(guard)) return;
        var fits = $"(or (= {value.Term} str-null) {StringLengthFits($"(str.len (str-text {value.Term}))")})";
        AssumeDomain(string.Equals(guard, "true", StringComparison.Ordinal) ? fits : $"(=> {guard} {fits})", PremiseKind.StringAxiom, $"{StringLimitMarker} holds at most 0x3FFFFFDF chars", loc);
    }

    /// <summary>
    /// The obligation that a string the call builds, of length <paramref name="lengthTerm"/> (an Int), is at most 0x3FFFFFDF chars.
    /// <paramref name="goal"/> replaces the plain bound where a weaker condition suffices (an operation that cannot grow its input).
    /// </summary>
    private void RequireStringWithinLimit(string lengthTerm, string syntax, Location loc, string gamma, bool emitObligations, string? goal = null)
    {
        if (!ChecksThrowingOperations(emitObligations))
        {
            return;
        }

        // The text of null (str-text of str-null) is never read: every member of a null string throws first, under an obligation
        // of its own. Left unconstrained, it is a string of any length, and Z3 would search it for one past the limit (a null
        // receiver of a Trim inside a concatenation, say) instead of refuting the bound from the lengths.
        const string NullText = "(= (str-text str-null) \"\")";
        if (CanStateFactsAbout(NullText) && _statedFacts.Add(NullText))
        {
            AssumeModelled(NullText, PremiseKind.StringAxiom, "the text of null is never read", loc);
        }

        EmitSafetyObligation("Precondition", $"The result must be at most 0x3FFFFFDF chars ({StringLimitMarker}) for '{syntax}'", loc, gamma,
            goal ?? StringLengthFits(lengthTerm), StringLimitReason);
    }

    /// <summary>The obligation that an <c>ImmutableArray</c> the call builds, of <paramref name="countTerm"/> items, holds at most <c>Array.MaxLength</c>.</summary>
    private void RequireArrayWithinLimit(string countTerm, string syntax, Location loc, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations))
        {
            return;
        }

        EmitSafetyObligation("Precondition", $"The ImmutableArray must hold at most Array.MaxLength (0x7FFFFFC7) items ({ArrayLimitMarker}) after '{syntax}'", loc, gamma,
            $"(<= {countTerm} {MaxArrayLengthTerm})", ArrayLimitReason);
    }

    /// <summary>
    /// <see cref="RequireArrayWithinLimit"/> where the result is an <c>ImmutableArray</c> (<paramref name="isImmutableArray"/>);
    /// an <c>ImmutableList</c> has no such limit. Called after each producer, so the producers' own methods do not grow.
    /// </summary>
    private void RequireImmutableArrayFits(bool isImmutableArray, string countTerm, string syntax, Location loc, string gamma, bool emitObligations)
    {
        if (isImmutableArray)
        {
            RequireArrayWithinLimit(countTerm, syntax, loc, gamma, emitObligations);
        }
    }

    /// <summary>
    /// <c>ToImmutableArray</c> and <c>CreateRange</c>: copying an <c>ImmutableList</c> (up to <c>int.MaxValue</c> items) into an
    /// array must fit in one. A copy of an <c>ImmutableArray</c> is already an array, and a copy into a list has no limit.
    /// </summary>
    private void RequireCopyIntoArrayFits(bool toImmutableArray, bool fromImmutableArray, string countTerm, string syntax, Location loc, string gamma, bool emitObligations) =>
        RequireImmutableArrayFits(toImmutableArray && !fromImmutableArray, countTerm, syntax, loc, gamma, emitObligations);

    /// <summary>
    /// <c>string.Concat</c> and <c>string.Join</c> of the parts written out, whose text is <paramref name="text"/>: two or more
    /// parts must fit in one string. One part is a string that already exists.
    /// </summary>
    private void RequireJoinedTextFits(int partCount, string text, string syntax, Location loc, string gamma, bool emitObligations)
    {
        if (partCount > 1)
        {
            RequireStringWithinLimit($"(str.len {text})", syntax, loc, gamma, emitObligations);
        }
    }

    /// <summary>
    /// <c>s.Replace(old, new)</c> on the text <paramref name="raw"/>: the text of the result, which must fit in a string.
    /// <para>
    /// A replacement no longer than the old value cannot grow the receiver. A longer one adds at most (new - old) chars per
    /// occurrence, and there are at most Length occurrences of a non-empty old value; that bound is linear arithmetic for
    /// constant values, where the length of str.replace_all is hard for Z3. A null or empty old value throws before any string is
    /// built, and the call's own obligations cover that, as the receiver's obligation covers a null receiver
    /// (<paramref name="receiver"/>, whose text is unconstrained, so Z3 would search it for a long string).
    /// </para>
    /// <para>
    /// The same bounds are stated as facts of str.replace_all itself, true for any values, so a later length bound follows from
    /// arithmetic, where Z3 would otherwise search for a long result.
    /// </para>
    /// </summary>
    private string LowerReplaceAll(string raw, string old, string newText, string? receiver, Location loc, string gamma, bool emitObligations)
    {
        var replaced = $"(str.replace_all {raw} (str-text {old}) {newText})";
        var (lenRaw, lenOld, lenNew) = ($"(str.len {raw})", $"(str.len (str-text {old}))", $"(str.len {newText})");
        var grown = $"(+ {lenRaw} (* {lenRaw} (- {lenNew} {lenOld})))";
        RequireStringWithinLimit($"(str.len {replaced})", SourceText(loc, "Replace"), loc, gamma, emitObligations,
            $"(or (= {receiver} str-null) (= {old} str-null) (= {lenOld} 0) (<= {lenNew} {lenOld}) {StringLengthFits(grown)})");
        if (CanStateFactsAbout(replaced))
        {
            AssumeModelled(
                $"(and (=> (<= {lenNew} {lenOld}) (<= (str.len {replaced}) {lenRaw})) " +
                $"(=> (and (< 0 {lenOld}) (< {lenOld} {lenNew})) (<= (str.len {replaced}) {grown})))",
                PremiseKind.StringAxiom, "a replacement grows its text by at most (new - old) chars per char", loc);
        }

        return replaced;
    }

    /// <summary>The source text at <paramref name="loc"/>, for an obligation's description; <paramref name="fallback"/> where there is none.</summary>
    private static string SourceText(Location loc, string fallback) =>
        loc.SourceTree is { } tree ? tree.GetText().ToString(loc.SourceSpan) : fallback;

    /// <summary>
    /// <c>left + right</c> on strings, and a string with any other value (which C# formats with its <c>ToString()</c>). Two
    /// strings are their exact concatenation. Any other operand gives a fresh non-null string: its text is not modelled, but its
    /// length is the string's plus at most the longest text that operand's <c>ToString()</c> can return
    /// (<see cref="MaxFormattedLength"/>). Either way the result must be at most 0x3FFFFFDF chars, unless
    /// <paramref name="checkLength"/> is false, which <see cref="IsCoveredByEnclosingConcatenation"/> allows only for an exact
    /// concatenation of two strings inside a built-in one. <paramref name="operation"/> is the <c>+</c> or <c>+=</c>, whose
    /// operands bound the formatted text, or null where it is not known.
    /// </summary>
    private SmtTypedTerm LowerStringConcatenation(
        SmtTypedTerm left,
        SmtTypedTerm right,
        IOperation? operation,
        string gamma,
        Location loc,
        bool emitObligations,
        bool checkLength = true)
    {
        var strType = _compilation.GetSpecialType(SpecialType.System_String);
        var syntax = SourceText(loc, "string concatenation");
        if (left.Type.SpecialType == SpecialType.System_String && right.Type.SpecialType == SpecialType.System_String)
        {
            var text = $"(str.++ {TextOrEmptyIfNull(left.Term)} {TextOrEmptyIfNull(right.Term)})";
            if (checkLength)
            {
                RequireStringWithinLimit($"(str.len {text})", syntax, loc, gamma, emitObligations);
            }

            return new SmtTypedTerm($"(str-val {text})", strType);
        }

        // One operand is a string (or null), the other is formatted by its ToString().
        var leftIsText = left.Type.SpecialType == SpecialType.System_String;
        var textOperand = leftIsText ? left : right;
        var (leftOp, rightOp) = operation switch
        {
            IBinaryOperation b => (b.LeftOperand, b.RightOperand),
            ICompoundAssignmentOperation c => (c.Target, c.Value),
            _ => ((IOperation?)null, (IOperation?)null),
        };
        var formattedOp = leftIsText ? rightOp : leftOp;
        // A ToString of the program is called where the operand is lowered (LowerConcatenatedOperand); one that reaches here
        // without that call is refused rather than left unchecked (#316).
        if (formattedOp is not null && !_formattedByCheckedCall.Contains(formattedOp) && ExecutedCalls.FormattedType(formattedOp) is { } formattedType &&
            !IsFormattedByDotNet(formattedType))
        {
            throw new ContractLoweringException(
                $"The string concatenation '{syntax}' formats a '{formattedType.ToDisplayString()}' with a ToString() that is not .NET's, which is not followed here.");
        }
        var textLength = textOperand.Type.SpecialType == SpecialType.System_String ? $"(str.len {TextOrEmptyIfNull(textOperand.Term)})" : "0";
        var formattedLength = FormattableString.Invariant($"ssa_{++_ssaCounter}_fmtlen");
        _decls.Add($"(declare-const {formattedLength} Int)");
        var bound = MaxFormattedLength(formattedOp).ToString(System.Globalization.CultureInfo.InvariantCulture);
        AssumeDomain($"(and (<= 0 {formattedLength}) (<= {formattedLength} {bound}))", PremiseKind.StringAxiom, "the text of a formatted operand is a string", loc);
        var total = $"(+ {textLength} {formattedLength})";
        if (checkLength)
        {
            RequireStringWithinLimit(total, syntax, loc, gamma, emitObligations);
        }

        var strSsa = BindSsaValue("strcat", new SmtTypedTerm("str-null", strType), isFreshFreeSymbol: true);
        AssumeModelled($"(not (= {strSsa.Term} str-null))", PremiseKind.StringAxiom, "concatenation non-null", loc);
        // Its length, where it exists: a result past the limit is never built (the obligation above fails), and stating its
        // length there would only make the solver build a string it cannot. Inside a quantifier the text may mention a bound
        // variable, and one fresh constant stands for every instance, so nothing is said about it there.
        if (CanStateFactsAbout(total))
        {
            AssumeModelled($"(= (str.len (str-text {strSsa.Term})) (ite {StringLengthFits(total)} {total} 0))", PremiseKind.StringAxiom, "concatenation length", loc);
        }

        return strSsa;
    }

    /// <summary>Whether the <c>ToString()</c> a value of <paramref name="type"/> is formatted with is known and is .NET's.</summary>
    private static bool IsFormattedByDotNet(ITypeSymbol type) =>
        ExecutedCalls.FindToString(type) is { } toString && IsFrameworkMethod(toString);

    /// <summary>
    /// An operand of <paramref name="concatenation"/> as lowered: when it is a string concatenation (<c>"a" + x</c>,
    /// <c>s += x</c>) and C# formats the operand with a <c>ToString()</c> that is not .NET's, that call is made here like a
    /// written one (#316): its code must be checked, its <c>Spec.Requires</c> hold, its receiver keep its type's rules, and a
    /// cycle through it needs a measure (<see cref="LowerHelperCallOnce"/>). It is not called for a null object, which is
    /// formatted as "". The text it returns is modelled as any other formatted text (<see cref="LowerStringConcatenation"/>:
    /// a string of any length), so the operand stays the value itself. A <c>ToString</c> chosen at run
    /// time (a type that may have subclasses, an interface, a type parameter, <see langword="object"/>) is refused. A value
    /// .NET formats (a number, a char, an enum) is lowered as it is, and its text bounded in <see cref="LowerStringConcatenation"/>.
    /// </summary>
    private SmtTypedTerm LowerConcatenatedOperand(IOperation concatenation, IOperation operand, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (!ExecutedCalls.ConcatenatedOperands(concatenation).Any() || ExecutedCalls.FormattedType(operand) is not { } formattedType)
        {
            return LowerExpression(operand, gamma, env, emitObligations, inlineDepth);
        }

        var toString = ExecutedCalls.FindToString(formattedType);
        if (toString is not null && IsFrameworkMethod(toString))
        {
            return LowerExpression(operand, gamma, env, emitObligations, inlineDepth);
        }

        var shown = $"'{operand.Syntax}'";
        if (toString is null)
        {
            throw new ContractLoweringException(
                $"The string concatenation '{concatenation.Syntax}' formats {shown} with its ToString(), and which ToString runs is chosen at run time " +
                $"('{formattedType.ToDisplayString()}' may be a subclass, an interface or a type parameter), so it cannot be checked. Seal the type, or format a value whose ToString is known.");
        }

        var formatted = operand;
        while (formatted is IConversionOperation { IsImplicit: true } conv)
        {
            formatted = conv.Operand;
        }

        if (formatted.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            throw new ContractLoweringException(
                $"The string concatenation '{concatenation.Syntax}' formats the nullable value {shown} with '{formattedType.Name}.ToString()' when it has one, which is not modelled. Format its Value after a null check.");
        }

        var receiver = LowerExpression(formatted, gamma, env, emitObligations, inlineDepth);
        var loc = formatted.Syntax.GetLocation();
        if (!receiver.Type.IsReferenceType)
        {
            LowerHelperCallOnce(toString, receiver, [], gamma, loc, emitObligations, inlineDepth);
        }
        else
        {
            // string.Concat formats a null object as "", without calling its ToString.
            receiver = ShareTerm("fmt", receiver);
            var isNull = $"(= {receiver.Term} {(_types.TryGetNullTerm(receiver.Type, out var nullTerm) ? nullTerm : GetOrDeclareNullRefTerm(receiver.Type))})";
            LowerHelperCallOnce(toString, receiver, [], CombineAnd(gamma, $"(not {isNull})"), loc, emitObligations, inlineDepth);
        }

        _formattedByCheckedCall.Add(operand);
        return receiver;
    }

    /// <summary>The operands of string concatenations whose ToString <see cref="LowerConcatenatedOperand"/> called.</summary>
    private readonly HashSet<IOperation> _formattedByCheckedCall = [];

    /// <summary>
    /// The longest text the <c>ToString()</c> of the operand of a string concatenation can return, under the implicit conversions
    /// C# adds (to <see langword="object"/>). A char is one code unit, a bool "False" at most; a <c>Guid</c> or <c>TimeSpan</c> is
    /// bounded by its culture-independent format. Any other type is bounded only by the longest string: a type of the program,
    /// whose <c>ToString()</c> may return any string, and an enum, whose undefined values are formatted with the culture's
    /// negative sign, which can be any length.
    /// </summary>
    private static int MaxFormattedLength(IOperation? op)
    {
        while (op is IConversionOperation { IsImplicit: true } conv)
        {
            op = conv.Operand;
        }

        var type = op?.Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (op is { ConstantValue: { HasValue: true, Value: null } })
        {
            return 0;
        }

        switch (type?.SpecialType)
        {
            case SpecialType.System_Char:
                return 1;
            case SpecialType.System_Boolean:
                return 5;
        }

        switch (type?.OriginalDefinition.ToDisplayString())
        {
            case "System.Guid":
                return 40; // "D": 36 chars
            case "System.TimeSpan":
                return 32; // "c": at most 26 chars, "-10675199.02:48:05.4775808"
        }

        return MaxStringLength;
    }

    /// <summary>
    /// A binary operation whose operands are lowered: a string concatenation (whose length is checked, #272), else
    /// <see cref="LowerBinaryOperator"/>.
    /// </summary>
    private SmtTypedTerm LowerBinaryOperation(IBinaryOperation bin, SmtTypedTerm lhs, SmtTypedTerm rhs, string gamma, bool emitObligations)
    {
        var loc = bin.Syntax.GetLocation();
        if (IsStringConcatenation(bin.OperatorKind, bin.Type!, lhs, rhs))
        {
            return LowerStringConcatenation(lhs, rhs, bin, gamma, loc, emitObligations,
                checkLength: !IsCoveredByEnclosingConcatenation(bin, lhs, rhs));
        }

        return LowerBinaryOperator(bin.OperatorKind, lhs, rhs, bin.Type!, gamma, loc, emitObligations,
            checkOverflow: MustNotOverflow(bin.Syntax, bin.IsChecked));
    }

    /// <summary>
    /// The operator of a compound assignment that is not an integral update: <c>s += t</c> on strings is a concatenation whose
    /// length is checked (#272), anything else is <see cref="LowerBinaryOperator"/>.
    /// </summary>
    private SmtTypedTerm LowerCompoundOperator(
        ICompoundAssignmentOperation ca, SmtTypedTerm current, SmtTypedTerm value, string gamma, bool emitObligations, bool checkOverflow)
    {
        var loc = ca.Syntax.GetLocation();
        if (IsStringConcatenation(ca.OperatorKind, ca.Type!, current, value))
        {
            return LowerStringConcatenation(current, value, ca, gamma, loc, emitObligations);
        }

        return LowerBinaryOperator(ca.OperatorKind, current, value, ca.Type!, gamma, loc, emitObligations, checkOverflow: checkOverflow);
    }

    /// <summary>Whether <c>+</c> on these operands is a string concatenation.</summary>
    private static bool IsStringConcatenation(BinaryOperatorKind kind, ITypeSymbol resultType, SmtTypedTerm left, SmtTypedTerm right) =>
        kind == BinaryOperatorKind.Add &&
        (resultType.SpecialType == SpecialType.System_String ||
         left.Type.SpecialType == SpecialType.System_String ||
         right.Type.SpecialType == SpecialType.System_String);

    /// <summary>
    /// Whether the length check of the concatenation <paramref name="bin"/> may be left to the concatenation it is an operand
    /// of. Only when the enclosing check provably covers this one:
    /// <list type="bullet">
    /// <item>Both operands are strings, so the result's length is exactly the sum of theirs (a formatted operand's result has a
    /// length only where it fits, so a check that relied on it would see 0 past the limit).</item>
    /// <item>The enclosing <c>+</c> is the built-in string concatenation (no operator method, or <c>System.String</c>'s own), so it
    /// is lowered by <see cref="LowerStringConcatenation"/> and its result's length is this one's plus a length of at least 0.
    /// A user <c>operator +(string, R)</c> checks nothing of its arguments.</item>
    /// </list>
    /// By induction up the chain, the first enclosing concatenation that is checked has a result at least as long as this one.
    /// </summary>
    private static bool IsCoveredByEnclosingConcatenation(IBinaryOperation bin, SmtTypedTerm lhs, SmtTypedTerm rhs)
    {
        if (lhs.Type.SpecialType != SpecialType.System_String || rhs.Type.SpecialType != SpecialType.System_String)
        {
            return false;
        }

        var parent = bin.Parent;
        while (parent is IConversionOperation { IsImplicit: true } conv && conv.Type?.SpecialType is SpecialType.System_String or SpecialType.System_Object)
        {
            parent = conv.Parent;
        }

        return parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } outer &&
            (outer.OperatorMethod is null || outer.OperatorMethod.ContainingType.SpecialType == SpecialType.System_String);
    }
}
