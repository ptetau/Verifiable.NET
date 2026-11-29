using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

internal enum VerificationScope
{
    None = 0,
    Candidate = 1,
    Verifiable = 2
}

internal static class VerifiableSymbolHelpers
{
    public const string VerifiableAttr = "Verifiable.Contracts.VerifiableAttribute";
    public const string UnverifiableAttr = "Verifiable.Contracts.UnverifiableAttribute";
    public const string VerifiableCandidateAttr = "Verifiable.Contracts.VerifiableCandidateAttribute";
    public const string InvariantAttr = "Verifiable.Contracts.InvariantAttribute";
    public const string MustConsumeAttr = "Verifiable.Contracts.MustConsumeAttribute";
    public const string ConsumesObligationAttr = "Verifiable.Contracts.ConsumesObligationAttribute";
    public const string InboundPortAttr = "Verifiable.Contracts.InboundPortAttribute";
    public const string GhostAttr = "Verifiable.Contracts.GhostAttribute";
    public const string PureAxiomAttr = "Verifiable.Contracts.PureAxiomAttribute";
    public const string CheckedArithmeticAttr = "Verifiable.Contracts.CheckedArithmeticAttribute";
    public const string UncheckedArithmeticAttr = "Verifiable.Contracts.UncheckedArithmeticAttribute";
    public const string NonDefaultAttr = "Verifiable.Contracts.NonDefaultAttribute";
    public const string GeneratedCodeAttr = "System.CodeDom.Compiler.GeneratedCodeAttribute";
    public const string SpecTypeName = "Verifiable.Contracts.Spec";

    public static bool HasAttribute(ISymbol symbol, string metadataFullName) =>
        symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == metadataFullName);

    public static bool IsSpecCall(IMethodSymbol method, string specMethodName) =>
        method.ContainingType?.ToDisplayString() == SpecTypeName && method.Name == specMethodName;

    /// <summary>True if <paramref name="call"/> binds to a <c>Verifiable.Contracts.Spec</c> method.</summary>
    public static bool BindsToSpec(SemanticModel model, InvocationExpressionSyntax call) =>
        model.SyntaxTree == call.SyntaxTree &&
        model.GetSymbolInfo(call).Symbol is IMethodSymbol { ContainingType: { } type } &&
        type.ToDisplayString() == SpecTypeName;

    /// <summary>
    /// True if this <c>Spec.Requires</c> / <c>Spec.RequiresWhen</c> call is a precondition: it sits in its member's
    /// leading contract block (see <see cref="LeadingContractBlock"/>).
    /// </summary>
    public static bool IsPrecondition(SemanticModel model, SyntaxNode call) =>
        call is InvocationExpressionSyntax inv &&
        LeadingContractBlock.Classify(inv, c => BindsToSpec(model, c), out _) == ContractPlacement.Leading;

    public static bool IsImmutableArrayType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named &&
        named.IsGenericType &&
        named.OriginalDefinition.ToDisplayString() == "System.Collections.Immutable.ImmutableArray<T>";

    public static bool IsNonDefaultParameter(IParameterSymbol param, bool globalNonDefault) =>
        IsImmutableArrayType(param.Type) && (globalNonDefault || HasAttribute(param, NonDefaultAttr));

    public static bool IsNonDefaultReturn(IMethodSymbol method, bool globalNonDefault) =>
        IsImmutableArrayType(method.ReturnType) &&
        (globalNonDefault || method.GetReturnTypeAttributes().Any(a => a.AttributeClass?.ToDisplayString() == NonDefaultAttr));

    public static bool IsNonDefaultMember(ISymbol member, INamedTypeSymbol? containingType, bool globalNonDefault)
    {
        var type = member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => null
        };
        if (!IsImmutableArrayType(type))
        {
            return false;
        }

        if (globalNonDefault || HasAttribute(member, NonDefaultAttr))
        {
            return true;
        }

        // Positional record parameters place [NonDefault] on the primary constructor parameter
        // (unless `[property: NonDefault]` was written explicitly).
        if (containingType is not null)
        {
            foreach (var ctor in containingType.InstanceConstructors)
            {
                foreach (var p in ctor.Parameters)
                {
                    if (string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase) &&
                        HasAttribute(p, NonDefaultAttr))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static bool IsConstrainedStruct(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        foreach (var attr in named.GetAttributes())
        {
            if (attr.AttributeClass is { IsGenericType: true } ac)
            {
                var defName = ac.ConstructedFrom.ToDisplayString();
                if (defName is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>")
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool HasInvariantOrRefinedContract(ITypeSymbol type)
    {
        if (IsConstrainedStruct(type))
        {
            return true;
        }

        for (var cur = type as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
        {
            if (HasAttribute(cur, InvariantAttr))
            {
                return true;
            }

            foreach (var member in cur.GetMembers())
            {
                if (member is IMethodSymbol or IPropertySymbol && HasAttribute(member, InvariantAttr))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool IsMustConsumeType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named && named.IsValueType && HasAttribute(named, MustConsumeAttr);

    /// <summary>
    /// Whether a value of <paramref name="type"/> is or holds a <c>[MustConsume]</c> token: the token type itself, or a
    /// type built from it, at any depth: <c>Nullable&lt;T&gt;</c>, tuples, arrays, and any generic type with a token in
    /// its type arguments (<c>Result&lt;Token, E&gt;</c>, <c>Task&lt;Token&gt;</c>, <c>List&lt;Token&gt;</c>, a user
    /// <c>Box&lt;Token&gt;</c>). Delegate types (<c>Func&lt;Token&gt;</c>) do not hold a token, they make or take one.
    /// </summary>
    public static bool ContainsMustConsumeElement(ITypeSymbol? type, out ITypeSymbol? foundType)
    {
        foundType = FindMustConsumeElement(type, depth: 0);
        return foundType is not null;
    }

    private static ITypeSymbol? FindMustConsumeElement(ITypeSymbol? type, int depth)
    {
        if (type is null || depth > 16)
        {
            return null;
        }

        if (IsMustConsumeType(type))
        {
            return type;
        }

        switch (type)
        {
            case IArrayTypeSymbol array:
                return FindMustConsumeElement(array.ElementType, depth + 1);
            case IPointerTypeSymbol pointer:
                return FindMustConsumeElement(pointer.PointedAtType, depth + 1);
            case INamedTypeSymbol named when named.TypeKind != TypeKind.Delegate:
                if (named.IsTupleType)
                {
                    foreach (var elem in named.TupleElements)
                    {
                        if (FindMustConsumeElement(elem.Type, depth + 1) is { } inTuple)
                        {
                            return inTuple;
                        }
                    }

                    return null;
                }

                for (var cur = named; cur is not null; cur = cur.ContainingType)
                {
                    foreach (var arg in cur.TypeArguments)
                    {
                        if (FindMustConsumeElement(arg, depth + 1) is { } inArg)
                        {
                            return inArg;
                        }
                    }
                }

                return null;
            default:
                return null;
        }
    }

    public static VerificationScope GetScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null; cur = cur.ContainingSymbol)
        {
            if (cur is INamespaceSymbol or IModuleSymbol)
            {
                break;
            }

            if (HasAttribute(cur, UnverifiableAttr))
            {
                return VerificationScope.None;
            }

            if (HasAttribute(cur, VerifiableAttr))
            {
                return VerificationScope.Verifiable;
            }

            if (HasAttribute(cur, VerifiableCandidateAttr))
            {
                return VerificationScope.Candidate;
            }

            if (cur is IAssemblySymbol)
            {
                return VerificationScope.None;
            }
        }

        // `[assembly: Verifiable]` does not pull in code a tool marked `[GeneratedCode]` (the output of the Regex and
        // System.Text.Json generators, a test SDK's entry point): it stays unverified, so verified code cannot call it
        // (VER006) and nothing claims it was proved. `[Verifiable]` written on it or on a containing type still wins.
        if (IsMarkedGeneratedCode(symbol))
        {
            return VerificationScope.None;
        }

        if (symbol.ContainingAssembly is { } asm)
        {
            if (HasAttribute(asm, VerifiableAttr))
            {
                return VerificationScope.Verifiable;
            }

            if (HasAttribute(asm, VerifiableCandidateAttr))
            {
                return VerificationScope.Candidate;
            }
        }

        return VerificationScope.None;
    }

    /// <summary>Whether <paramref name="symbol"/> or a type that contains it carries <c>[GeneratedCode]</c>.</summary>
    public static bool IsMarkedGeneratedCode(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol and not IAssemblySymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, GeneratedCodeAttr))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the analyzers leave <paramref name="symbol"/> out as generated code: it is declared in the Verifiable
    /// generators' own output (<see cref="IsVerifiableGeneratorOutput"/>), or it is a <c>[GeneratedRegex]</c> member, whose
    /// body the Regex generator writes (a hand-written body does not compile) and which the prover models as the regex.
    /// </summary>
    public static bool IsExemptGeneratedCode(ISymbol symbol)
    {
        if (IsGeneratedByVerifiableGenerators(symbol))
        {
            return true;
        }

        var target = symbol is IMethodSymbol { AssociatedSymbol: IPropertySymbol property } ? property : symbol;
        return TryGetGeneratedRegexAttribute(target, out _, out _);
    }

    /// <summary>The name Roslyn gives the folder of the Verifiable generators' output: the generator assembly's name.</summary>
    internal const string GeneratorAssemblyName = "Verifiable.Generators";

    /// <summary>The ends of the hint names the Verifiable generators give their files.</summary>
    private static readonly string[] GeneratorHintSuffixes =
    [
        ".Refined.g.cs", ".TypeAlias.g.cs", ".Gate.g.cs", ".Dated.g.cs", ".ValueTable.g.cs", ".Effects.g.cs",
        ".InboundPort.g.cs", ".MapTo.g.cs", ".ContractMetadata.g.cs"
    ];

    /// <summary>
    /// Whether <paramref name="tree"/> is a file one of the Verifiable generators added to the compilation. Roslyn
    /// names a generated file <c>&lt;base&gt;/Verifiable.Generators/Verifiable.Generators.&lt;Generator&gt;/&lt;hint name&gt;</c>,
    /// and the generators' hint names end in a known suffix (<c>.Refined.g.cs</c>, <c>.ValueTable.g.cs</c>, ...). Only such
    /// files are left out of analysis; any other file is analysed, even one named <c>*.g.cs</c> or headed
    /// <c>// &lt;auto-generated/&gt;</c>, so hand-written <c>[Verifiable]</c> code cannot opt out of proof by looking generated.
    /// </summary>
    public static bool IsVerifiableGeneratorOutput(SyntaxTree? tree)
    {
        var path = tree?.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var parts = path!.Split('/', '\\');
        if (parts.Length < 3)
        {
            return false;
        }

        var file = parts[parts.Length - 1];
        var generator = parts[parts.Length - 2];
        var assembly = parts[parts.Length - 3];
        if (!string.Equals(assembly, GeneratorAssemblyName, StringComparison.Ordinal) ||
            !generator.StartsWith(GeneratorAssemblyName + ".", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var suffix in GeneratorHintSuffixes)
        {
            if (file.EndsWith(suffix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="symbol"/> is declared in a file the Verifiable generators added (see <see cref="IsVerifiableGeneratorOutput"/>).</summary>
    public static bool IsGeneratedByVerifiableGenerators(ISymbol symbol)
    {
        foreach (var loc in symbol.Locations)
        {
            if (loc.IsInSource && IsVerifiableGeneratorOutput(loc.SourceTree))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSynthesizedRecordMember(ISymbol symbol)
    {
        if (symbol.IsImplicitlyDeclared)
        {
            return true;
        }

        if (symbol is IMethodSymbol method && method.ContainingType is { IsRecord: true })
        {
            if (method.Name is "<Clone>$" or "PrintMembers" or "Equals" or "GetHashCode" or "Deconstruct" or "op_Equality" or "op_Inequality" or "ToString")
            {
                return true;
            }
        }

        if (symbol is IPropertySymbol prop && prop.ContainingType is { IsRecord: true } && prop.Name == "EqualityContract")
        {
            return true;
        }

        return false;
    }

    public static bool IsMutableCollectionType(ITypeSymbol type, out string displayName)
    {
        if (type is IArrayTypeSymbol arr)
        {
            displayName = arr.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            var full = named.OriginalDefinition.ToDisplayString();
            if (full is
                "System.Collections.Generic.List<T>" or
                "System.Collections.Generic.Dictionary<TKey, TValue>" or
                "System.Collections.Generic.HashSet<T>" or
                "System.Collections.Generic.Queue<T>" or
                "System.Collections.Generic.Stack<T>" or
                "System.Collections.Generic.LinkedList<T>" or
                "System.Collections.Generic.SortedDictionary<TKey, TValue>" or
                "System.Collections.Generic.SortedList<TKey, TValue>" or
                "System.Collections.Generic.SortedSet<T>")
            {
                displayName = named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    public const string GeneratedRegexAttr = "System.Text.RegularExpressions.GeneratedRegexAttribute";

    public static bool TryGetGeneratedRegexAttribute(ISymbol symbol, out string pattern, out int options)
    {
        if (TryGetGeneratedRegexAttributeDirect(symbol, out pattern, out options))
        {
            return true;
        }

        // For partial methods, the attribute may be on the defining or implementing part.
        if (symbol is IMethodSymbol m)
        {
            if (m.PartialDefinitionPart is not null && !SymbolEqualityComparer.Default.Equals(m.PartialDefinitionPart, m) &&
                TryGetGeneratedRegexAttributeDirect(m.PartialDefinitionPart, out pattern, out options))
            {
                return true;
            }
            if (m.PartialImplementationPart is not null && !SymbolEqualityComparer.Default.Equals(m.PartialImplementationPart, m) &&
                TryGetGeneratedRegexAttributeDirect(m.PartialImplementationPart, out pattern, out options))
            {
                return true;
            }
        }

        pattern = string.Empty;
        options = 0;
        return false;
    }

    /// <summary>
    /// The <c>matchTimeoutMilliseconds</c> a <c>[GeneratedRegex]</c> member was given, when it is not infinite (-1). A
    /// finite timeout lets <c>IsMatch</c> throw <c>RegexMatchTimeoutException</c>, which the regex model does not
    /// represent, so the caller must reject it.
    /// </summary>
    public static bool HasFiniteGeneratedRegexTimeout(ISymbol symbol, out int timeoutMs)
    {
        timeoutMs = -1;
        var candidates = new List<ISymbol> { symbol };
        if (symbol is IMethodSymbol m)
        {
            if (m.PartialDefinitionPart is not null) candidates.Add(m.PartialDefinitionPart);
            if (m.PartialImplementationPart is not null) candidates.Add(m.PartialImplementationPart);
        }

        foreach (var candidate in candidates)
        {
            foreach (var attr in candidate.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != GeneratedRegexAttr || attr.AttributeConstructor is null) continue;
                var parameters = attr.AttributeConstructor.Parameters;
                for (var i = 0; i < parameters.Length && i < attr.ConstructorArguments.Length; i++)
                {
                    if (parameters[i].Name == "matchTimeoutMilliseconds" && attr.ConstructorArguments[i].Value is int ms && ms != -1)
                    {
                        timeoutMs = ms;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool TryGetGeneratedRegexAttributeDirect(ISymbol symbol, out string pattern, out int options)
    {
        pattern = string.Empty;
        options = 0;

        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == GeneratedRegexAttr &&
                attr.ConstructorArguments.Length >= 1 &&
                attr.ConstructorArguments[0].Value is string pat)
            {
                pattern = pat;
                if (attr.ConstructorArguments.Length >= 2 && attr.ConstructorArguments[1].Value is not null)
                {
                    options = Convert.ToInt32(attr.ConstructorArguments[1].Value);
                }
                return true;
            }
        }

        return false;
    }

    public static bool IsTrustedPureMethod(IMethodSymbol method)
    {
        if (HasAttribute(method, PureAxiomAttr))
        {
            return true;
        }

        if (HasAttribute(method, UnverifiableAttr))
        {
            return false;
        }

        if (TryGetGeneratedRegexAttribute(method, out _, out _))
        {
            return true;
        }

        if (GetScope(method) == VerificationScope.Verifiable)
        {
            return true;
        }

        var containingType = method.ContainingType;
        if (containingType is null)
        {
            return false;
        }

        if (IsConstrainedStruct(containingType))
        {
            return true;
        }

        if (method.MethodKind is MethodKind.BuiltinOperator or MethodKind.Conversion)
        {
            return true;
        }

        // An operator someone wrote in this compilation runs unproved code unless its type is [Verifiable] (checked above);
        // framework operators and the ones the compiler synthesizes for records are trusted.
        if (method.MethodKind == MethodKind.UserDefinedOperator && (method.IsImplicitlyDeclared || method.DeclaringSyntaxReferences.Length == 0))
        {
            return true;
        }

        if (StringIntrinsics.IsTrustedStringMethod(method))
        {
            return true;
        }

        if (Smt.CalendarArithmetic.IsTrustedCalendarMethod(method))
        {
            return true;
        }

        var ns = containingType.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        var typeFull = containingType.OriginalDefinition.ToDisplayString();

        // Default display names use C# aliases. Match pure helpers by symbol identity;
        // trusting whole primitive types would also admit culture-sensitive and mutating APIs.
        if (method.IsStatic && (containingType.SpecialType switch
        {
            SpecialType.System_Decimal => method.Name is "Abs" or "Min" or "Max" or "Clamp" or "Sign" or "Round" or "Truncate" or "Floor" or "Ceiling",
            SpecialType.System_Int32 or SpecialType.System_Int64 or
                SpecialType.System_UInt32 or SpecialType.System_UInt64 => method.Name is "Abs" or "Min" or "Max" or "Clamp" or "Sign",
            SpecialType.System_Char => method.Name is "IsDigit" or "IsLetter" or "IsWhiteSpace",
            _ => false
        }))
        {
            return true;
        }

        if (ns == "System.Collections.Immutable")
        {
            return typeFull switch
            {
                "System.Collections.Immutable.ImmutableArray" or
                "System.Collections.Immutable.ImmutableList" => method.Name is "Create",
                "System.Collections.Immutable.ImmutableArray<T>" or
                "System.Collections.Immutable.ImmutableList<T>" or
                "System.Collections.Immutable.IImmutableList<T>" => method.Name is
                    "Add" or "SetItem" or "RemoveAt" or "Insert" or
                    "get_Length" or "get_Count" or "get_IsEmpty" or "get_IsDefault" or "get_IsDefaultOrEmpty" or "get_Item" or
                    "GetEnumerator",
                "System.Collections.Immutable.ImmutableArray<T>.Enumerator" or
                "System.Collections.Immutable.ImmutableList<T>.Enumerator" => method.Name is "MoveNext" or "get_Current",
                "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or
                "System.Collections.Immutable.IImmutableDictionary<TKey, TValue>" => method.Name is
                    "ContainsKey" or "GetValueOrDefault" or "Add" or "SetItem" or "Remove" or "get_Count" or "get_Item",
                "System.Collections.Immutable.ImmutableHashSet<T>" or
                "System.Collections.Immutable.IImmutableSet<T>" => method.Name is
                    "Contains" or "Add" or "Remove" or "get_Count",
                _ => false
            };
        }

        if (typeFull == "System.Math")
        {
            return method.Name is "Abs" or "Min" or "Max" or "Clamp" or "Sign" or "DivRem" or "Round" or "Truncate" or "Floor" or "Ceiling";
        }

        if (typeFull is "System.Linq.Enumerable" or "System.Linq.ImmutableArrayExtensions")
        {
            return method.Name is "Any" or "All" or "Count" or "Where" or "Select" or "GroupBy";
        }

        if (typeFull == "System.Guid")
        {
            return method.Name is "Equals";
        }

        if (typeFull is
            "System.ValueTuple" or
            "System.Collections.Generic.KeyValuePair<TKey, TValue>" or
            "System.Collections.Generic.KeyValuePair" or
            "System.IComparable<T>" or
            "System.IEquatable<T>")
        {
            return true;
        }

        if (containingType.IsTupleType || containingType.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        return false;
    }

    public static bool IsNondeterministicMember(ISymbol symbol, out string display)
    {
        var containing = symbol.ContainingType?.OriginalDefinition.ToDisplayString() ?? string.Empty;
        var name = symbol.Name;

        if ((containing is "System.DateTime" or "System.DateTimeOffset") &&
            name is "Now" or "UtcNow" or "Today")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (containing == "System.Guid" && name is "NewGuid" or "CreateVersion7")
        {
            display = $"Guid.{name}()";
            return true;
        }

        if (containing is "System.Random" or "System.Security.Cryptography.RandomNumberGenerator" or "System.Diagnostics.Stopwatch" or "System.Environment" or "System.Console" or "System.AppContext")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if ((containing == "System.Globalization.CultureInfo" && name is "CurrentCulture" or "CurrentUICulture" or "InstalledUICulture") ||
            (containing == "System.TimeZoneInfo" && name == "Local"))
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (containing.StartsWith("System.IO.", StringComparison.Ordinal) ||
            containing == "System.Net.Http.HttpClient" ||
            containing == "System.Threading.Thread")
        {
            display = $"{symbol.ContainingType!.Name}.{name}";
            return true;
        }

        if (symbol is IFieldSymbol field && field.IsStatic && !field.IsReadOnly && !field.IsConst)
        {
            display = $"mutable static field {field.ContainingType?.Name}.{field.Name}";
            return true;
        }

        display = string.Empty;
        return false;
    }

    public static bool IsTrustedPropertyGetter(IPropertySymbol prop)
    {
        var getter = prop.GetMethod;
        if (getter is null)
        {
            return true;
        }

        if (IsTrustedPureMethod(getter) || HasAttribute(prop, PureAxiomAttr) || GetScope(prop) == VerificationScope.Verifiable)
        {
            return true;
        }

        var containingType = prop.ContainingType;
        if (containingType is null)
        {
            return false;
        }

        if (containingType.SpecialType == SpecialType.System_String && prop.Name is "Length" or "Empty" or "Chars")
        {
            return true;
        }

        var orig = containingType.OriginalDefinition.ToDisplayString();
        if (containingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
            orig is "Verifiable.Contracts.Unit" or "Verifiable.Contracts.Result<T, TError>" or
                "System.Collections.Generic.IReadOnlyList<T>" or "System.Collections.Generic.IReadOnlyCollection<T>" or
                "System.Linq.IGrouping<TKey, TElement>" or
                "System.DateOnly" or "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan")
        {
            return true;
        }

        if (orig.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal) &&
            prop.Name is "Empty" or "Length" or "Count" or "IsEmpty" or "IsDefault" or "IsDefaultOrEmpty" or "Item")
        {
            return true;
        }

        // Source-visible auto-properties and positional record parameters have no user-written getter body.
        if (!getter.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            foreach (var synRef in getter.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if ((syn is Microsoft.CodeAnalysis.CSharp.Syntax.AccessorDeclarationSyntax acc &&
                     acc.Body is null && acc.ExpressionBody is null) ||
                    syn is Microsoft.CodeAnalysis.CSharp.Syntax.ParameterSyntax)
                {
                    return true;
                }
            }

            return false;
        }

        // Metadata properties with [CompilerGenerated] getter (auto-properties / positional records).
        return getter.GetAttributes().Any(a => a.AttributeClass?.Name == "CompilerGeneratedAttribute");
    }
}
