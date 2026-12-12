using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>What makes an <see cref="ExecutedCall"/>.</summary>
internal enum ExecutedCallKind
{
    /// <summary>A call written in the source (<c>F(x)</c>, <c>x.M()</c>), including the <c>Add</c> of a collection initializer.</summary>
    Invocation,

    /// <summary>A user-defined operator or conversion (<c>a + b</c>, <c>(T)x</c>, <c>x++</c>, <c>x += y</c>).</summary>
    Operator,

    /// <summary>The <c>get</c> accessor of a property or indexer that is read.</summary>
    Getter,

    /// <summary>The constructor that <c>new T(...)</c> runs.</summary>
    Construction,

    /// <summary>The <c>set</c>/<c>init</c> accessor of a property or indexer that is assigned: an assignment, an object or <c>with</c> initializer, <c>x.P += 1</c>, <c>x.P++</c>, a deconstruction into it.</summary>
    Setter,

    /// <summary>The <c>Dispose()</c> a <c>using</c> statement or declaration calls on the way out.</summary>
    Dispose,

    /// <summary>The <c>ToString()</c> of an operand of a string concatenation (<c>"a" + x</c>, <c>s += x</c>) or of an interpolation hole.</summary>
    ToString,

    /// <summary>The <c>GetEnumerator()</c>, <c>MoveNext()</c>, <c>Current</c> and <c>Dispose()</c> a <c>foreach</c> calls.</summary>
    Enumeration,

    /// <summary>The <c>Deconstruct</c> a deconstruction (<c>var (a, b) = x</c>) or a positional pattern (<c>x is (1, 2)</c>) calls.</summary>
    Deconstruct,

    /// <summary>The clone method a <c>with</c> expression on a record class calls.</summary>
    Clone,

    /// <summary>The length, indexer and <c>Slice</c> members a list pattern or an index with <c>^</c> or a range calls.</summary>
    PatternMember,
}

/// <summary>
/// One call the program makes when it runs an operation (#315, #316, #317): a call written in the source, or one the
/// compiler adds that is not written as a call. <see cref="Method"/> is the member that runs, or null when it cannot be
/// named because it is chosen at run time (a virtual member of a type that may have subclasses, a member of an interface or
/// a type parameter); <see cref="Shown"/> names it then. <see cref="Why"/> says what makes the call, for a diagnostic.
/// <see cref="KnownExactly"/> says that <see cref="Method"/> is the member that runs even when it is virtual: the type of
/// the object is known exactly (a struct, a sealed class, the object a <c>new</c> creates), or the call is through <c>base.</c>.
/// </summary>
internal readonly record struct ExecutedCall(ExecutedCallKind Kind, IMethodSymbol? Method, IOperation Site, string Shown, string Why, bool KnownExactly = false)
{
    /// <summary>
    /// A call written as one, which the gatekeeper already checks where it is written (the call, the operator, the property
    /// read). Every other kind is a call the source does not show, checked through this list.
    /// </summary>
    public bool IsWrittenCall => Kind is ExecutedCallKind.Invocation or ExecutedCallKind.Operator or ExecutedCallKind.Getter;
}

/// <summary>
/// Every call an operation makes as the program runs it, written or not (#315, #316, #317). The C# compiler runs code that
/// is never written as a call: the <c>Dispose()</c> of a <c>using</c>, the <c>ToString()</c> of a string concatenation, the
/// <c>init</c> accessor of an object initializer, the members a <c>foreach</c> calls, a <c>Deconstruct</c>, a record's clone.
/// Each such call must get every check a written call gets, so the checks take their calls from this one list: the
/// gatekeeper (<c>VER006</c> for a call to code that was not checked), the call graph that finds recursion
/// (<c>CfgSsaLowerer.CalledSourceMethods</c>), and the lowerer, which models each one as a call or refuses it. A new kind of
/// hidden call is added here, and every check sees it.
/// </summary>
internal static class ExecutedCalls
{
    /// <summary>
    /// The calls <paramref name="op"/> itself makes (not those of the operations inside it, which are listed for them). A
    /// call of a <c>Spec</c> member is not listed: a contract is a fact the prover reads, not code that runs.
    /// </summary>
    public static IEnumerable<ExecutedCall> Of(IOperation op)
    {
        switch (op)
        {
            case IInvocationOperation inv:
                if (!IsSpecMember(inv.TargetMethod))
                {
                    yield return new(ExecutedCallKind.Invocation, inv.TargetMethod, op, Show(inv.TargetMethod), "the call");
                }

                break;

            case IObjectCreationOperation { Constructor: { } ctor }:
                yield return new(ExecutedCallKind.Construction, ctor, op, $"new {Show(ctor.ContainingType)}(...)", "the construction runs its constructor");
                break;

            case IPropertyReferenceOperation prop:
                var (reads, writes) = AccessOf(prop);
                if (reads && prop.Property.GetMethod is { } getter)
                {
                    yield return new(ExecutedCallKind.Getter, getter, op, Show(getter), "the read of the property runs its 'get' accessor");
                }

                if (writes && prop.Property.SetMethod is { } written && SetterThatRuns(prop, written) is var (setter, exactly))
                {
                    yield return new(ExecutedCallKind.Setter, setter, op, Show(setter),
                        $"the assignment of '{prop.Property.Name}' runs its '{(setter.IsInitOnly ? "init" : "set")}' accessor", exactly);
                }

                break;

            case IWithOperation { CloneMethod: { } clone }:
                yield return new(ExecutedCallKind.Clone, clone, op, Show(clone), "the 'with' expression copies the record with its clone method");
                break;

            case IUsingOperation usingOp:
                foreach (var call in DisposeCalls(usingOp, usingOp.Resources, usingOp.IsAsynchronous))
                {
                    yield return call;
                }

                break;

            case IUsingDeclarationOperation usingDecl:
                foreach (var call in DisposeCalls(usingDecl, usingDecl.DeclarationGroup, usingDecl.IsAsynchronous))
                {
                    yield return call;
                }

                break;

            case IForEachLoopOperation forEach:
                foreach (var call in EnumerationCalls(forEach))
                {
                    yield return call;
                }

                break;

            case IDeconstructionAssignmentOperation deconstruction when DeconstructionInfoOf(deconstruction.SemanticModel, deconstruction.Syntax) is { } info:
                foreach (var method in DeconstructMethods(info))
                {
                    yield return new(ExecutedCallKind.Deconstruct, method, op, Show(method), "the deconstruction calls Deconstruct");
                }

                break;

            case IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol deconstruct }:
                yield return new(ExecutedCallKind.Deconstruct, deconstruct, op, Show(deconstruct), "the positional pattern calls Deconstruct");
                break;

            case IListPatternOperation listPattern:
                foreach (var call in PatternMemberCalls(op, listPattern.LengthSymbol, listPattern.IndexerSymbol, "the list pattern"))
                {
                    yield return call;
                }

                break;

            case ISlicePatternOperation { SliceSymbol: { } slice }:
                foreach (var call in PatternMemberCalls(op, slice, null, "the slice pattern"))
                {
                    yield return call;
                }

                break;

            case IImplicitIndexerReferenceOperation implicitIndexer:
                foreach (var call in PatternMemberCalls(op, implicitIndexer.LengthSymbol, implicitIndexer.IndexerSymbol, "the index with '^' or a range"))
                {
                    yield return call;
                }

                break;

            case IInterpolationOperation hole:
                if (ToStringCall(op, hole.Expression, "the interpolated string formats it with its ToString()") is { } holeCall)
                {
                    yield return holeCall;
                }

                break;
        }

        if (OperatorMethodOf(op) is { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } operatorMethod)
        {
            yield return new(ExecutedCallKind.Operator, operatorMethod, op, Show(operatorMethod), "the operator");
        }

        foreach (var operand in ConcatenatedOperands(op))
        {
            if (ToStringCall(op, operand, "the string concatenation formats it with its ToString()") is { } concatCall)
            {
                yield return concatCall;
            }
        }
    }

    /// <summary>The user-defined operator or conversion <paramref name="op"/> calls, if any.</summary>
    public static IMethodSymbol? OperatorMethodOf(IOperation op) => op switch
    {
        IBinaryOperation bin => bin.OperatorMethod,
        IUnaryOperation un => un.OperatorMethod,
        IConversionOperation { Conversion.IsUserDefined: true } conv => conv.OperatorMethod,
        ICompoundAssignmentOperation ca => ca.OperatorMethod,
        IIncrementOrDecrementOperation inc => inc.OperatorMethod,
        _ => null
    };

    /// <summary>
    /// Whether <paramref name="prop"/> is read, written or both: the target of an assignment (or of a deconstruction, or of
    /// an object or <c>with</c> initializer) is written, of a compound assignment, <c>??=</c>, <c>++</c> or <c>--</c> read and
    /// written; anything else read.
    /// </summary>
    public static (bool Reads, bool Writes) AccessOf(IPropertyReferenceOperation prop) => prop.Parent switch
    {
        ISimpleAssignmentOperation sa when ReferenceEquals(sa.Target, prop) => (false, true),
        ICompoundAssignmentOperation ca when ReferenceEquals(ca.Target, prop) => (true, true),
        ICoalesceAssignmentOperation co when ReferenceEquals(co.Target, prop) => (true, true),
        IIncrementOrDecrementOperation => (true, true),
        IDeconstructionAssignmentOperation => (false, true),
        ITupleOperation tuple when IsDeconstructionTarget(tuple) => (false, true),
        _ => (true, false)
    };

    /// <summary>A tuple that is (part of) the target of a deconstruction: <c>(x.P, y) = value</c>.</summary>
    private static bool IsDeconstructionTarget(ITupleOperation tuple)
    {
        IOperation current = tuple;
        while (current.Parent is ITupleOperation or IDeclarationExpressionOperation)
        {
            current = current.Parent;
        }

        return current.Parent is IDeconstructionAssignmentOperation da && ReferenceEquals(da.Target, current);
    }

    /// <summary>
    /// The operands of <paramref name="op"/> that a string concatenation formats: those of <c>a + b</c> and <c>s += x</c>
    /// on strings (C# calls each one's <c>ToString()</c>, after the conversions it adds to <see langword="object"/>).
    /// </summary>
    public static IEnumerable<IOperation> ConcatenatedOperands(IOperation op)
    {
        var (kind, left, right, type) = op switch
        {
            IBinaryOperation bin => (bin.OperatorKind, bin.LeftOperand, bin.RightOperand, bin.Type),
            ICompoundAssignmentOperation ca => (ca.OperatorKind, ca.Target, ca.Value, ca.Type),
            _ => (BinaryOperatorKind.None, null, null, null)
        };
        if (kind != BinaryOperatorKind.Add || type?.SpecialType != SpecialType.System_String || left is null || right is null)
        {
            return [];
        }

        return [left, right];
    }

    /// <summary>
    /// The type whose <c>ToString()</c> formats <paramref name="operand"/>: its own type, under the implicit conversions C#
    /// adds, and the value type of a <c>Nullable&lt;T&gt;</c>. Null for a string or the <see langword="null"/> literal,
    /// which are not formatted.
    /// </summary>
    public static ITypeSymbol? FormattedType(IOperation? operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conv)
        {
            operand = conv.Operand;
        }

        var type = operand?.Type;
        if (type is null || type.SpecialType == SpecialType.System_String)
        {
            return null;
        }

        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
    }

    private static ExecutedCall? ToStringCall(IOperation site, IOperation operand, string why)
    {
        if (FormattedType(operand) is not { } type)
        {
            return null;
        }

        return new ExecutedCall(ExecutedCallKind.ToString, FindToString(type), site, $"{type.Name}.ToString(...)", why, KnownExactly: true); // FindToString names only the one that runs
    }

    /// <summary>True for <c>object.ToString</c> and the methods that override it, directly or through other overrides.</summary>
    private static bool OverridesObjectToString(IMethodSymbol method)
    {
        var m = method;
        while (m.OverriddenMethod is { } overridden)
        {
            m = overridden;
        }

        return m.ContainingType?.SpecialType == SpecialType.System_Object;
    }

    /// <summary>
    /// The parameterless <c>ToString</c> a value of <paramref name="type"/> runs, or null when it is not known: chosen at run
    /// time, for a type parameter, an interface, or a virtual <c>ToString</c> of a class that may have subclasses.
    /// </summary>
    public static IMethodSymbol? FindToString(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol || type.TypeKind == TypeKind.Interface)
        {
            return null; // dispatched at run time
        }

        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            // Only a method in the override chain of object.ToString runs: a `new string ToString()` (or a `new virtual`
            // one and its overrides) hides the name but not the virtual call the concatenation makes (#249).
            var found = cur.GetMembers("ToString").OfType<IMethodSymbol>()
                .FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0 && OverridesObjectToString(m));
            if (found is not null)
            {
                // A virtual ToString of a type that may have subclasses can be overridden by code not seen here.
                return found.IsVirtual || found.IsAbstract || (found.IsOverride && !found.IsSealed && !type.IsSealed && !type.IsValueType)
                    ? null
                    : found;
            }
        }

        return null;
    }

    /// <summary>
    /// The <c>Dispose()</c> calls of a <c>using</c>: one for each resource, on the type of the resource. It is known for a
    /// struct or a sealed class; for any other type the runtime object's own <c>Dispose</c> runs.
    /// </summary>
    private static IEnumerable<ExecutedCall> DisposeCalls(IOperation site, IOperation resources, bool isAsynchronous)
    {
        var why = isAsynchronous ? "the 'await using' disposes it on the way out" : "the 'using' disposes it on the way out";
        foreach (var type in ResourceTypes(resources))
        {
            var name = isAsynchronous ? "DisposeAsync" : "Dispose";
            // DisposeOf names a member only for a struct or a sealed class, whose Dispose is the one that runs.
            yield return new(ExecutedCallKind.Dispose, isAsynchronous ? null : DisposeOf(type), site, $"{type.Name}.{name}()", why, KnownExactly: true);
        }
    }

    private static IEnumerable<ITypeSymbol> ResourceTypes(IOperation resources)
    {
        if (resources is IVariableDeclarationGroupOperation group)
        {
            foreach (var declarator in group.Declarations.SelectMany(d => d.Declarators))
            {
                yield return declarator.Symbol.Type;
            }

            yield break;
        }

        var resource = resources;
        while (resource is IConversionOperation { IsImplicit: true } conv)
        {
            resource = conv.Operand;
        }

        if (resource.Type is { } type)
        {
            yield return type;
        }
    }

    /// <summary>
    /// The <c>Dispose()</c> a <c>using</c> runs on a resource of <paramref name="type"/>: a ref struct's own (the pattern), or
    /// the type's implementation of <c>IDisposable.Dispose</c>. Null when the runtime object's type decides it.
    /// </summary>
    public static IMethodSymbol? DisposeOf(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (!type.IsValueType && !type.IsSealed || type is ITypeParameterSymbol || type.TypeKind == TypeKind.Interface)
        {
            return null;
        }

        if (type.IsRefLikeType)
        {
            return type.GetMembers("Dispose").OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 0);
        }

        var disposable = type.AllInterfaces.FirstOrDefault(i => i.SpecialType == SpecialType.System_IDisposable);
        return disposable?.GetMembers("Dispose").OfType<IMethodSymbol>().FirstOrDefault() is { } dispose
            ? type.FindImplementationForInterfaceMember(dispose) as IMethodSymbol
            : null;
    }

    /// <summary>
    /// The members a <c>foreach</c> calls: <c>GetEnumerator()</c>, <c>MoveNext()</c>, the <c>Current</c> getter and, for a
    /// disposable enumerator, <c>Dispose()</c>, and the <c>Deconstruct</c> of a deconstructing loop variable. Each is the
    /// member the compiler bound, or, where that is an interface's, the implementation a struct or sealed class has.
    /// </summary>
    private static IEnumerable<ExecutedCall> EnumerationCalls(IForEachLoopOperation forEach)
    {
        if (forEach.SemanticModel is not { } model || forEach.Syntax is not CommonForEachStatementSyntax syntax)
        {
            yield break;
        }

        var info = model.GetForEachStatementInfo(syntax);
        var collection = forEach.Collection;
        while (collection is IConversionOperation { IsImplicit: true } conv)
        {
            collection = conv.Operand;
        }

        var getEnumerator = Exact(collection.Type, info.GetEnumeratorMethod);
        var enumeratorType = getEnumerator?.ReturnType ?? info.GetEnumeratorMethod?.ReturnType;
        foreach (var (member, name) in new[]
                 {
                     (getEnumerator, "GetEnumerator()"),
                     (Exact(enumeratorType, info.MoveNextMethod), "MoveNext()"),
                     (Exact(enumeratorType, info.CurrentProperty?.GetMethod), "Current"),
                     (Exact(enumeratorType, info.DisposeMethod), "Dispose()"),
                 })
        {
            if (member is not null)
            {
                var exactly = IsExactType(ReferenceEquals(member, getEnumerator) ? collection.Type : enumeratorType);
                yield return new(ExecutedCallKind.Enumeration, member, forEach, $"{member.ContainingType?.Name}.{name}", $"the 'foreach' calls {name}", exactly);
            }
        }

        if (syntax is ForEachVariableStatementSyntax deconstructing && model.GetDeconstructionInfo(deconstructing) is var deconstruction)
        {
            foreach (var method in DeconstructMethods(deconstruction))
            {
                yield return new(ExecutedCallKind.Deconstruct, method, forEach, Show(method), "the 'foreach' deconstructs each item with Deconstruct");
            }
        }
    }

    /// <summary>
    /// The accessor an assignment of <paramref name="prop"/> runs: the written one through <c>base.</c> (no virtual call), the
    /// created type's own in the initializer of a <c>new</c> (its type is exact), and otherwise the override of the receiver's
    /// type when that type is exact (<see cref="Exact"/>). A <c>with</c> copies the runtime type, which may be a subclass.
    /// </summary>
    private static (IMethodSymbol Setter, bool KnownExactly) SetterThatRuns(IPropertyReferenceOperation prop, IMethodSymbol setter)
    {
        if (prop.Instance?.Syntax is BaseExpressionSyntax)
        {
            return (setter, true);
        }

        if (prop.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } &&
            prop.Parent is ISimpleAssignmentOperation { Parent: IObjectOrCollectionInitializerOperation { Parent: IObjectCreationOperation { Type: { } created } } })
        {
            return (Smt.CfgSsaLowerer.ExactImplementation(created, setter) ?? setter, true);
        }

        return (Exact(prop.Instance?.Type, setter) ?? setter, IsExactType(prop.Instance?.Type));
    }

    private static bool IsExactType(ITypeSymbol? type) => type is not null and not ITypeParameterSymbol && (type.IsValueType || type.IsSealed);

    /// <summary>
    /// The member of <paramref name="type"/> that runs for <paramref name="member"/> when it is an interface's or virtual and
    /// <paramref name="type"/> is a struct or a sealed class; <paramref name="member"/> itself otherwise.
    /// </summary>
    private static IMethodSymbol? Exact(ITypeSymbol? type, IMethodSymbol? member)
    {
        if (member is null || type is null || !(type.IsValueType || type.IsSealed) ||
            !(member.ContainingType?.TypeKind == TypeKind.Interface || member.IsVirtual || member.IsAbstract || member.IsOverride))
        {
            return member;
        }

        return Smt.CfgSsaLowerer.ExactImplementation(type, member) ?? member;
    }

    private static DeconstructionInfo? DeconstructionInfoOf(SemanticModel? model, SyntaxNode syntax) => (model, syntax) switch
    {
        ({ } m, AssignmentExpressionSyntax assignment) => m.GetDeconstructionInfo(assignment),
        ({ } m, ForEachVariableStatementSyntax forEach) => m.GetDeconstructionInfo(forEach),
        _ => null
    };

    private static IEnumerable<IMethodSymbol> DeconstructMethods(DeconstructionInfo info)
    {
        if (info.Method is { } method)
        {
            yield return method;
        }

        foreach (var nested in info.Nested)
        {
            foreach (var inner in DeconstructMethods(nested))
            {
                yield return inner;
            }
        }
    }

    private static IEnumerable<ExecutedCall> PatternMemberCalls(IOperation site, ISymbol? length, ISymbol? indexer, string what)
    {
        foreach (var symbol in new[] { length, indexer })
        {
            var method = symbol switch
            {
                IPropertySymbol property => property.GetMethod,
                IMethodSymbol m => m,
                _ => null
            };
            if (method is not null)
            {
                yield return new(ExecutedCallKind.PatternMember, method, site, Show(method), $"{what} calls it");
            }
        }
    }

    private static bool IsSpecMember(IMethodSymbol method) =>
        string.Equals(Shared.CheckedCodeRules.ContractsName(method.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal);

    private static string Show(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static string Show(IMethodSymbol method) =>
        method.AssociatedSymbol is IPropertySymbol property
            ? $"{method.ContainingType?.Name}.{property.Name}"
            : $"{method.ContainingType?.Name}.{method.Name}(...)";

    // ---- the members a virtual call may run ----

    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<IMethodSymbol, List<IMethodSymbol>>> Implementations = new();

    /// <summary>
    /// The methods with source in <paramref name="compilation"/> that a call of <paramref name="method"/> may run in its
    /// place: for a virtual, abstract or overriding member, each override of it (directly or through other overrides); for
    /// a member of an interface, each implementation of it (#317). A call through a base type or an interface runs the
    /// runtime object's member, which the call graph must count as called too, so a cycle through it needs a measure.
    /// </summary>
    public static IReadOnlyList<IMethodSymbol> SourceImplementations(Compilation compilation, IMethodSymbol method)
    {
        var definition = method.OriginalDefinition;
        if (!(definition.IsVirtual || definition.IsAbstract || definition.IsOverride || definition.ContainingType?.TypeKind == TypeKind.Interface))
        {
            return [];
        }

        var index = Implementations.GetValue(compilation, BuildIndex);
        return index.TryGetValue(definition, out var found) ? found : [];
    }

    private static ConcurrentDictionary<IMethodSymbol, List<IMethodSymbol>> BuildIndex(Compilation compilation)
    {
        var index = new Dictionary<IMethodSymbol, List<IMethodSymbol>>(SymbolEqualityComparer.Default);
        void Add(IMethodSymbol key, IMethodSymbol implementation)
        {
            var k = key.OriginalDefinition;
            if (!index.TryGetValue(k, out var list))
            {
                list = [];
                index[k] = list;
            }

            if (!list.Contains(implementation, SymbolEqualityComparer.Default))
            {
                list.Add(implementation);
            }
        }

        foreach (var type in SourceTypes(compilation.Assembly.GlobalNamespace))
        {
            foreach (var member in type.GetMembers().OfType<IMethodSymbol>())
            {
                for (var overridden = member.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                {
                    Add(overridden, member);
                }
            }

            foreach (var iface in type.AllInterfaces)
            {
                foreach (var interfaceMember in iface.GetMembers().OfType<IMethodSymbol>())
                {
                    if (type.FindImplementationForInterfaceMember(interfaceMember) is IMethodSymbol implementation &&
                        !implementation.DeclaringSyntaxReferences.IsDefaultOrEmpty)
                    {
                        Add(interfaceMember, implementation.OriginalDefinition);
                    }
                }
            }
        }

        return new ConcurrentDictionary<IMethodSymbol, List<IMethodSymbol>>(index, SymbolEqualityComparer.Default);
    }

    private static IEnumerable<INamedTypeSymbol> SourceTypes(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol inner)
            {
                foreach (var type in SourceTypes(inner))
                {
                    yield return type;
                }
            }
            else if (member is INamedTypeSymbol type)
            {
                foreach (var nested in WithNested(type))
                {
                    yield return nested;
                }
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var inner in WithNested(nested))
            {
                yield return inner;
            }
        }
    }
}
