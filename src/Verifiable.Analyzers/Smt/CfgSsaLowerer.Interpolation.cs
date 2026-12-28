using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>$"{code}-{number}"</c> (decision 0017): the text written out and the text of each hole, joined. A hole is a string
/// (null reads as empty, as in <c>+</c>) or a char. Any other value is refused: how it prints can depend on the machine.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Why <paramref name="text"/> is not made of text alone, or null when it is.</summary>
    internal static string? WhyNotOnlyText(IInterpolatedStringOperation text)
    {
        if (text.Type?.SpecialType != SpecialType.System_String) return "it does not make a string";
        foreach (var hole in text.Parts.OfType<IInterpolationOperation>())
        {
            if (hole.Alignment is not null || hole.FormatString is not null) return $"'{hole.Syntax}' has a width or a format";
            if (hole.Expression.Type?.SpecialType is not (SpecialType.System_String or SpecialType.System_Char))
            {
                return $"'{hole.Syntax}' is a '{hole.Expression.Type?.ToDisplayString() ?? "null"}', and how it prints can depend on the machine's settings";
            }
        }

        return null;
    }

    private SmtTypedTerm LowerInterpolatedString(IInterpolatedStringOperation text, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (WhyNotOnlyText(text) is { } why)
        {
            throw new ContractLoweringException($"The text '{text.Syntax}' is not modelled: {why}. Put only strings and chars in it.");
        }

        var parts = text.Parts.Select(part => LowerTextPart(part, gamma, env, emitObligations, inlineDepth)).ToList();
        var joined = parts.Count switch
        {
            0 => ContractExpressionTranslator.EscapeSmtString(string.Empty),
            1 => parts[0],
            _ => SmtPrinter.Print(SmtTerm.Terms.Call("str.++", SmtSort.String, parts.Select(p => SmtTerm.Raw(p, SmtSort.String)).ToArray())),
        };
        RequireJoinedTextFits(parts.Count, joined, text.Syntax.ToString(), text.Syntax.GetLocation(), gamma, emitObligations);
        return new SmtTypedTerm(Applied("str-val", joined), _compilation.GetSpecialType(SpecialType.System_String));
    }

    private string LowerTextPart(IInterpolatedStringContentOperation part, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (part is IInterpolationOperation { Expression: { } value })
        {
            return value.Type?.SpecialType == SpecialType.System_Char
                ? LowerCharAsSmtString(value, gamma, env, emitObligations, inlineDepth)
                : TextOrEmptyIfNull(LowerExpression(value, gamma, env, emitObligations, inlineDepth).Term);
        }

        return part is IInterpolatedStringTextOperation { Text.ConstantValue: { HasValue: true, Value: string written } }
            ? ContractExpressionTranslator.EscapeSmtString(written)
            : throw new ContractLoweringException($"The text '{part.Syntax}' is not modelled.");
    }
}
