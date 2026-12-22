using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// What the collection model must not take for granted (#152): a reference left at its default is null, not an empty
/// collection; a possibly-null source makes LINQ throw; an <c>IReadOnlyList&lt;T&gt;</c> or <c>IImmutableList&lt;T&gt;</c>
/// may be any implementation; and keys are compared the way .NET's default comparer compares them.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The interfaces a sequence can be seen through whose implementation is open: a parameter, field or call result of
    /// such a type may be a mutable or hand-written class whose reads differ, so it is not modelled as a sequence. A
    /// value known to be an <c>ImmutableList&lt;T&gt;</c> or <c>ImmutableArray&lt;T&gt;</c> keeps that type when it is
    /// converted to one (see <c>ContractExpressionTranslator.ConvertTo</c>).
    /// </summary>
    internal static bool IsOpenSequenceInterface(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true } named &&
        named.OriginalDefinition.ToDisplayString() is
            "System.Collections.Generic.IReadOnlyList<T>" or "System.Collections.Immutable.IImmutableList<T>";

    private static string OpenSequenceReason(ITypeSymbol type) =>
        $"'{type.ToDisplayString()}' may be any implementation (a mutable or hand-written list whose reads differ), so it is not modelled; " +
        "take an ImmutableList<T> or ImmutableArray<T> instead";

    /// <summary>Refuses a member, indexer, method or query on a value seen only through an open sequence interface.</summary>
    private static void ThrowIfOpenSequence(ITypeSymbol type, string what)
    {
        if (IsOpenSequenceInterface(type))
        {
            throw new ContractLoweringException($"{what} is not modelled: {OpenSequenceReason(type)}.");
        }
    }

    /// <summary>
    /// Where branches meet, a variable of an open sequence interface type may hold an <c>ImmutableList&lt;T&gt;</c> on one
    /// path and something else on another: the values have different sorts, so the merge is an opaque value of the
    /// interface (whatever it holds is not known), or null when no such merge is needed.
    /// </summary>
    private SmtTypedTerm? MergeOfDifferentSequenceKinds(IReadOnlyList<SmtTypedTerm> values, ITypeSymbol declared)
    {
        if (!IsOpenSequenceInterface(declared) || values.Select(v => _types.GetSort(v.Type)).Distinct(StringComparer.Ordinal).Count() < 2)
        {
            return null;
        }
        // Its parts are not null by its type only where every value's are (#342).
        var type = _translator.PartsKnownOfAll(values.Select(v => _translator.PartsAsKnown(v.Type, declared)).ToList());
        return FreshValue("phi_open", new SmtTypedTerm(_types.GetDefaultTerm(declared), type), AnyOf(values.Select(v => v.Term)));
    }

    /// <summary>
    /// Collections whose elements are known to keep their type's rules (#145): one that came in from outside (a
    /// parameter, <c>this</c>, a call's result, a field or element of one of those, a value a loop carries round, which
    /// is checked on every pass), and the names given to it, each with its depth in the value it came in with. A
    /// collection built in the method is not one of them: its elements are whatever was put in, and the solver sees
    /// those, so an element read from it is not assumed valid.
    /// </summary>
    private readonly Dictionary<string, int> _trustedContainers = new(StringComparer.Ordinal);

    private void TrustContainer(SmtTypedTerm value, int depth)
    {
        if (_withoutTypeRules == 0 &&
            (_types.TryGetSequenceInfo(value.Type, out _, out _, out _, out _) || _types.TryGetDictionaryInfo(value.Type, out _, out _, out _, out _)) &&
            !_trustedContainers.ContainsKey(value.Term))
        {
            _trustedContainers.Add(value.Term, depth);
        }
    }

    /// <summary>Gives <paramref name="name"/>, another name of the collection <paramref name="term"/>, the trust of it.</summary>
    private void CopyTrust(string term, string name)
    {
        if (_trustedContainers.TryGetValue(term, out var depth)) _trustedContainers[name] = depth;
    }

    /// <summary>Trusts <paramref name="name"/>, a choice between collections, when every one is trusted, at the depth of the deepest.</summary>
    private void TrustChoice(string name, IEnumerable<string> terms)
    {
        var depth = 0;
        foreach (var term in terms)
        {
            if (!_trustedContainers.TryGetValue(term, out var found)) return;
            depth = Math.Max(depth, found);
        }

        _trustedContainers[name] = depth;
    }

    /// <summary>
    /// An element read from <paramref name="container"/> keeps its type's rules only when the container is trusted. The
    /// element is one level below the container, however it is read (#402).
    /// </summary>
    private void EmitElementAssumptionsIfTrusted(SmtTypedTerm container, string guardCond, SmtTypedTerm element, Location loc)
    {
        if (_trustedContainers.TryGetValue(container.Term, out var depth))
        {
            var level = _walkLevel;
            _walkLevel = depth + 1;
            try
            {
                EmitOnDemandElementAssumptions(guardCond, element, loc);
            }
            finally
            {
                _walkLevel = level;
            }
        }
        else if (_knownElementContainers.TryGetValue(container.Term, out var known) && _inSpecQuantifierDepth == 0 && _inQuantifierDepth == 0)
        {
            AssumeKnownElement(guardCond, element, known, loc);
        }
    }

    /// <summary>
    /// A LINQ source (or a <c>foreach</c> collection, or the dictionary of an extension call) that may be null: the call
    /// throws <c>ArgumentNullException</c> (#152), so the source must be proved non-null under the path condition, like
    /// a member access (#150: no longer by looking for its name in the path condition).
    /// </summary>
    private void CheckSourceNotNull(IOperation source, SmtTypedTerm value, string gamma, string what, bool emitObligations)
    {
        var op = source;
        while (op is IArgumentOperation arg) op = arg.Value;
        // The goal is set always, not where the source looks nullable: a source from code where annotations are off is
        // "not null" to C#'s analysis (#268). One known not to be null (a parameter, a collection built here) proves it.
        // A collection seen as an interface keeps its own term, so its own null is the one to test.
        value = OwnTypedValue(op, value);
        if (SourceHasNullGoal(value) && ChecksThrowingOperations(emitObligations))
        {
            var nullTerm = GetOrDeclareNullRefTerm(value.Type);
            EmitSafetyObligation("Precondition", $"Source must be non-null for {what}", op.Syntax.GetLocation(), gamma,
                $"(not (= {value.Term} {nullTerm}))", $"{what} on a possibly-null '{value.Type.Name}' throws when it is null.");
        }
    }

    /// <summary>
    /// Whether a source has a null goal: its null is modelled (a record, a class, a collection; not one seen as an
    /// interface, whose reads are refused), and it is not known not to be null or built here.
    /// </summary>
    private bool SourceHasNullGoal(SmtTypedTerm value)
    {
        var modelled = _types.TryGetNullTerm(value.Type, out _) || TryGetCollectionCount(value.Type, out _);
        return modelled && value.Type.TypeKind != TypeKind.Interface && !_knownNonNullTerms.Contains(value.Term) && !IsBuiltCollection(value);
    }

    /// <summary>
    /// The value C# gives a <paramref name="type"/> before anything is stored in it (#152): null for a reference type
    /// (other than a string, which has its own null), and for a struct every field at its own default. An
    /// <c>ImmutableArray&lt;T&gt;</c> default is <c>IsDefault</c>, as the type system models it.
    /// </summary>
    private SmtTypedTerm ZeroValue(ITypeSymbol type, string what) =>
        new(ZeroTerm(type, what, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)), type);

    private string ZeroTerm(ITypeSymbol type, string what, HashSet<ITypeSymbol> seen)
    {
        if (type.IsReferenceType && type.SpecialType != SpecialType.System_String)
        {
            return GetOrDeclareNullRefTerm(type);
        }

        if (!type.IsValueType || type.TypeKind == TypeKind.Enum ||
            _types.TryGetNullableInfo(type, out _, out _, out _) ||
            !_types.TryGetComposite(type, out var comp) || comp is null || comp.Fields.Count == 0 ||
            !seen.Add(type))
        {
            return _types.GetDefaultTerm(type);
        }

        try
        {
            var args = comp.Fields.Select((f, i) =>
                i < comp.FieldSorts.Count && comp.FieldSorts[i] == "Int" && _types.GetSort(f.Type) != "Int"
                    ? "0"
                    : ZeroFieldTerm(type, f, what, seen));
            return $"({comp.ConstructorName} {string.Join(" ", args)})";
        }
        finally
        {
            seen.Remove(type);
        }
    }

    /// <summary>
    /// A stored field left at its default by <paramref name="what"/>. A reference-type field is then null; the model
    /// can say so only for a field declared nullable (whose reads must check for null), so a field that is not is refused
    /// instead of being read as an empty collection or a default object (#152).
    /// </summary>
    private string ZeroFieldTerm(ITypeSymbol owner, SmtFieldInfo field, string what, HashSet<ITypeSymbol>? seen = null)
    {
        // A field of a type parameter is null too, for a type argument that is a reference type (#268): unless the type
        // parameter can only be a value type, or the field is declared `T?`, its readers take it as not null.
        var resolved = _types.Resolve(field.Type);
        var mayBeReference = resolved.IsReferenceType ||
                             resolved is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false } && !resolved.IsValueType;
        if (mayBeReference && resolved.SpecialType != SpecialType.System_String &&
            field.Type.NullableAnnotation != NullableAnnotation.Annotated)
        {
            throw new ContractLoweringException(
                $"{what} leaves '{owner.Name}.{field.Name}' null, but it is a '{field.Type.ToDisplayString()}' that is not declared nullable, " +
                "and reading it would throw; the model does not represent that null. Set it (through a constructor or an initializer), or declare it nullable.");
        }

        return ZeroTerm(field.Type, what, seen ?? new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
    }

    /// <summary>
    /// The slots (by accessor) that an object initializer written at <paramref name="objCreate"/> assigns: those of the
    /// members the compiler bound, not those named like them (#249). A member the semantic model does not bind is matched
    /// by name, unless two slots share that name.
    /// </summary>
    private HashSet<string> InitializerSlots(IObjectCreationOperation objCreate, SmtCompositeInfo comp, ITypeSymbol type)
    {
        var slots = new HashSet<string>(StringComparer.Ordinal);
        if (objCreate.Syntax is Microsoft.CodeAnalysis.CSharp.Syntax.BaseObjectCreationExpressionSyntax { Initializer: { } init })
        {
            var model = _compilation.ContainsSyntaxTree(init.SyntaxTree) ? _compilation.GetSemanticModel(init.SyntaxTree) : null;
            foreach (var e in init.Expressions)
            {
                if (e is Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax { Left: Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax id })
                {
                    var slot = model?.GetSymbolInfo(id).Symbol is { } member
                        ? InitializerProjection.AssignedSlot(comp, type, member, out _)
                        : comp.SlotNamed(id.Identifier.ValueText, $"The initializer of '{type.Name}'");
                    if (slot is not null) slots.Add(slot.AccessorName);
                }
            }
        }
        return slots;
    }

    /// <summary>
    /// Why the keys of a dictionary or set, or of a <c>GroupBy</c>, are not compared by the model as .NET's default
    /// comparer for <paramref name="keyType"/> compares them, or null when they are. A map's keys are SMT values, so two
    /// keys are one exactly when their terms are equal: that is wrong for a <c>DateTimeOffset</c> (one instant at two
    /// offsets is one key), for an immutable collection (compared by reference) and for anything else whose equality the
    /// model does not hold.
    /// </summary>
    private string? KeyEqualityReason(ITypeSymbol keyType, bool groupBy, bool hashed)
    {
        var t = UnwrapNullable(keyType);
        if (t is ITypeParameterSymbol tp)
        {
            // Any type may stand for T: a class compared by reference, a double (0.0 under -0.0), a DateTimeOffset, a type with its own Equals.
            return $"the keys are of type parameter '{tp.Name}', whose default comparer is not known";
        }
        if (t is INamedTypeSymbol named && Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition).StartsWith("System.Collections.Immutable.", StringComparison.Ordinal))
        {
            return $"'{t.Name}' is compared by reference, not by its items";
        }
        if (IsOpenSequenceInterface(t) || InitializerProjection.UsesReferenceEquality(t) || t.TypeKind == TypeKind.Interface)
        {
            return $"'{t.Name}' is compared by reference";
        }
        if (_structure.EqualityReason(t, viaOperator: false) is { } reason)
        {
            return reason;
        }
        // A hashed set or dictionary, Distinct and GroupBy find a key by its hash code first; a sorted one only compares.
        if (hashed && _structure.HashCodeReason(t) is { } hashReason)
        {
            return hashReason;
        }
        // A GroupBy compares keys with the formula EqualityTerm builds (by instant for a DateTimeOffset); a dictionary or
        // set indexes an SMT array by the key's term, which would hold one instant at two offsets as two keys.
        if (!groupBy && ContainsDateTimeOffset(t, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)))
        {
            return $"'{t.Name}' keys are equal when their instants are, whatever their offsets, which the model of a map does not hold; key by UtcTicks instead";
        }
        // Likewise a key holding a double or float (#127): .NET finds 0.0 under -0.0 (and NaN under NaN), a map's SMT keys
        // tell the zeros apart. A GroupBy compares keys with double.Equals, which EqualityTerm models.
        if (!groupBy && _types.ContainsFloatingPoint(t))
        {
            return $"'{t.Name}' holds a double or float, and .NET finds 0.0 under -0.0, which the model of a map does not hold; key by another type";
        }
        return null;
    }

    /// <param name="keyType">The type of the keys.</param>
    /// <param name="what">The operation, as the refusal names it.</param>
    /// <param name="groupBy">Whether keys are compared as a GroupBy compares them (see <see cref="KeyEqualityReason"/>).</param>
    /// <param name="collection">The set or dictionary the keys are in: a sorted one never hashes them.</param>
    /// <param name="hashed">Whether the operation hashes the keys (a hashed set or dictionary, Distinct, GroupBy) rather than only comparing them (Contains on a list).</param>
    private void ThrowIfKeyEqualityUnmodeled(ITypeSymbol keyType, string what, bool groupBy = false, ITypeSymbol? collection = null, bool hashed = true)
    {
        if (KeyEqualityReason(keyType, groupBy, hashed && (collection is null || !IsSortedCollection(collection))) is { } reason)
        {
            throw new ContractLoweringException($"{what} is not modelled: {reason}.");
        }
    }
}
