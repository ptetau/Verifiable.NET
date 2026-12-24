using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The operands of an assignment target (its receiver and index arguments). C# evaluates each of them once, before the
/// value: the model lowers each once, holds its term, and the read and the write of the target both use it (#330).
/// Lowering <c>n++</c> in <c>this[n++]++</c> a second time for the write added 2 to <c>n</c> where C# adds 1.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    private readonly Dictionary<IOperation, SmtTypedTerm> _heldOperands = [];

    /// <summary>
    /// Lowers the operands of <paramref name="target"/> in C#'s order and holds their terms until the result is disposed.
    /// Every assignment target and initializer member passes here.
    /// </summary>
    private HeldOperands HoldOperands(IOperation target, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var held = new HeldOperands(_heldOperands);
        try
        {
            HoldTargetOperands(target, held.Added, gamma, env, emitObligations, inlineDepth);
            return held;
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <summary>
    /// An indexer's by-reference parameter is passed the variable, so C# reads it when the accessor runs, after the value.
    /// A term held before the value would be the old one.
    /// </summary>
    private static void RefuseByReferenceIndexer(IOperation target)
    {
        if (target is IPropertyReferenceOperation { Property: var property } && property.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            throw new ContractLoweringException(
                $"'{target.Syntax}' assigns to an indexer with a by-reference parameter, which reads its argument after the value is evaluated; that is not modelled. Pass the parameter by value.");
        }
    }
    private void HoldTargetOperands(IOperation target, List<IOperation> held, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        switch (target)
        {
            case IDeclarationExpressionOperation declaration:
                HoldTargetOperands(declaration.Expression, held, gamma, env, emitObligations, inlineDepth);
                return;
            case ITupleOperation tuple:
                foreach (var element in tuple.Elements)
                {
                    HoldTargetOperands(element, held, gamma, env, emitObligations, inlineDepth);
                }

                return;
        }

        RefuseByReferenceIndexer(target);
        var (receiver, arguments) = OperandsOf(target);
        if (receiver is not null && !IsStorage(receiver))
        {
            HoldTargetOperands(receiver, held, gamma, env, emitObligations, inlineDepth);
            Hold(receiver);
        }

        foreach (var argument in arguments)
        {
            Hold(argument);
        }

        void Hold(IOperation operand)
        {
            if (!_heldOperands.ContainsKey(operand))
            {
                _heldOperands.Add(operand, LowerExpression(operand, gamma, env, emitObligations, inlineDepth));
                held.Add(operand);
            }
        }
    }

    /// <summary>The receiver and the index arguments of a target, the arguments as written.</summary>
    private static (IOperation? Receiver, IEnumerable<IOperation> Arguments) OperandsOf(IOperation target) => target switch
    {
        IPropertyReferenceOperation property => (property.Instance, property.Arguments.Select(a => a.Value)),
        IMemberReferenceOperation member => (member.Instance, []),
        IArrayElementReferenceOperation element => (element.ArrayReference, element.Indices),
        IImplicitIndexerReferenceOperation implicitIndexer => (implicitIndexer.Instance,
            [implicitIndexer.Argument is IUnaryOperation fromEnd ? fromEnd.Operand : implicitIndexer.Argument]),
        _ => (null, []),
    };

    /// <summary>A variable, or a field of one: reading it runs nothing, and the write goes to the variable itself.</summary>
    private static bool IsStorage(IOperation operation) => operation switch
    {
        IInstanceReferenceOperation or ILocalReferenceOperation or IParameterReferenceOperation or IFlowCaptureReferenceOperation => true,
        IFieldReferenceOperation field => field.Instance is null || IsStorage(field.Instance),
        _ => false,
    };

    /// <summary>The operands one assignment holds; disposing it releases them, also when lowering throws.</summary>
    private sealed class HeldOperands(Dictionary<IOperation, SmtTypedTerm> all) : IDisposable
    {
        public List<IOperation> Added { get; } = [];

        public void Dispose()
        {
            foreach (var operand in Added)
            {
                all.Remove(operand);
            }
        }
    }
}
