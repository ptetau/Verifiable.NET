using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// A contract that names a checked method whose body cannot stand for the call, one with a loop say (decision 0017). The
/// contract reads one function of the arguments, and each call the code makes gives what that function gives. Nothing else
/// is assumed of the function: the method's own guarantees are known where the code calls it, for arguments that were checked.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    private readonly record struct CallInCode(IReadOnlyList<SmtTypedTerm> Args, SmtTypedTerm Result, string Gamma, Location Location);

    /// <summary>The function of each method that a contract has named.</summary>
    private readonly Dictionary<IMethodSymbol, string> _namedCallFunctions = [with(SymbolEqualityComparer.Default)];

    /// <summary>The calls the code has made so far, for a contract lowered later.</summary>
    private readonly Dictionary<IMethodSymbol, List<CallInCode>> _callsInCode = [with(SymbolEqualityComparer.Default)];

    private SameResult? _sameResult;

    /// <summary>The value of a call inside a contract, as a function of what the call is given.</summary>
    private SmtTypedTerm LowerNamedCall(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args)
    {
        if (!method.IsStatic && receiver is null) throw new ContractLoweringException($"The call of '{method.Name}' inside a specification has no receiver.");

        var name = $"{method.ContainingType?.Name}.{method.Name}";
        _sameResult ??= new SameResult(_compilation, _types);
        var reason = HasThisArithmetic(method) ? _sameResult.ReasonAgainst(method) : "it is under other arithmetic";
        if (reason is not null)
        {
            throw new ContractLoweringException($"Unsupported method call '{name}' inside specification: {reason}.");
        }

        if (!_namedCallFunctions.TryGetValue(method, out var function))
        {
            function = $"ver-result-{Digits(_namedCallFunctions.Count + 1)}-{SmtTypeSystem.SymbolPart(method.Name)}";
            _namedCallFunctions[method] = function;
            var sorts = method.Parameters.Select(p => _types.GetSort(p.Type));
            if (!method.IsStatic) sorts = sorts.Prepend(_types.GetSort(method.ContainingType!));
            DeclareOnce(SmtPrinter.Print(SmtTerm.Terms.DeclareFun(function, sorts, _types.GetSort(method.ReturnType))));
            if (_callsInCode.TryGetValue(method, out var calls))
            {
                foreach (var call in calls) AssumeSameResult(method, function, call);
            }
        }

        return new SmtTypedTerm(NamedCallTerm(method, function, WithReceiver(method, receiver, args)), method.ReturnType);
    }

    /// <summary>Ties the result of a call in code to the method's function, now or when a contract names the method.</summary>
    private void NoteCallInCode(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args, SmtTypedTerm result, string gamma, Location loc)
    {
        if (!method.IsStatic && receiver is null) return;

        var call = new CallInCode(WithReceiver(method, receiver, args), result, gamma, loc);
        if (_namedCallFunctions.TryGetValue(method, out var function))
        {
            AssumeSameResult(method, function, call);
        }
        else if (_inQuantifierDepth == 0 && _assertionBinders.Count == 0)
        {
            if (!_callsInCode.TryGetValue(method, out var calls)) _callsInCode[method] = calls = [];
            calls.Add(call);
        }
    }

    private static IReadOnlyList<SmtTypedTerm> WithReceiver(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args) =>
        method.IsStatic || receiver is null ? args : [receiver, .. args];

    private void AssumeSameResult(IMethodSymbol method, string function, CallInCode call) =>
        AssumeCalleeGuarantee(
            SmtPrinter.Print(SmtTerm.Terms.Implies(
                SmtTerm.Raw(call.Gamma, SmtSort.Bool),
                SmtTerm.Terms.Eq(SmtTerm.Raw(call.Result.Term, CallValue), SmtTerm.Raw(NamedCallTerm(method, function, call.Args), CallValue)))),
            PremiseKind.SameResult, method.Name, call.Location);

    /// <summary>The sort of an argument or a result, whatever it really is: ConvertTo already gave each the sort of its parameter.</summary>
    private static readonly SmtSort CallValue = SmtSort.Datatype("CallValue");

    private string NamedCallTerm(IMethodSymbol method, string function, IReadOnlyList<SmtTypedTerm> args)
    {
        if (args.Count == 0) return function;
        var types = method.Parameters.Select(p => p.Type);
        if (!method.IsStatic) types = types.Prepend(method.ContainingType!);
        return SmtPrinter.Print(SmtTerm.Terms.Call(function, CallValue, args.Zip(types, (arg, type) => SmtTerm.Raw(_translator.ConvertTo(arg, type).Term, CallValue)).ToArray()));
    }
}
