using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// #330: C# passes a variable, not its value, to an `in`, `ref readonly` or `ref` parameter and as the receiver of a
// struct's member, so the callee reads it after every later operand was evaluated. The model reads it where it is
// written, so a later operand that can change it is refused. The source tree is walked, not the flow graph, which
// captures an operand's value before a later `?:`.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Where a variable lives, which decides what can change it.</summary>
    private enum Storage
    {
        /// <summary>A local or by-value parameter (or a field of one): only a write that names it, or one through a ref.</summary>
        Own,

        /// <summary>What a by-reference parameter refers to: a write that may be an alias of it.</summary>
        Caller,

        /// <summary>A field, an array element or what a ref refers to: a write, or a call.</summary>
        Shared,
    }

    private void RefuseVariablesChangedBeforeTheyAreRead(IOperation? body)
    {
        if (body is null || _errors.Count > 0)
        {
            return;
        }

        foreach (var op in body.DescendantsAndSelf().Where(o => !IsInsideSpecCall(o) && !IsAnnotationFragment(o)))
        {
            var operands = OperandsInOrder(op);
            for (var i = 0; i < operands.Count - 1; i++)
            {
                var (operand, byReference) = operands[i];
                if (byReference && VariableOf(operand) is var (storage, root) &&
                    operands.Skip(i + 1).Any(later => CanChange(later.Value, storage, root, body)))
                {
                    _errors.Add((_method.Name, op.Syntax.GetLocation(),
                        $"'{operand.Syntax}' in '{op.Syntax}' is passed by reference, so the callee reads it after it changes: a later operand can assign it. " +
                        "Copy it to a local first, or assign before the call."));
                }
            }
        }
    }

    /// <summary>The operands of <paramref name="op"/> in the order C# evaluates them, and which are passed by reference.</summary>
    private static List<(IOperation Value, bool ByReference)> OperandsInOrder(IOperation op) => op switch
    {
        IInvocationOperation inv => CallOperands(inv.Instance, inv.Arguments),
        IObjectCreationOperation creation => CallOperands(null, creation.Arguments),
        IPropertyReferenceOperation property => CallOperands(property.Instance, property.Arguments),
        // `a && b` and `a || b` evaluate `a` once, into a copy, which is what the operator is given.
        IBinaryOperation { OperatorKind: not (BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr), OperatorMethod: { Parameters.Length: 2 } method } binary =>
            [(binary.LeftOperand, IsByReference(method.Parameters[0])), (binary.RightOperand, IsByReference(method.Parameters[1]))],
        ICompoundAssignmentOperation { OperatorMethod: { Parameters.Length: 2 } method } compound =>
            [(compound.Target, IsByReference(method.Parameters[0])), (compound.Value, IsByReference(method.Parameters[1]))],
        _ => [],
    };

    private static List<(IOperation Value, bool ByReference)> CallOperands(IOperation? receiver, IEnumerable<IArgumentOperation> arguments)
    {
        var operands = new List<(IOperation, bool)>();
        if (receiver is not null)
        {
            operands.Add((receiver, receiver.Type is { IsValueType: true }));
        }

        operands.AddRange(arguments.Select(a => (a.Value, a.Parameter is { } p && IsByReference(p))));
        return operands;
    }

    private static bool IsByReference(IParameterSymbol parameter) => parameter.RefKind is RefKind.In or RefKind.Ref or RefKind.RefReadOnlyParameter;

    private static IOperation Unwrapped(IOperation op) => op switch
    {
        IParenthesizedOperation parenthesized => Unwrapped(parenthesized.Operand),
        IConversionOperation { Conversion.IsIdentity: true } conversion => Unwrapped(conversion.Operand),
        _ => op,
    };

    /// <summary>
    /// The variable <paramref name="operand"/> names, and the local or parameter it is in. Null for a value (C# passes a
    /// copy of it) and for a readonly field of an object or of a type, unless this code builds it (<see cref="Builds"/>).
    /// </summary>
    private (Storage Storage, ISymbol? Root)? VariableOf(IOperation operand) => Unwrapped(operand) switch
    {
        ILocalReferenceOperation { Local: var local } => (local.RefKind == RefKind.None ? Storage.Own : Storage.Shared, local),
        IParameterReferenceOperation { Parameter: var parameter } => (parameter.RefKind == RefKind.None ? Storage.Own : Storage.Caller, parameter),
        IFieldReferenceOperation { Instance: { Type.IsValueType: true } instance and not IInstanceReferenceOperation } => VariableOf(instance),
        IFieldReferenceOperation { Field: { IsConst: false } field } when !field.IsReadOnly || Builds(field.ContainingType) => (Storage.Shared, null),
        IArrayElementReferenceOperation => (Storage.Shared, null),
        IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance, Type.IsValueType: true }
            when !_method.ContainingType.IsReadOnly || Builds(_method.ContainingType) => (Storage.Shared, null),
        IInvocationOperation { TargetMethod: { } called } when called.ReturnsByRef || called.ReturnsByRefReadonly => (Storage.Shared, null),
        IPropertyReferenceOperation { Property: { } read } when read.ReturnsByRef || read.ReturnsByRefReadonly => (Storage.Shared, null),
        IConditionalOperation { IsRef: true } => (Storage.Shared, null),
        _ => null,
    };

    /// <summary>
    /// Whether the code being lowered may assign the readonly fields of <paramref name="type"/>: a constructor or an
    /// <c>init</c> accessor of it.
    /// </summary>
    private bool Builds(ITypeSymbol type) =>
        (_method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor || _method.IsInitOnly) &&
        SymbolEqualityComparer.Default.Equals(_method.ContainingType.OriginalDefinition, type.OriginalDefinition);

    /// <summary>
    /// Whether <paramref name="target"/> is a member of an object or <c>with</c> copy that is being made, which no variable
    /// holds yet. A nested initializer (<c>{ P = { X = 1 } }</c>) writes what <c>P</c> gives, which is part of the new
    /// object only when <c>P</c> is a struct in it.
    /// </summary>
    private static bool IsOfANewObject(IOperation target)
    {
        if (target is not IMemberReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } })
        {
            return false;
        }

        var initializer = target.Parent;
        while (initializer is not (null or IObjectOrCollectionInitializerOperation))
        {
            initializer = initializer.Parent;
        }

        return initializer?.Parent switch
        {
            IObjectCreationOperation or IWithOperation => true,
            IMemberInitializerOperation { InitializedMember: { Type.IsValueType: true } member } => IsOfANewObject(member),
            _ => false,
        };
    }

    private bool CanChange(IOperation later, Storage storage, ISymbol? root, IOperation body) => later.DescendantsAndSelf().Any(op =>
    {
        if (storage == Storage.Shared && op is IInvocationOperation or IObjectCreationOperation)
        {
            return true;
        }

        // A local function or a delegate may write what it captured.
        var writes = op is IInvocationOperation { TargetMethod.MethodKind: MethodKind.LocalFunction or MethodKind.DelegateInvoke }
            ? body.DescendantsAndSelf().Where(f => f is ILocalFunctionOperation or IAnonymousFunctionOperation).SelectMany(f => f.DescendantsAndSelf())
            : [op];
        return writes.SelectMany(WrittenBy).Any(target => MayBe(target, storage, root));
    });

    private static IEnumerable<IOperation> WrittenBy(IOperation op) => op switch
    {
        IAssignmentOperation assignment => Targets(assignment.Target),
        IIncrementOrDecrementOperation increment => [increment.Target],
        IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => Targets(argument.Value),
        _ => [],
    };

    private static IEnumerable<IOperation> Targets(IOperation target) => target switch
    {
        ITupleOperation tuple => tuple.Elements.SelectMany(Targets),
        IDeclarationExpressionOperation or IDiscardOperation => [],
        _ => [target],
    };

    /// <summary>Whether a write of <paramref name="target"/> may change the variable in <paramref name="root"/>.</summary>
    private bool MayBe(IOperation target, Storage storage, ISymbol? root)
    {
        if (IsOfANewObject(target))
        {
            return false;
        }

        // An accessor runs code, which can write a field.
        if (storage == Storage.Shared && Unwrapped(target) is IPropertyReferenceOperation)
        {
            return true;
        }

        // A property set on a struct variable changes that variable.
        var written = Unwrapped(target) is IPropertyReferenceOperation { Instance: { Type.IsValueType: true } instance } ? instance : target;
        if (VariableOf(written) is not var (where, other))
        {
            return false;
        }

        if (root is not null && SymbolEqualityComparer.Default.Equals(root, other))
        {
            return true;
        }

        // Two names of storage can be one variable only when one of them is a ref.
        var byRef = other is ILocalSymbol { RefKind: not RefKind.None } or IParameterSymbol { RefKind: not RefKind.None } ||
            other is null && written is IInvocationOperation or IPropertyReferenceOperation or IConditionalOperation;
        return storage == Storage.Own ? byRef : where != Storage.Own;
    }
}
