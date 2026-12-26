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
/// No member the rule reads, itself or through what it calls, can be written after the check, and no other member can
/// break a fact of its type that way.
/// </summary>
internal static partial class RuledShape
{
    /// <summary>What the rule of a type reads of it, and the statics it reads that can change.</summary>
    private sealed class RuleReads
    {
        public HashSet<ISymbol> Members { get; } = [with(SymbolEqualityComparer.Default)];

        public HashSet<ISymbol> MutableStatics { get; } = [with(SymbolEqualityComparer.Default)];

        /// <summary>Whether the value itself is handed to code that is not followed, which may read all of it.</summary>
        public bool All { get; set; }
    }

    private static void AddMemberReasons(Compilation compilation, INamedTypeSymbol type, List<string> reasons, CancellationToken cancellationToken)
    {
        var reads = Read(compilation, type, cancellationToken);
        foreach (var used in reads.MutableStatics)
        {
            reasons.Add($"the rule reads the static `{used.Name}`, which can change after the check: make it `static readonly` or a `const`");
        }

        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            foreach (var member in cur.GetMembers().Where(m => m is IFieldSymbol { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false } or IPropertySymbol { IsStatic: false }))
            {
                if (MemberReason(type, member, reads.All || reads.Members.Contains(member)) is { } reason)
                {
                    reasons.Add(reason);
                }
            }
        }

        if (IsAlias(type) && WritesValue(type, cancellationToken))
        {
            reasons.Add("its own code writes `Value`, which skips `IsValid`: make the new value with `From`");
        }
    }

    private static string? MemberReason(INamedTypeSymbol type, ISymbol member, bool read)
    {
        // The generated `Value` of an alias: only the alias's own code can write it, which `WritesValue` looks for.
        if (IsAlias(type) && string.Equals(member.Name, "Value", StringComparison.Ordinal))
        {
            return null;
        }

        var included = HasAttribute(member, JsonInclude);
        var settable = member is IFieldSymbol { IsReadOnly: false } or IPropertySymbol { SetMethod: not null };
        if (read)
        {
            return settable || included ? ReadMemberReason(member.Name, included) : null;
        }

        return settable ? FreeMemberReason(type, member) : null;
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

        var stored = member is IFieldSymbol field ? field.Type : ((IPropertySymbol)member).Type;
        var strict = new CageEntrySettings(ClosedEnums: true, NonDefaultArrays: true);
        return StorageAnalysis.DefaultMayBreakAFact(member, stored, strict) || StorageAnalysis.ClosedEnumValues(stored, closedEnums: true) is not null
            ? $"`with` can set `{member.Name}` to a value its type does not allow, past the check: make it get-only"
            : null;
    }

    private static bool WritesValue(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken))
            .Where(s => !GeneratorOutputMarker.HasValidStamp(s.SyntaxTree.GetText(cancellationToken).ToString()))
            .SelectMany(s => s.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            .Any(a => a.Left is IdentifierNameSyntax { Identifier.ValueText: "Value" } or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value" });

    /// <summary>Follows the <c>[Invariant]</c> members of <paramref name="type"/> into what they call in source, to any depth.</summary>
    private static RuleReads Read(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var reads = new RuleReads();
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<IMethodSymbol>();
        foreach (var rule in StorageAnalysis.GetInvariantMembers(type))
        {
            if ((rule as IMethodSymbol ?? (rule as IPropertySymbol)?.GetMethod) is { } body)
            {
                pending.Push(body);
            }
        }

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop().OriginalDefinition;
            if (visited.Add(current))
            {
                foreach (var operation in StorageAnalysis.Bodies(compilation, current, cancellationToken).SelectMany(b => b.DescendantsAndSelf()))
                {
                    ReadBy(compilation, type, operation, reads, pending, cancellationToken);
                }
            }
        }

        return reads;
    }

    private static void ReadBy(Compilation compilation, INamedTypeSymbol type, IOperation operation, RuleReads reads, Stack<IMethodSymbol> pending,
        CancellationToken cancellationToken)
    {
        switch (operation)
        {
            case IFieldReferenceOperation { Field: var field }:
                ReadMember(type, field.AssociatedSymbol ?? field,
                    field.IsStatic && !field.IsConst && (!field.IsReadOnly || ChangesInside(compilation, field, field.Type)), reads);
                break;
            case IPropertyReferenceOperation { Property: var property }:
                ReadMember(type, property,
                    property.IsStatic && (property.SetMethod is not null || ChangesInside(compilation, property, property.Type)), reads);
                Follow(property.GetMethod, pending);
                break;
            case IInvocationOperation call:
                Follow(call.TargetMethod, pending);
                break;
            case IMethodReferenceOperation method:
                Follow(method.Method, pending);
                break;
            case IObjectCreationOperation creation:
                Follow(creation.Constructor, pending);
                break;
            case IBinaryOperation binary:
                Follow(binary.OperatorMethod, pending);
                break;
            case IUnaryOperation unary:
                Follow(unary.OperatorMethod, pending);
                break;
            case IConversionOperation conversion:
                Follow(conversion.OperatorMethod, pending);
                break;
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } self:
                reads.All |= IsOfType(type, self.Type) && !ReadsOneMember(compilation, self, cancellationToken);
                break;
        }
    }

    /// <summary>A static of source that stays the same object, but holds content that can change.</summary>
    private static bool ChangesInside(Compilation compilation, ISymbol member, ITypeSymbol held) =>
        !member.DeclaringSyntaxReferences.IsEmpty && !NeverChanges(compilation, held);

    private static void ReadMember(INamedTypeSymbol type, ISymbol member, bool mutableStatic, RuleReads reads)
    {
        if (mutableStatic)
        {
            reads.MutableStatics.Add(member.OriginalDefinition);
        }
        else if (!member.IsStatic && IsOfType(type, member.ContainingType))
        {
            reads.Members.Add(member.OriginalDefinition);
        }
    }

    private static void Follow(IMethodSymbol? method, Stack<IMethodSymbol> pending)
    {
        if (method is not null && !method.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty)
        {
            pending.Push(method);
        }
    }

    private static bool IsOfType(INamedTypeSymbol type, ITypeSymbol? declared)
    {
        for (var cur = type; cur is { SpecialType: not SpecialType.System_Object }; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, declared?.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <see langword="this"/> is used only to reach one member whose reading is followed.</summary>
    private static bool ReadsOneMember(Compilation compilation, IInstanceReferenceOperation self, CancellationToken cancellationToken) => self.Parent switch
    {
        IFieldReferenceOperation field => field.Instance == self,
        IPropertyReferenceOperation property => property.Instance == self,
        // A method the compiler wrote (a record's `Equals`, `ToString`) has no body to follow, and reads every member.
        IInvocationOperation call => call.Instance == self &&
            StorageAnalysis.Bodies(compilation, call.TargetMethod.OriginalDefinition, cancellationToken).Any(),
        _ => false,
    };
}
