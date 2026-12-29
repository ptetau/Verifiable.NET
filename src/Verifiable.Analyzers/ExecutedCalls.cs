using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// Every call an operation makes as the program runs it, written or not (#315, #316, #317). The C# compiler runs code that
/// is never written as a call: the <c>Dispose()</c> of a <see langword="using"/>, the <c>ToString()</c> of a string concatenation, the
/// <see langword="init"/> accessor of an object initializer, the members a <see langword="foreach"/> calls, a <c>Deconstruct</c>, a record's clone.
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
    public static IEnumerable<ExecutedCall> Of(IOperation op) =>
        OwnCalls(op).Concat(OperatorCalls(op)).Concat(ConcatenationCalls(op));

    /// <summary>The calls that make up <paramref name="op"/> itself: the call, the constructor, the accessor, the <c>Dispose()</c>, ...</summary>
    private static IEnumerable<ExecutedCall> OwnCalls(IOperation op) => op switch
    {
        IInvocationOperation inv => IsSpecMember(inv.TargetMethod)
            ? []
            : [new(ExecutedCallKind.Invocation, inv.TargetMethod, op, Show(inv.TargetMethod), "the call")],
        IObjectCreationOperation { Constructor: { } ctor } =>
            [new(ExecutedCallKind.Construction, ctor, op, $"new {Show(ctor.ContainingType)}(...)", "the construction runs its constructor")],
        ICollectionExpressionOperation { ConstructMethod: IMethodSymbol construct } =>
            [new(ExecutedCallKind.Construction, construct, op,
                construct.MethodKind == MethodKind.Constructor ? $"new {Show(construct.ContainingType)}()" : Show(construct),
                "the collection expression builds the collection with it")],
        // A nameof only names the property: nothing in it is evaluated.
        IPropertyReferenceOperation prop when !IsNamedOnly(prop) => AccessorCalls(prop),
        IWithOperation { CloneMethod: { } clone } =>
            [new(ExecutedCallKind.Clone, clone, op, Show(clone), "the 'with' expression copies the record with its clone method")],
        IUsingOperation usingOp => DisposeCalls(usingOp, usingOp.Resources, usingOp.IsAsynchronous),
        IUsingDeclarationOperation usingDecl => DisposeCalls(usingDecl, usingDecl.DeclarationGroup, usingDecl.IsAsynchronous),
        IForEachLoopOperation forEach => EnumerationCalls(forEach),
        IDeconstructionAssignmentOperation deconstruction when DeconstructionInfoOf(deconstruction.SemanticModel, deconstruction.Syntax) is { } info =>
            DeconstructMethods(info).Select(method => new ExecutedCall(ExecutedCallKind.Deconstruct, method, op, Show(method), "the deconstruction calls Deconstruct")),
        IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol deconstruct } =>
            [new(ExecutedCallKind.Deconstruct, deconstruct, op, Show(deconstruct), "the positional pattern calls Deconstruct")],
        IListPatternOperation listPattern => PatternMemberCalls(op, listPattern.LengthSymbol, listPattern.IndexerSymbol, "the list pattern"),
        ISlicePatternOperation { SliceSymbol: { } slice } => PatternMemberCalls(op, slice, null, "the slice pattern"),
        IImplicitIndexerReferenceOperation implicitIndexer =>
            PatternMemberCalls(op, implicitIndexer.LengthSymbol, implicitIndexer.IndexerSymbol, "the index with '^' or a range"),
        IInterpolationOperation hole => ToStringCall(op, hole.Expression, "the interpolated string formats it with its ToString()") is { } holeCall
            ? [holeCall]
            : [],
        _ => [],
    };

    internal static bool IsNamedOnly(IOperation op)
    {
        for (var parent = op.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is INameOfOperation)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The accessors a property reference runs: its <see langword="get"/> when it is read, its <see langword="set"/> or <see langword="init"/> when it is assigned.</summary>
    private static IEnumerable<ExecutedCall> AccessorCalls(IPropertyReferenceOperation prop)
    {
        var (reads, writes) = AccessOf(prop);
        if (reads && prop.Property.GetMethod is { } getter)
        {
            yield return new(ExecutedCallKind.Getter, getter, prop, Show(getter), "the read of the property runs its 'get' accessor");
        }

        if (writes && prop.Property.SetMethod is { } written && SetterThatRuns(prop, written) is var (setter, exactly))
        {
            yield return new(ExecutedCallKind.Setter, setter, prop, Show(setter),
                $"the assignment of '{prop.Property.Name}' runs its '{(setter.IsInitOnly ? "init" : "set")}' accessor", exactly);
        }
    }

    /// <summary>The user-defined operators and conversions <paramref name="op"/> runs, written or not.</summary>
    private static IEnumerable<ExecutedCall> OperatorCalls(IOperation op)
    {
        if (OperatorMethodOf(op) is { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } operatorMethod)
        {
            yield return new(ExecutedCallKind.Operator, operatorMethod, op, Show(operatorMethod), "the operator");
        }

        foreach (var (method, why) in ImplicitOperatorsOf(op))
        {
            yield return new(ExecutedCallKind.ImplicitOperator, method, op, Show(method), why);
        }
    }

    /// <summary>The <c>ToString()</c> of each operand of a string concatenation <paramref name="op"/> that is not a string.</summary>
    private static IEnumerable<ExecutedCall> ConcatenationCalls(IOperation op)
    {
        foreach (var operand in ConcatenatedOperands(op))
        {
            if (ToStringCall(op, operand, "the string concatenation formats it with its ToString()") is { } concatCall)
            {
                yield return concatCall;
            }
        }
    }

    /// <summary>
    /// The user-defined operators <paramref name="op"/> runs besides its own (#330): the <c>operator true</c>/<see langword="false"/> of
    /// <c>a &amp;&amp; b</c> or <c>a || b</c> on a type that defines <c>&amp;</c>/<c>|</c>, the conversions of a compound assignment
    /// (<c>x += y</c> converting <c>x</c> and back) and the conversion of the value of <c>a ?? b</c>; and the conversions of
    /// the elements of a tuple conversion and of the parts of a deconstruction (#349), which C# shows as no operation.
    /// </summary>
    private static IEnumerable<(IMethodSymbol Method, string Why)> ImplicitOperatorsOf(IOperation op) => op switch
    {
        IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr, OperatorMethod: { } logical } bin =>
            TruthOperator(bin, logical),
        ICompoundAssignmentOperation compound => CompoundAssignmentConversions(compound),
        ICoalesceOperation { ValueConversion: { IsUserDefined: true, MethodSymbol: { } valueConversion } } =>
            [(valueConversion, "the '??' converts its left value with it")],
        ICoalesceOperation coalesce => Why(ElementConversions(CompilationOf(op), coalesce.Value.Type, coalesce.Type, IsChecked(op)),
            "the '??' converts an element of its left value with it"),
        IConversionOperation { Conversion.IsUserDefined: false } conversion => Why(ElementConversions(CompilationOf(op), conversion.Operand.Type, conversion.Type, conversion.IsChecked || IsChecked(op)),
            "the conversion of the tuple converts an element with it"),
        IDeconstructionAssignmentOperation deconstruction => Why(PartConversions(deconstruction), "the deconstruction converts a part with it"),
        _ => [],
    };

    private static IEnumerable<(IMethodSymbol Method, string Why)> Why(IEnumerable<IMethodSymbol> methods, string why) =>
        methods.Select(method => (method, why));

    /// <summary>
    /// The <c>operator true</c> or <see langword="false"/> that <c>a &amp;&amp; b</c> or <c>a || b</c> tests its left operand with:
    /// the language requires both on the type that declares the <c>&amp;</c> or <c>|</c> (C# 12.15.3).
    /// </summary>
    private static IEnumerable<(IMethodSymbol Method, string Why)> TruthOperator(IBinaryOperation bin, IMethodSymbol logical)
    {
        var name = bin.OperatorKind == BinaryOperatorKind.ConditionalAnd ? "op_False" : "op_True";
        for (var type = logical.ContainingType; type is not null; type = type.BaseType)
        {
            if (type.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m => m.MethodKind == MethodKind.UserDefinedOperator && m.Parameters.Length == 1) is { } truth)
            {
                return [(truth, "the short-circuit operator tests its left operand with it")];
            }
        }

        return [];
    }

    /// <summary>The conversions of a compound assignment: of its target to the operator's operand, and of the result back.</summary>
    private static IEnumerable<(IMethodSymbol Method, string Why)> CompoundAssignmentConversions(ICompoundAssignmentOperation compound)
    {
        if (compound.InConversion is { IsUserDefined: true, MethodSymbol: { } inConversion })
        {
            yield return (inConversion, "the compound assignment converts its target with it");
        }

        if (compound.OutConversion is { IsUserDefined: true, MethodSymbol: { } outConversion })
        {
            yield return (outConversion, "the compound assignment converts its result back with it");
        }
    }

    /// <summary>The user-defined conversions a deconstruction runs on its parts (<see cref="DeconstructionConversions(Compilation, DeconstructionInfo, IOperation?, ITypeSymbol?)"/>).</summary>
    private static IEnumerable<IMethodSymbol> PartConversions(IDeconstructionAssignmentOperation deconstruction) =>
        CompilationOf(deconstruction) is { } compilation && DeconstructionInfoOf(deconstruction.SemanticModel, deconstruction.Syntax) is { } info
            ? DeconstructionConversions(compilation, info, deconstruction.Target, deconstruction.Value.Type)
            : [];

    private static Compilation? CompilationOf(IOperation op) => op.SemanticModel?.Compilation;

    private static bool IsChecked(IOperation op) => CompilationOf(op) is { } compilation && IsCheckedContext(op.Syntax, compilation);

    /// <summary>Whether code at <paramref name="syntax"/> is in a checked context: the nearest <see langword="checked"/> or <see langword="unchecked"/> around it, else the build's option.</summary>
    public static bool IsCheckedContext(SyntaxNode syntax, Compilation compilation) =>
        WrittenCheckedContext(syntax) ?? compilation.Options.CheckOverflow;

    /// <summary>
    /// What the nearest <see langword="checked"/> or <see langword="unchecked"/> around <paramref name="syntax"/> says, or
    /// <see langword="null"/> when none is written. It applies inside a lambda or local function too, so the walk goes to the root.
    /// </summary>
    public static bool? WrittenCheckedContext(SyntaxNode syntax)
    {
        for (var node = syntax; node is not null; node = node.Parent)
        {
            if (node is CheckedExpressionSyntax ce)
            {
                return ce.IsKind(SyntaxKind.CheckedExpression);
            }
            if (node is CheckedStatementSyntax cs)
            {
                return cs.IsKind(SyntaxKind.CheckedStatement);
            }
        }

        return null;
    }

    /// <summary>
    /// The user-defined conversions that a conversion from <paramref name="from"/> to <paramref name="to"/> runs inside a tuple
    /// (#349): a conversion of a tuple, or of a <c>Nullable</c> of one, converts each element on its own, and C# shows no
    /// operation for an element's conversion, nor for those of a tuple inside it. Each element is converted as C# classifies it,
    /// so an element with a user-defined conversion runs that operator, or in a <see langword="checked"/> context its
    /// <see langword="checked"/> form. <paramref name="isChecked"/> says which; <see langword="null"/> lists both.
    /// </summary>
    public static IEnumerable<IMethodSymbol> ElementConversions(Compilation? compilation, ITypeSymbol? from, ITypeSymbol? to, bool? isChecked = null)
    {
        if (compilation is null || TupleOf(from) is not { } fromTuple || TupleOf(to) is not { } toTuple || fromTuple.TupleElements.Length != toTuple.TupleElements.Length)
        {
            yield break;
        }

        for (var i = 0; i < fromTuple.TupleElements.Length; i++)
        {
            var elementFrom = fromTuple.TupleElements[i].Type;
            var elementTo = toTuple.TupleElements[i].Type;
            var conversion = ((CSharpCompilation)compilation).ClassifyConversion(elementFrom, elementTo);
            foreach (var method in ConversionMethods(compilation, conversion, elementFrom, elementTo, isChecked))
            {
                yield return method;
            }
        }
    }

    /// <summary>The tuple type <paramref name="type"/> is, or is a <c>Nullable</c> of; null for any other type.</summary>
    public static INamedTypeSymbol? TupleOf(ITypeSymbol? type) =>
        type is not null && Smt.StructuralModel.UnwrapNullable(type) is INamedTypeSymbol { IsTupleType: true } tuple ? tuple : null;

    /// <summary>
    /// The user-defined conversions <paramref name="conversion"/> from <paramref name="from"/> to <paramref name="to"/> runs: its
    /// own operator, or in a checked context its <see langword="checked"/> form (<paramref name="isChecked"/>; <see langword="null"/> lists both), or those of the elements of a tuple.
    /// </summary>
    public static IEnumerable<IMethodSymbol> ConversionMethods(Compilation compilation, Conversion conversion, ITypeSymbol? from, ITypeSymbol? to, bool? isChecked)
    {
        if (conversion.IsUserDefined)
        {
            if (conversion.MethodSymbol is { } method)
            {
                var checkedForm = CheckedForm(method);
                if (isChecked != true || checkedForm is null)
                {
                    yield return method;
                }
                if (isChecked != false && checkedForm is not null)
                {
                    yield return checkedForm;
                }
            }

            yield break;
        }

        if (conversion.IsIdentity)
        {
            yield break;
        }

        foreach (var element in ElementConversions(compilation, from, to, isChecked))
        {
            yield return element;
        }
    }

    /// <summary>The <c>explicit operator checked</c> declared beside the explicit conversion <paramref name="method"/>, if any.</summary>
    public static IMethodSymbol? CheckedForm(IMethodSymbol method) =>
        string.Equals(method.Name, WellKnownMemberNames.ExplicitConversionName, StringComparison.Ordinal) && method.ContainingType is { } type
            ? type.GetMembers(WellKnownMemberNames.CheckedExplicitConversionName).OfType<IMethodSymbol>().FirstOrDefault(m =>
                m.Parameters.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, method.Parameters[0].Type) &&
                SymbolEqualityComparer.Default.Equals(m.ReturnType, method.ReturnType))
            : null;

    /// <summary>
    /// The user-defined conversions a deconstruction runs on its parts (#349): each part the deconstruction stores is converted
    /// to its target's type (<c>(W a, int b) = pair</c> runs <c>W</c>'s conversion on the first item), and a part that is a tuple
    /// may convert its elements. <paramref name="source"/> is the type of the value deconstructed.
    /// </summary>
    private static IEnumerable<IMethodSymbol> DeconstructionConversions(Compilation compilation, DeconstructionInfo info, IOperation? target, ITypeSymbol? source)
    {
        while (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        var targets = (target as ITupleOperation)?.Elements ?? ImmutableArray<IOperation>.Empty;
        var sources = DeconstructedPartTypes(info, source);
        for (var i = 0; i < info.Nested.Length; i++)
        {
            var part = info.Nested[i];
            var partTarget = i < targets.Length ? targets[i] : null;
            var partSource = i < sources.Count ? sources[i] : null;
            var methods = part.Method is not null || !part.Nested.IsDefaultOrEmpty
                ? DeconstructionConversions(compilation, part, partTarget, partSource)
                : part.Conversion is { } conversion ? ConversionMethods(compilation, conversion, partSource, partTarget?.Type, isChecked: null) : []; // implicit: there is no checked form
            foreach (var method in methods)
            {
                yield return method;
            }
        }
    }

    /// <summary>The types of the parts a deconstruction takes from a value of <paramref name="source"/>: a tuple's element types, or the out parameters of its <c>Deconstruct</c>.</summary>
    private static List<ITypeSymbol> DeconstructedPartTypes(DeconstructionInfo info, ITypeSymbol? source)
    {
        if (info.Method is { } deconstruct)
        {
            var skip = deconstruct.IsExtensionMethod && deconstruct.MethodKind != MethodKind.ReducedExtension ? 1 : 0;
            return deconstruct.Parameters.Skip(skip).Select(p => p.Type).ToList();
        }

        return source is INamedTypeSymbol { IsTupleType: true } tuple ? tuple.TupleElements.Select(e => e.Type).ToList() : [];
    }

    /// <summary>The user-defined operator or conversion <paramref name="op"/> calls, if any.</summary>
    public static IMethodSymbol? OperatorMethodOf(IOperation op) => op switch
    {
        IBinaryOperation bin => bin.OperatorMethod,
        IUnaryOperation un => un.OperatorMethod,
        IConversionOperation { Conversion.IsUserDefined: true } conv => conv.OperatorMethod,
        ICompoundAssignmentOperation ca => ca.OperatorMethod,
        IIncrementOrDecrementOperation inc => inc.OperatorMethod,
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="prop"/> is read, written or both: the target of an assignment (or of a deconstruction, or of
    /// an object or <see langword="with"/> initializer) is written, of a compound assignment, <c>??=</c>, <c>++</c> or <c>--</c> read and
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
        _ => (true, false),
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
            _ => (BinaryOperatorKind.None, null, null, null),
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
                return MayBeOverriddenBelow(found, type) ? null : found;
            }
        }

        return null;
    }

    /// <summary>
    /// The <c>Dispose()</c> calls of a <see langword="using"/>: one for each resource, on the type of the resource. It is known for a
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
    /// The <c>Dispose()</c> a <see langword="using"/> runs on a resource of <paramref name="type"/>: a ref struct's own (the pattern), or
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
    /// The members a <see langword="foreach"/> calls: <c>GetEnumerator()</c>, <c>MoveNext()</c>, the <c>Current</c> getter and, for a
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

            var target = (forEach.LoopControlVariable as IDeclarationExpressionOperation)?.Expression ?? forEach.LoopControlVariable;
            foreach (var method in DeconstructionConversions(model.Compilation, deconstruction, target, info.ElementType))
            {
                yield return new(ExecutedCallKind.ImplicitOperator, method, forEach, Show(method), "the 'foreach' converts a part of each item with it");
            }
        }

        foreach (var method in ItemConversions(model.Compilation, forEach, info))
        {
            yield return new(ExecutedCallKind.ImplicitOperator, method, forEach, Show(method), "the 'foreach' converts each item with it");
        }
    }

    /// <summary>
    /// The user-defined conversions a <see langword="foreach"/> runs on each item (#349): <c>Current</c> to the element type, then the
    /// element type to the loop variable's type (<c>foreach (W w in ints)</c> runs <c>W</c>'s conversion). C# shows neither as
    /// an operation in the loop.
    /// </summary>
    private static IEnumerable<IMethodSymbol> ItemConversions(Compilation compilation, IForEachLoopOperation forEach, ForEachStatementInfo info)
    {
        var current = info.CurrentProperty?.Type;
        var variable = forEach.LoopControlVariable switch
        {
            IVariableDeclaratorOperation declarator => declarator.Symbol.Type,
            { } other => other.Type,
            null => null,
        };
        var isChecked = IsCheckedContext(forEach.Syntax, compilation);
        return ConversionMethods(compilation, info.CurrentConversion, current, info.ElementType, isChecked)
            .Concat(ConversionMethods(compilation, info.ElementConversion, info.ElementType, variable, isChecked));
    }

    /// <summary>
    /// The accessor an assignment of <paramref name="prop"/> runs: the written one through <c>base.</c> (no virtual call), the
    /// created type's own in the initializer of a <see langword="new"/> (its type is exact), and otherwise the override of the receiver's
    /// type when that type is exact (<see cref="Exact"/>). A <see langword="with"/> copies the runtime type, which may be a subclass.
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

    /// <summary>Whether a subclass of <paramref name="type"/> may override <paramref name="method"/>, so another body may run.</summary>
    private static bool MayBeOverriddenBelow(IMethodSymbol method, ITypeSymbol type)
    {
        if (method.IsVirtual || method.IsAbstract)
        {
            return true;
        }

        var typeIsExact = type.IsSealed || type.IsValueType;
        return method.IsOverride && !method.IsSealed && !typeIsExact;
    }

    /// <summary>Whether a call of <paramref name="member"/> runs the member the object's type chooses: an interface's, a virtual, abstract or override member.</summary>
    private static bool IsDispatched(IMethodSymbol member)
    {
        if (member.ContainingType?.TypeKind == TypeKind.Interface)
        {
            return true;
        }

        return member.IsVirtual || member.IsAbstract || member.IsOverride;
    }

    /// <summary>
    /// The member of <paramref name="type"/> that runs for <paramref name="member"/> when it is an interface's or virtual and
    /// <paramref name="type"/> is a struct or a sealed class; <paramref name="member"/> itself otherwise.
    /// </summary>
    private static IMethodSymbol? Exact(ITypeSymbol? type, IMethodSymbol? member)
    {
        if (member is null || type is null)
        {
            return member;
        }

        if (!(type.IsValueType || type.IsSealed) || !IsDispatched(member))
        {
            return member;
        }

        return Smt.CfgSsaLowerer.ExactImplementation(type, member) ?? member;
    }

    private static DeconstructionInfo? DeconstructionInfoOf(SemanticModel? model, SyntaxNode syntax) => (model, syntax) switch
    {
        ({ } m, AssignmentExpressionSyntax assignment) => m.GetDeconstructionInfo(assignment),
        ({ } m, ForEachVariableStatementSyntax forEach) => m.GetDeconstructionInfo(forEach),
        _ => null,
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
                _ => null,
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

    /// <summary>The methods with source here that override or implement a member that <paramref name="wanted"/> accepts.</summary>
    public static IEnumerable<IMethodSymbol> SourceImplementationsWhere(Compilation compilation, System.Func<IMethodSymbol, bool> wanted) =>
        Implementations.GetValue(compilation, BuildIndex).Where(entry => wanted(entry.Key)).SelectMany(entry => entry.Value);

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
            foreach (var (key, implementation) in ImplementedMembers(type))
            {
                Add(key, implementation);
            }
        }

        return new ConcurrentDictionary<IMethodSymbol, List<IMethodSymbol>>(index, SymbolEqualityComparer.Default);
    }

    /// <summary>Each member of <paramref name="type"/> paired with what it overrides or implements: a base member, at any depth, or an interface member.</summary>
    private static IEnumerable<(IMethodSymbol Key, IMethodSymbol Implementation)> ImplementedMembers(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers().OfType<IMethodSymbol>())
        {
            for (var overridden = member.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
            {
                yield return (overridden, member);
            }
        }

        foreach (var interfaceMember in type.AllInterfaces.SelectMany(i => i.GetMembers().OfType<IMethodSymbol>()))
        {
            if (type.FindImplementationForInterfaceMember(interfaceMember) is IMethodSymbol implementation &&
                !implementation.DeclaringSyntaxReferences.IsDefaultOrEmpty)
            {
                yield return (interfaceMember, implementation.OriginalDefinition);
            }
        }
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
