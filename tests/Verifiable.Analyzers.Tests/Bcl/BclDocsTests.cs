using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Verifiable.Analyzers.Bcl;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #131, step A5: <c>docs/framework-members.md</c> is generated from the manifest (<see cref="BclManifest"/>), so the
/// list of framework members that [Verifiable] code may call can never differ from what the analyzers do. The test fails
/// when the file is out of date. To accept the new result:
/// <c>VERIFIABLE_UPDATE_SNAPSHOTS=1 dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter FullyQualifiedName~BclDocsTests</c>.
/// The text is sorted and uses <c>\n</c> line endings, so it is the same on every platform; the comparison ignores the
/// line endings of the checkout.
/// </summary>
public class BclDocsTests
{
    private const string UpdateVariable = "VERIFIABLE_UPDATE_SNAPSHOTS";

    private static string DocsPath([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "docs", "framework-members.md"));

    [Fact]
    public void FrameworkMembersDocument_MatchesTheManifest()
    {
        var actual = Render();
        var path = DocsPath();
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, actual, new UTF8Encoding(false));
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Create it with {UpdateVariable}=1 (see the summary of {nameof(BclDocsTests)}).");
        var expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        if (expected == actual)
        {
            return;
        }

        var before = expected.Split('\n').ToHashSet(StringComparer.Ordinal);
        var after = actual.Split('\n').ToHashSet(StringComparer.Ordinal);
        var message = new StringBuilder()
            .AppendLine("docs/framework-members.md is out of date: the manifest changed.")
            .AppendLine($"Regenerate it: {UpdateVariable}=1 dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter FullyQualifiedName~BclDocsTests")
            .AppendLine("First differences:");
        foreach (var l in before.Except(after).OrderBy(l => l, StringComparer.Ordinal).Take(10)) message.AppendLine("  - " + l);
        foreach (var l in after.Except(before).OrderBy(l => l, StringComparer.Ordinal).Take(10)) message.AppendLine("  + " + l);
        Assert.Fail(message.ToString());
    }

    [Fact]
    public void FrameworkMembersDocument_HasOneRowPerManifestEntryAndNoRawIdInTheText()
    {
        var text = Render();
        var rows = text.Split('\n').Count(l => l.StartsWith("| `", StringComparison.Ordinal));
        Assert.Equal(BclManifest.Entries.Count, rows);
        Assert.DoesNotContain("\r", text);
    }

    // ---- rendering

    private sealed record Row(string Namespace, string Type, string Signature, string DocId, string Use, string Throws, string Condition);

    internal static string Render()
    {
        var rows = BclManifest.Entries.Select(ToRow)
            .OrderBy(r => r.Namespace, StringComparer.Ordinal)
            .ThenBy(r => System.Text.RegularExpressions.Regex.Replace(r.Type, "<[^>]*>", string.Empty), StringComparer.Ordinal)
            .ThenBy(r => r.Type.Length)
            .ThenBy(r => r.Type, StringComparer.Ordinal)
            .ThenBy(r => r.Signature, StringComparer.Ordinal)
            .ThenBy(r => r.DocId, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        sb.Append("# Framework members that [Verifiable] code may use\n\n");
        sb.Append("Code marked `[Verifiable]` may call only the .NET members in this list. The prover has a model for each one, or it knows the member is safe to treat as an unknown value of its type. Anything that is not listed is refused with `VER006`, and the message names the member.\n\n");
        sb.Append("For each member the table says:\n\n");
        sb.Append("- **Where**: whether it may be used in code, in specifications (`Spec.Requires`, `Spec.Ensures`), or in both. A few members are unknown values to the prover. They are fine in code, but a specification could not say anything useful about them, so they are refused there.\n");
        sb.Append("- **Can throw**: what the member can throw, and what the analyzer then asks you to prove so that it never does. For example, a division asks you to show that the divisor is not zero. \"Refused otherwise\" means the analyzer does not ask for a proof: it refuses the arguments that would throw.\n");
        sb.Append("- **Condition**: what the arguments must look like at the call. If the call does not meet it, the call is refused (`VER006` or `VER101`).\n\n");
        sb.Append("The documentation ID of each member (the form .NET uses in its XML documentation) is kept in a comment in the first column, so you can search for it in this file.\n\n");
        sb.Append("This file is generated from the manifest (`src/Verifiable.Analyzers/Bcl/BclManifest.Data.cs`) by `BclDocsTests`. Do not edit it by hand. A test fails when it is out of date. To update it after a change to the manifest:\n\n");
        sb.Append("```\nVERIFIABLE_UPDATE_SNAPSHOTS=1 dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter FullyQualifiedName~BclDocsTests\n```\n\n");
        sb.Append($"The manifest lists {rows.Count} members.\n");

        string? ns = null;
        string? type = null;
        foreach (var row in rows)
        {
            if (row.Namespace != ns)
            {
                ns = row.Namespace;
                type = null;
                sb.Append("\n## ").Append(ns).Append('\n');
            }

            if (row.Type != type)
            {
                type = row.Type;
                sb.Append("\n### ").Append(Cell(type)).Append("\n\n");
                sb.Append("| Member | Where | Can throw | Condition |\n");
                sb.Append("| --- | --- | --- | --- |\n");
            }

            sb.Append("| `").Append(row.Signature.Replace("`", "")).Append("` <!-- ").Append(row.DocId).Append(" --> | ")
              .Append(row.Use).Append(" | ").Append(row.Throws).Append(" | ").Append(row.Condition).Append(" |\n");
        }

        return sb.ToString();
    }

    private static string Cell(string s) => s.Replace("|", "\\|");

    private static Row ToRow(BclEntry e)
    {
        var (ns, type, signature) = Describe(e.DocId);
        var use = e.Use switch
        {
            BclUse.Code => "code only",
            BclUse.Spec => "specifications only",
            _ => "code and specifications",
        };

        var throws = e.Throws.Length == 0
            ? "nothing"
            : string.Join("<br>", e.Throws.Select(t => ThrowText(e.DocId, t)));
        return new Row(ns, type, signature.Replace("|", "\\|"), e.DocId, use, throws, e.ArgumentGate is { } g ? Cell(Capitalize(g)) : "none");
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    private static string ThrowText(string docId, BclThrow t)
    {
        if (t.SizeLimit)
        {
            // #272: which of the two the runtime throws depends on the OS and the size (BclThrow.SizeLimit).
            var limit = docId.Contains("Immutable", StringComparison.Ordinal)
                ? "the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items"
                : "the result must be at most 0x3FFFFFDF chars, the longest string";
            return $"`OutOfMemoryException` or `OverflowException`: {limit}";
        }

        var name = t.ClrException.Substring(t.ClrException.LastIndexOf('.') + 1);
        var memberName = MemberName(docId);
        var what = (t.ClrException.Substring(t.ClrException.LastIndexOf('.') + 1), t.Obligation) switch
        {
            (_, BclObligationKind.DivisionByZero) => "the divisor must not be zero",
            ("OverflowException", BclObligationKind.Overflow) => "the result must fit in its type",
            ("ArgumentOutOfRangeException", BclObligationKind.Overflow) => "the result must stay inside the valid range of the type",
            ("ArgumentException", BclObligationKind.Precondition) when memberName == "Clamp" => "the minimum must not be greater than the maximum",
            ("ArgumentException", BclObligationKind.Precondition) when docId.StartsWith("M:System.DateTimeOffset.", StringComparison.Ordinal) => "the offset must be a whole number of minutes",
            ("ArgumentException", BclObligationKind.Precondition) => "the number must not be NaN",
            ("ArithmeticException", BclObligationKind.Precondition) => "the number must not be NaN",
            ("InvalidOperationException", BclObligationKind.Precondition) => "the nullable value must have a value",
            ("NullReferenceException", BclObligationKind.Precondition) => "the receiver must not be null",
            ("ArgumentNullException", BclObligationKind.Precondition) => "the argument must not be null",
            ("NullReferenceException", BclObligationKind.CollectionBounds) => "the immutable array must not be the default (uninitialized) one",
            ("ArgumentOutOfRangeException", BclObligationKind.CollectionBounds) => "the index must be in range",
            ("IndexOutOfRangeException", BclObligationKind.CollectionBounds) => "the index must be in range",
            ("KeyNotFoundException", BclObligationKind.CollectionBounds) => "the key must be in the dictionary",
            ("ArgumentException", BclObligationKind.CollectionBounds) => "the key must not already be in the dictionary",
            (_, BclObligationKind.Gate) => "refused otherwise: the analyzer accepts only arguments that cannot throw this",
            (_, BclObligationKind.None) => "the analyzer does not check this yet",
            (_, BclObligationKind.Precondition) => "the call's requirements must hold",
            (_, BclObligationKind.Overflow) => "the result must fit in its type",
            (_, BclObligationKind.CollectionBounds) => "the index or key must be valid",
            _ => "the call's requirements must hold",
        };
        return $"`{name}`: {what}";
    }

    // ---- readable signatures from documentation IDs

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Char"] = "char",
        ["System.Decimal"] = "decimal", ["System.Double"] = "double", ["System.Single"] = "float", ["System.Int16"] = "short",
        ["System.UInt16"] = "ushort", ["System.Int32"] = "int", ["System.UInt32"] = "uint", ["System.Int64"] = "long",
        ["System.UInt64"] = "ulong", ["System.Object"] = "object", ["System.String"] = "string", ["System.IntPtr"] = "nint",
        ["System.UIntPtr"] = "nuint", ["System.Void"] = "void",
    };

    private static readonly Dictionary<string, string> Operators = new(StringComparer.Ordinal)
    {
        ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/", ["op_Modulus"] = "%",
        ["op_UnaryNegation"] = "-", ["op_UnaryPlus"] = "+", ["op_Increment"] = "++", ["op_Decrement"] = "--",
        ["op_Equality"] = "==", ["op_Inequality"] = "!=", ["op_LessThan"] = "<", ["op_LessThanOrEqual"] = "<=",
        ["op_GreaterThan"] = ">", ["op_GreaterThanOrEqual"] = ">=", ["op_BitwiseAnd"] = "&", ["op_BitwiseOr"] = "|",
        ["op_ExclusiveOr"] = "^", ["op_OnesComplement"] = "~", ["op_LeftShift"] = "<<", ["op_RightShift"] = ">>",
        ["op_CheckedAddition"] = "checked +", ["op_CheckedSubtraction"] = "checked -", ["op_CheckedMultiply"] = "checked *",
        ["op_CheckedDivision"] = "checked /", ["op_CheckedUnaryNegation"] = "checked -",
    };

    private static string MemberName(string docId)
    {
        var (_, _, sig) = Describe(docId);
        var i = sig.IndexOfAny(['(', '<', ' ']);
        return i < 0 ? sig : sig.Substring(0, i);
    }

    /// <summary>The namespace, the type (with its type parameters) and a readable member signature of a documentation ID.</summary>
    internal static (string Namespace, string Type, string Signature) Describe(string docId)
    {
        var kind = docId[0];
        var rest = docId.Substring(2);
        var returnType = (string?)null;
        var tilde = rest.IndexOf('~');
        if (tilde >= 0)
        {
            returnType = rest.Substring(tilde + 1);
            rest = rest.Substring(0, tilde);
        }

        string parameters = string.Empty;
        var paren = rest.IndexOf('(');
        if (paren >= 0)
        {
            parameters = rest.Substring(paren + 1, rest.Length - paren - 2);
            rest = rest.Substring(0, paren);
        }

        // rest is Namespace.Type[`N][.Nested].Member[``M]
        var parts = rest.Split('.').ToList();
        var memberPart = parts[^1];
        parts.RemoveAt(parts.Count - 1);
        if (memberPart == "#ctor" || memberPart.Length == 0)
        {
            // fine: the name of a constructor
        }

        var firstGeneric = parts.FindIndex(p => p.Contains('`'));
        var typeStart = firstGeneric >= 0 ? firstGeneric : parts.Count - 1;
        var ns = string.Join(".", parts.Take(typeStart));
        var typeParts = parts.Skip(typeStart).ToList();
        var typeArity = 0;
        var typeNames = new List<string>();
        foreach (var tp in typeParts)
        {
            var tick = tp.IndexOf('`');
            if (tick < 0)
            {
                typeNames.Add(tp);
                continue;
            }

            var arity = int.Parse(tp.Substring(tick + 1));
            typeArity = Math.Max(typeArity, arity);
            typeNames.Add(tp.Substring(0, tick) + "<" + string.Join(", ", Enumerable.Range(0, arity).Select(i => TypeParam(i, arity))) + ">");
        }

        var typeName = string.Join(".", typeNames);
        var methodArity = 0;
        var memberName = memberPart;
        var methodTick = memberPart.IndexOf("``", StringComparison.Ordinal);
        if (methodTick >= 0)
        {
            methodArity = int.Parse(memberPart.Substring(methodTick + 2));
            memberName = memberPart.Substring(0, methodTick);
        }

        var ps = SplitTop(parameters).Select(p => TypeName(p, typeArity, methodArity)).ToList();
        var typeSimple = typeNames[^1];
        string signature;
        switch (kind)
        {
            case 'F':
                signature = memberName;
                break;
            case 'P':
                signature = memberName == "Item" ? $"this[{string.Join(", ", ps)}]" : memberName;
                break;
            default:
                if (memberName == "#ctor")
                {
                    signature = $"new {typeSimple}({string.Join(", ", ps)})";
                }
                else if (memberName is "op_Explicit" or "op_Implicit" or "op_CheckedExplicit")
                {
                    var to = TypeName(returnType ?? string.Empty, typeArity, methodArity);
                    signature = $"{(memberName == "op_Implicit" ? "implicit" : memberName == "op_Explicit" ? "explicit" : "checked explicit")} operator {to}({string.Join(", ", ps)})";
                }
                else if (Operators.TryGetValue(memberName, out var op))
                {
                    signature = $"operator {op}({string.Join(", ", ps)})";
                }
                else
                {
                    var generics = methodArity > 0 ? "<" + string.Join(", ", Enumerable.Range(0, methodArity).Select(i => TypeParam(i, methodArity))) + ">" : string.Empty;
                    signature = $"{memberName}{generics}({string.Join(", ", ps)})";
                }

                break;
        }

        return (ns, typeName, signature);
    }

    private static string TypeParam(int index, int arity) => arity == 1 ? "T" : "T" + (index + 1);

    private static IEnumerable<string> SplitTop(string s)
    {
        if (s.Length == 0)
        {
            yield break;
        }

        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is '{' or '[') depth++;
            else if (s[i] is '}' or ']') depth--;
            else if (s[i] == ',' && depth == 0)
            {
                yield return s.Substring(start, i - start);
                start = i + 1;
            }
        }

        yield return s.Substring(start);
    }

    /// <summary>A type of a documentation ID's parameter list, as C# writes it.</summary>
    private static string TypeName(string t, int typeArity, int methodArity)
    {
        if (t.Length == 0)
        {
            return t;
        }

        var prefix = string.Empty;
        if (t.EndsWith("@", StringComparison.Ordinal))
        {
            prefix = "out "; // the only by-reference parameters in the manifest are out parameters
            t = t.Substring(0, t.Length - 1);
        }

        var suffix = string.Empty;
        while (t.EndsWith("[]", StringComparison.Ordinal))
        {
            suffix += "[]";
            t = t.Substring(0, t.Length - 2);
        }

        if (t.StartsWith("``", StringComparison.Ordinal))
        {
            return prefix + TypeParam(int.Parse(t.Substring(2)), methodArity) + suffix;
        }

        if (t.StartsWith("`", StringComparison.Ordinal))
        {
            return prefix + TypeParam(int.Parse(t.Substring(1)), typeArity) + suffix;
        }

        var brace = t.IndexOf('{');
        if (brace < 0)
        {
            return prefix + (Keywords.TryGetValue(t, out var kw) ? kw : t.Substring(t.LastIndexOf('.') + 1)) + suffix;
        }

        var name = t.Substring(0, brace);
        var inner = t.Substring(brace + 1, t.LastIndexOf('}') - brace - 1);
        var args = SplitTop(inner).Select(a => TypeName(a, typeArity, methodArity)).ToList();
        name = name.Substring(name.LastIndexOf('.') + 1);
        if (name.Contains('`'))
        {
            name = name.Substring(0, name.IndexOf('`'));
        }

        return prefix + (name == "Nullable" && args.Count == 1 ? args[0] + "?" : $"{name}<{string.Join(", ", args)}>") + suffix;
    }
}
