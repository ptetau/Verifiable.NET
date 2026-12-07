using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The hard size limits of the CLR (#272). A .NET string holds at most 0x3FFFFFDF (1,073,741,791) chars, and an array at most
/// <c>Array.MaxLength</c> (0x7FFFFFC7, 2,147,483,591) items. Making a longer one throws <c>OutOfMemoryException</c> every time,
/// however much memory is free, so it is a throw like any other: every modelled operation that builds a string or an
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
        "A .NET string holds at most 0x3FFFFFDF (1,073,741,791) chars: building a longer one throws OutOfMemoryException, however much memory is free.";

    private const string ArrayLimitReason =
        "An ImmutableArray holds a .NET array, and an array holds at most Array.MaxLength (0x7FFFFFC7, 2,147,483,591) items: a longer one throws OutOfMemoryException, however much memory is free.";

    private static readonly string MaxStringLengthTerm = MaxStringLength.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string MaxArrayLengthTerm = MaxArrayLength.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The SMT formula "<paramref name="lengthTerm"/> is at most the longest string".</summary>
    private static string StringLengthFits(string lengthTerm) => $"(<= {lengthTerm} {MaxStringLengthTerm})";

    /// <summary>
    /// A string that comes in as a parameter, or that a call returned, is a real string, so it holds at most 0x3FFFFFDF chars.
    /// It is assumed only of such values: a parameter is a fresh constant, and a call's result is bound only under the call's
    /// <paramref name="guard"/>. A term built by the code itself (a concatenation, a field of a record built from one) is never
    /// given the bound, since that would assume away the obligation that it fits (#149).
    /// </summary>
    private void AssumeStringReadInFits(SmtTypedTerm value, string guard, Location loc)
    {
        if (value.Type.SpecialType != SpecialType.System_String || !CanStateFactsAbout(value.Term) || !CanStateFactsAbout(guard)) return;
        var fits = $"(or (= {value.Term} str-null) {StringLengthFits($"(str.len (str-text {value.Term}))")})";
        AddAssertion(guard == "true" ? fits : $"(=> {guard} {fits})", "StringAxiom", $"{StringLimitMarker} holds at most 0x3FFFFFDF chars", loc);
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
            AddAssertion(NullText, "StringAxiom", "the text of null is never read", loc);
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
    /// <c>left + right</c> on strings, and a string with any other value (which C# formats with its <c>ToString()</c>). Two
    /// strings are their exact concatenation. Any other operand gives a fresh non-null string: its text is not modelled, but its
    /// length is the string's plus at most the longest text that operand's <c>ToString()</c> can return
    /// (<see cref="MaxFormattedLength"/>). Either way the result must be at most 0x3FFFFFDF chars, unless
    /// <paramref name="checkLength"/> is false: the concatenation is an operand of another one, whose result is longer and is
    /// checked instead (every operand of <c>a + b + c</c> is in the outer result).
    /// </summary>
    private SmtTypedTerm LowerStringConcatenation(
        SmtTypedTerm left,
        SmtTypedTerm right,
        IOperation? leftOp,
        IOperation? rightOp,
        string gamma,
        Location loc,
        bool emitObligations,
        bool checkLength = true)
    {
        var strType = _compilation.GetSpecialType(SpecialType.System_String);
        var syntax = loc.IsInSource ? loc.SourceTree!.GetText().ToString(loc.SourceSpan) : "string concatenation";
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
        var formattedOp = leftIsText ? rightOp : leftOp;
        var textLength = textOperand.Type.SpecialType == SpecialType.System_String ? $"(str.len {TextOrEmptyIfNull(textOperand.Term)})" : "0";
        var formattedLength = $"ssa_{++_ssaCounter}_fmtlen";
        _decls.Add($"(declare-const {formattedLength} Int)");
        var bound = MaxFormattedLength(formattedOp).ToString(System.Globalization.CultureInfo.InvariantCulture);
        AddAssertion($"(and (<= 0 {formattedLength}) (<= {formattedLength} {bound}))", "StringAxiom", "the text of a formatted operand is a string", loc);
        var total = $"(+ {textLength} {formattedLength})";
        if (checkLength)
        {
            RequireStringWithinLimit(total, syntax, loc, gamma, emitObligations);
        }

        var strSsa = BindSsaValue("strcat", new SmtTypedTerm("str-null", strType), isFreshFreeSymbol: true);
        AddAssertion($"(not (= {strSsa.Term} str-null))", "StringAxiom", "concatenation non-null", loc);
        // Its length, where it exists: a result past the limit is never built (the obligation above fails), and stating its
        // length there would only make the solver build a string it cannot. Inside a quantifier the text may mention a bound
        // variable, and one fresh constant stands for every instance, so nothing is said about it there.
        if (CanStateFactsAbout(total))
        {
            AddAssertion($"(= (str.len (str-text {strSsa.Term})) (ite {StringLengthFits(total)} {total} 0))", "StringAxiom", "concatenation length", loc);
        }

        return strSsa;
    }

    /// <summary>
    /// The longest text the <c>ToString()</c> of the operand of a string concatenation can return, under the implicit conversions
    /// C# adds (to <c>object</c>). A char is one code unit, a bool "False" at most; a <c>Guid</c>, <c>TimeSpan</c> or enum is
    /// bounded by its format and names. Any other type (a type of the program, whose <c>ToString()</c> may return any string) is
    /// bounded only by the longest string.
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

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
        {
            // A name, a combination of [Flags] names joined by ", ", or the number (at most 20 chars).
            var names = enumType.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Sum(f => f.Name.Length + 2);
            return names + 20;
        }

        return MaxStringLength;
    }

    /// <summary>Whether <c>+</c> on these operands is a string concatenation.</summary>
    private static bool IsStringConcatenation(BinaryOperatorKind kind, ITypeSymbol resultType, SmtTypedTerm left, SmtTypedTerm right) =>
        kind == BinaryOperatorKind.Add &&
        (resultType.SpecialType == SpecialType.System_String ||
         left.Type.SpecialType == SpecialType.System_String ||
         right.Type.SpecialType == SpecialType.System_String);

    /// <summary>Whether <paramref name="bin"/> is an operand of a string concatenation (whose result holds all of it).</summary>
    private static bool IsOperandOfStringConcatenation(IOperation bin)
    {
        var parent = bin.Parent;
        while (parent is IConversionOperation { IsImplicit: true } conv && conv.Type?.SpecialType is SpecialType.System_String or SpecialType.System_Object)
        {
            parent = conv.Parent;
        }

        return parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String };
    }
}
