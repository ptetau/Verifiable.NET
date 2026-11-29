using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Matching a call's arguments to its parameters (#151). Roslyn lists <see cref="IInvocationOperation.Arguments"/>
/// (and a constructor's) in the order C# evaluates them, which is the order they are written: with named arguments
/// (<c>new DateOnly(year: 2024, day: 1, month: 2)</c>) that is not the parameter order. Code that reads an argument
/// by its position must therefore go through <see cref="ArgumentFor"/> or <see cref="ArgumentsByParameter"/>.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The argument bound to the parameter at <paramref name="ordinal"/>, however the call wrote it.</summary>
    private static IArgumentOperation ArgumentFor(ImmutableArray<IArgumentOperation> arguments, int ordinal)
    {
        RefuseReorderedWrites(arguments);
        foreach (var arg in arguments)
        {
            if (arg.Parameter?.Ordinal == ordinal)
            {
                return arg;
            }
        }
        return arguments[ordinal];
    }

    /// <summary>The arguments in parameter order.</summary>
    private static IReadOnlyList<IArgumentOperation> ArgumentsByParameter(ImmutableArray<IArgumentOperation> arguments)
    {
        RefuseReorderedWrites(arguments);
        return arguments.OrderBy(a => a.Parameter?.Ordinal ?? int.MaxValue).ToList();
    }

    /// <summary>
    /// Reading arguments by parameter, and lowering them in that order, computes what C# computes when they are
    /// written in parameter order or none of them assigns a variable. Otherwise the order of the writes would change.
    /// </summary>
    private static void RefuseReorderedWrites(ImmutableArray<IArgumentOperation> arguments)
    {
        var inOrder = true;
        for (var i = 1; i < arguments.Length; i++)
        {
            if ((arguments[i - 1].Parameter?.Ordinal ?? -1) > (arguments[i].Parameter?.Ordinal ?? int.MaxValue))
            {
                inOrder = false;
                break;
            }
        }

        if (!inOrder && arguments.Any(a => WritesSomething(a.Value)))
        {
            throw new ContractLoweringException(
                "Named arguments written out of parameter order, one of which assigns a variable, are not supported here: C# evaluates them in the order they are written. Assign the value to a local first.");
        }
    }
}
