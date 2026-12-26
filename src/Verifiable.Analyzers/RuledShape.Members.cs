using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// No member the rule reads, itself or through what it calls, can be set after the check, and no other member can
/// break a fact of its type that way.
/// </summary>
internal static partial class RuledShape
{
    private static void AddMemberReasons(INamedTypeSymbol type, RuleReads reads, List<string> reasons, List<string> walkOnly,
        CancellationToken cancellationToken)
    {
        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            foreach (var member in cur.GetMembers().Where(m => m is IFieldSymbol { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false } or IPropertySymbol { IsStatic: false }))
            {
                AddMemberReason(type, member, reads.Reads(member), reasons, walkOnly);
            }
        }

        if (IsAlias(type) && WritesValue(type, cancellationToken))
        {
            reasons.Add("its own code writes `Value`, which skips `IsValid`: make the new value with `From`");
        }
    }

    private static void AddMemberReason(INamedTypeSymbol type, ISymbol member, bool read, List<string> reasons, List<string> walkOnly)
    {
        // The generated `Value` of an alias: only the alias's own code can write it, which `WritesValue` looks for.
        if (IsAlias(type) && string.Equals(member.Name, "Value", StringComparison.Ordinal))
        {
            return;
        }

        var included = HasAttribute(member, JsonInclude);
        var settable = member is IFieldSymbol { IsReadOnly: false } or IPropertySymbol { SetMethod: not null };
        if (read)
        {
            if (settable || included)
            {
                reasons.Add(ReadMemberReason(member.Name, included));
            }
        }
        else if (settable && FreeMemberReason(type, member) is { } reason)
        {
            reasons.Add(reason);
            if (type.IsValueType)
            {
                walkOnly.Add(reason);
            }
        }
    }

    private static string ReadMemberReason(string name, bool included) => included
        ? $"the rule reads `{name}`, which `[JsonInclude]` can write after the check: remove the attribute"
        : $"the rule reads `{name}`, which can be written outside the constructor (`with`, an initializer or a method): " +
          "make it get-only (`{ get; }` or `readonly`), and change it by building a new value";

    /// <summary>Why a member the rule does not read may still not be settable.</summary>
    private static string? FreeMemberReason(INamedTypeSymbol type, ISymbol member)
    {
        if (type.IsValueType)
        {
            return $"`default({type.Name}) with {{ {member.Name} = ... }}` makes a value no constructor saw: make `{member.Name}` get-only";
        }

        return CarriesAFact(member)
            ? $"`with` can set `{member.Name}` to a value its type does not allow, past the check: make it get-only"
            : null;
    }

    /// <summary>Whether proved code assumes something of the value stored in <paramref name="member"/>.</summary>
    private static bool CarriesAFact(ISymbol member)
    {
        var stored = member is IFieldSymbol field ? field.Type : (member as IPropertySymbol)?.Type;
        var strict = new CageEntrySettings(ClosedEnums: true, NonDefaultArrays: true);
        return stored is not null &&
            (StorageAnalysis.DefaultMayBreakAFact(member, stored, strict) || StorageAnalysis.ClosedEnumValues(stored, closedEnums: true) is not null);
    }

    private static bool WritesValue(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken))
            .Where(s => !IsGenerated(s.SyntaxTree, cancellationToken))
            .SelectMany(s => s.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            .Any(a => a.Left is IdentifierNameSyntax { Identifier.ValueText: "Value" } or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value" });
}
