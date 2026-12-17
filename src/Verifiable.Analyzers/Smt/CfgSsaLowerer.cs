using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

internal sealed record GoalClauseInfo(
    string ClauseText,
    string ClauseSmtTerm,
    string? Operator = null,
    string? LeftText = null,
    string? LeftSmtTerm = null,
    string? RightText = null,
    string? RightSmtTerm = null);

internal sealed record ProofObligation(
    string Kind,
    string ContractText,
    Location Location,
    string PathCondition,
    string GoalTerm,
    string ScriptPreamble,
    IReadOnlyList<(string ParamName, string SmtName)> TrackedParameters,
    string? Reason = null,
    Location? ContractLocation = null,
    string? ContractLocationLabel = null,
    string? ResultSmtTerm = null,
    IReadOnlyList<GoalClauseInfo>? GoalClauses = null,
    bool OfStaticInitialization = false);

internal sealed record NamedPremise(
    string Id,
    string Kind,
    string Label,
    string? Reason,
    string? FilePath,
    int Line,
    string SmtFormula,
    string? Clause = null);

/// <summary>
/// A callee guarantee assumed at a call, kept so the analyzer can check that it can hold there.
/// </summary>
/// <param name="Label">The callee and the guarantee as written, e.g. <c>Ax.Weird: Spec.Ensures&lt;int&gt;(r =&gt; r &gt; x)</c>.</param>
/// <param name="Reason">The guarantee's <c>because</c> text, if any.</param>
/// <param name="CallLocation">The call that assumes the guarantee.</param>
/// <param name="GuaranteeLocation">Where the guarantee is declared.</param>
/// <param name="Context">What is known at the call: the path to it, the guarantee's own guard and the callee's preconditions.</param>
/// <param name="Guarantee">The guarantee. It is assumed under the path and guard only, not the preconditions.</param>
/// <param name="AssertionsBefore">How many assertions were made before this one.</param>
/// <param name="ObligationsBefore">How many goals were emitted before this one; only later goals can rely on it.</param>
internal sealed record CalleeGuarantee(
    string Label,
    string? Reason,
    Location CallLocation,
    Location GuaranteeLocation,
    string Context,
    string Guarantee,
    int AssertionsBefore,
    int ObligationsBefore);

internal sealed record QueryObligation(
    string MethodDisplay,
    string ClaimText,
    Location ReturnLocation,
    string PathCondition,
    IReadOnlyList<string> PathConjuncts,
    NamedPremise? ResultAssumption,
    string GoalTerm,
    string ResultSmtName,
    string ScriptPreamble,
    IReadOnlyList<(string ParamName, string SmtName)> TrackedParameters,
    IReadOnlyList<NamedPremise> Premises,
    IReadOnlyList<GoalClauseInfo>? GoalClauses = null);

internal sealed record QueryLoweringOutcome(
    IReadOnlyList<QueryObligation> Obligations,
    IReadOnlyList<ProofObligation> Preconditions,
    IReadOnlyList<(string Contract, Location Location, string Error)> Errors);

internal sealed record LoweringOutcome(
    IReadOnlyList<ProofObligation> Obligations,
    IReadOnlyList<(string Contract, Location Location, string Error)> Errors);

internal sealed partial class CfgSsaLowerer
{
    private readonly Compilation _compilation;
    private readonly IMethodSymbol _method;
    private readonly bool _trackProofPremises;
    private readonly bool _closedEnums;
    private readonly bool _nonDefaultImmutableArrays;
    private readonly SmtTypeSystem _types;
    private readonly StructuralModel _structure;
    private readonly bool _requireNoOverflow;
    private readonly ContractExpressionTranslator _translator;

    private readonly List<string> _decls = new();

    /// <summary>
    /// <c>define-fun</c> names for shared terms (<see cref="ShareTerm"/>). They follow every declaration, because a body may
    /// mention a symbol declared after the name was made, and precede the assertions.
    /// </summary>
    private readonly List<string> _defines = new();
    private readonly HashSet<string> _declaredNullRefs = new(StringComparer.Ordinal);
    private readonly Dictionary<IFieldSymbol, SmtTypedTerm> _staticReadonlyFields = new(SymbolEqualityComparer.Default);
    private readonly List<string> _assertions = new();

    /// <summary>The kind of each assertion in <see cref="_assertions"/> (<c>CalleeEnsures</c>, <c>DecimalRounding</c>, ...), kept in step with it.</summary>
    private readonly List<string> _assertionKinds = new();

    /// <summary>
    /// While positive, the assertions made are facts assumed of a value the method did not compute (a parameter, the
    /// receiver, a part of one, a precondition): each kind must be one the cage entry contract lists
    /// (<see cref="CageEntryContract.AssumptionKinds"/>), which <c>VER008</c> enforces for callers that are not proved (#333).
    /// </summary>
    private int _entryAssumptionDepth;

    /// <summary>The kinds of the entry assumptions made (<see cref="_entryAssumptionDepth"/>), for <c>CageEntryContractTests</c>.</summary>
    private readonly HashSet<string> _entryAssumptionKinds = [with(StringComparer.Ordinal)];

    /// <summary>The kinds of the facts this lowering assumed of values it did not compute: each one is in <see cref="CageEntryContract.AssumptionKinds"/>.</summary>
    internal IReadOnlyCollection<string> EntryAssumptionKinds => _entryAssumptionKinds;
    private readonly List<ProofObligation> _obligations = new();
    private readonly List<NamedPremise> _premises = new();
    private readonly List<CalleeGuarantee> _calleeGuarantees = new();
    private readonly List<QueryObligation> _queryObligations = new();
    private readonly List<(string Contract, Location Location, string Error)> _errors = new();
    private readonly List<(string ParamName, string SmtName)> _trackedParams = new();
    private readonly HashSet<string> _emittedOnDemandKeys = new(StringComparer.Ordinal);
    private readonly HashSet<IMethodSymbol> _expandingCalls = new(SymbolEqualityComparer.Default);

    private int _ssaCounter;
    private int _premiseCounter;
    private int _userRuleCount;
    private bool _entryOnly;

    private IOperation? _queryAssertOp;
    private IParameterSymbol? _queryResultParam;
    private IParameterSymbol? _queryThisParam;
    private IReadOnlyList<IParameterSymbol>? _queryProbeParams;
    private string? _queryAssertDisplay;
    private IOperation? _queryAssumeOp;
    private bool _queryAssumeUsesResult;
    private string? _queryAssumeDisplay;

    private sealed record RequiresSpec(
        IOperation Condition,
        Location Location,
        string DisplayText,
        string? Because = null,
        IMethodSymbol? StubMethod = null,
        IOperation? GuardCondition = null,
        string? Clause = null);

    private sealed record EnsuresSpec(
        IParameterSymbol? LambdaParam,
        IOperation BodyExpr,
        Location Location,
        string DisplayText,
        string? Because = null,
        IMethodSymbol? StubMethod = null,
        IOperation? GuardCondition = null,
        string? Clause = null);

    private sealed record LoopSpecGroup(
        ILoopOperation Loop,
        List<(IOperation Condition, Location Location, string DisplayText, string? Because)> LoopInvariants,
        List<(IOperation Measure, Location Location, string DisplayText, string? Because)> Decreases)
    {
        /// <summary>Loop contracts that are not among the first statements of the loop body (see CfgSsaLowerer.Loops.cs).</summary>
        public List<(Location Location, string DisplayText)> Misplaced { get; } = new();
    }

    private sealed class MethodSpecs
    {
        /// <summary>The <c>Spec.Decreases</c> calls in the method's leading contract block: its termination measure for recursion.</summary>
        public List<(IOperation Measure, Location Location, string DisplayText, string? Because)> MethodDecreases { get; } = new();
        public HashSet<SyntaxNode> AnnotationCalls { get; } = new();
        public List<RequiresSpec> Requires { get; } = new();
        public List<EnsuresSpec> Ensures { get; } = new();
        public List<LoopSpecGroup> Loops { get; } = new();
        public List<(string Contract, Location Location, string Error)> Errors { get; } = new();
    }

    internal sealed class BlockEnv
    {
        public Dictionary<ISymbol, SmtTypedTerm> Vars { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<CaptureId, SmtTypedTerm> Captures { get; } = new();
        public Dictionary<CaptureId, ISymbol> CaptureAliases { get; } = new();
        /// <summary>A capture that refers to one of several variables, by path: a <c>ref</c> conditional (#151).</summary>
        public Dictionary<CaptureId, List<(string Cond, ISymbol? Target)>> CaptureAliasChoices { get; } = new();
        public SmtTypedTerm? ThisOverride { get; set; }
        public SmtTypedTerm? SpecResult { get; set; }

        /// <summary>
        /// True in the constructor's own code, where <c>this</c> is the object being built (not in a body or contract of
        /// another member lowered at a call, whose <c>this</c> is that call's receiver).
        /// </summary>
        public bool BuildsThis { get; set; }

        public BlockEnv Clone()
        {
            var copy = new BlockEnv
            {
                ThisOverride = ThisOverride,
                SpecResult = SpecResult,
                BuildsThis = BuildsThis,
            };
            foreach (var kv in Vars) copy.Vars[kv.Key] = kv.Value;
            foreach (var kv in Captures) copy.Captures[kv.Key] = kv.Value;
            foreach (var kv in CaptureAliases) copy.CaptureAliases[kv.Key] = kv.Value;
            foreach (var kv in CaptureAliasChoices) copy.CaptureAliasChoices[kv.Key] = kv.Value;
            return copy;
        }
    }

    private sealed record IncomingEdge(BasicBlock From, string ReachCond, BlockEnv Env);

    private MethodSpecs _currentSpecs = new();
    private readonly Dictionary<ISymbol, SmtTypedTerm> _entryParamVars = new(SymbolEqualityComparer.Default);
    private SmtTypedTerm? _entryThis;

    public CfgSsaLowerer(
        Compilation compilation,
        IMethodSymbol method,
        bool trackProofPremises = false,
        bool closedEnums = false,
        bool nonDefaultImmutableArrays = false,
        bool extensionalCollectionEquality = false)
    {
        _compilation = compilation;
        _method = method;
        _trackProofPremises = trackProofPremises;
        _closedEnums = closedEnums;
        _nonDefaultImmutableArrays = nonDefaultImmutableArrays;
        _extensionalCollectionEquality = extensionalCollectionEquality;
        _requireNoOverflow = RequiresNoOverflow(method);
        _types = new SmtTypeSystem(UsesBitVectors(method));
        _structure = new StructuralModel(compilation, _types);
        _translator = new ContractExpressionTranslator(compilation, _types);
        _translator.DateDecomposer = DecomposeDayNumber;
        _translator.TicksDecomposer = DecomposeTicks;
        _translator.TimeOfDayDecomposer = DecomposeTimeOfDay;
        _translator.KnownTicksSplit = t => _knownTicksSplit.TryGetValue(t, out var split) ? split : null;
        _translator.KnownClock = o => _knownClock.TryGetValue(o, out var clock) ? clock : null;
    }

    public QueryLoweringOutcome LowerWithQuery(
        ControlFlowGraph cfg,
        ImmutableArray<IOperation> rawOperationBlocks,
        IOperation assertBodyOp,
        IParameterSymbol? resultParam,
        IParameterSymbol? thisParam,
        IReadOnlyList<IParameterSymbol> probeParams,
        string assertDisplay,
        IOperation? assumeBodyOp = null,
        bool assumeUsesResult = false,
        string? assumeDisplay = null)
    {
        _queryObligations.Clear();
        _queryAssertOp = assertBodyOp;
        _queryResultParam = resultParam;
        _queryThisParam = thisParam;
        _queryProbeParams = probeParams;
        _queryAssertDisplay = assertDisplay;
        _queryAssumeOp = assumeBodyOp;
        _queryAssumeUsesResult = assumeUsesResult;
        _queryAssumeDisplay = assumeDisplay;

        Lower(cfg, rawOperationBlocks);

        _queryAssertOp = null;
        _queryAssumeOp = null;
        return new QueryLoweringOutcome(_queryObligations.ToList(),
            _obligations.Where(ob => ob.Kind is "Precondition" or "Overflow" or "DivisionByZero" or "CollectionBounds").ToList(), _errors.ToList());
    }

    private Microsoft.CodeAnalysis.Text.TextSpan? _nonNullTargetSpan;

    /// <summary>
    /// Lowers the method with an extra <c>NonNullCheck</c> goal for the expression at <paramref name="targetSpan"/>.
    /// Returns every obligation, not only that goal: the goal is proved under the method's premises, which mean
    /// something only when the method's other obligations (loop invariants, callees' preconditions) hold too (#150).
    /// </summary>
    public LoweringOutcome LowerNonNullChecks(
        ControlFlowGraph cfg,
        ImmutableArray<IOperation> rawOperationBlocks,
        Microsoft.CodeAnalysis.Text.TextSpan targetSpan)
    {
        _nonNullTargetSpan = targetSpan;
        try
        {
            Lower(cfg, rawOperationBlocks);
            return new LoweringOutcome(_obligations.ToList(), _errors.ToList());
        }
        finally
        {
            _nonNullTargetSpan = null;
        }
    }

    /// <summary>Named premises recorded so far (only when constructed with <c>trackProofPremises: true</c>).</summary>
    internal IReadOnlyList<NamedPremise> Premises => _premises;

    /// <summary>Callee guarantees assumed so far, in the order they were asserted.</summary>
    internal IReadOnlyList<CalleeGuarantee> CalleeGuarantees => _calleeGuarantees;

    /// <summary>Goals emitted so far.</summary>
    internal int ObligationCount => _obligations.Count;

    /// <summary>
    /// Assertions made on entry: the rules of the receiver's and parameters' types and the method's preconditions.
    /// Set once lowering has passed the entry.
    /// </summary>
    internal int EntryAssertionCount { get; private set; }

    /// <summary>How many of the entry assertions are rules someone wrote: <c>Spec.Requires</c>, <c>IsValid</c>, <c>[Invariant]</c>.</summary>
    internal int EntryUserRuleCount { get; private set; }

    /// <summary>
    /// Lowers only the method's entry (its parameters, their types' rules and its preconditions), not its body.
    /// Used for a method whose body is not written yet (<c>Spec.Hole</c>).
    /// </summary>
    public LoweringOutcome LowerEntry(ControlFlowGraph cfg, ImmutableArray<IOperation> rawOperationBlocks)
    {
        _entryOnly = true;
        try
        {
            return Lower(cfg, rawOperationBlocks);
        }
        finally
        {
            _entryOnly = false;
        }
    }

    /// <summary>
    /// The rules of <paramref name="type"/> asserted on one value of it: <c>IsValid</c>, <c>[Invariant]</c> and the rules
    /// of its fields' types. <paramref name="userRules"/> counts the rules someone wrote among them.
    /// </summary>
    internal string TypeRulePremises(ITypeSymbol type, Location location, out int userRules)
    {
        var term = new SmtTypedTerm("v_value", type);
        _decls.Add($"(declare-const v_value {_types.GetSort(type)})");
        var before = _userRuleCount;
        EmitTypeAssumptions(term, location);
        userRules = _userRuleCount - before;
        return PremisePrefix(_assertions.Count);
    }

    /// <summary>Errors found while lowering so far.</summary>
    internal IReadOnlyList<(string Contract, Location Location, string Error)> Errors => _errors;

    /// <summary>All declarations, then the first <paramref name="assertionCount"/> assertions.</summary>
    internal string PremisePrefix(int assertionCount) =>
        string.Join("\n", _types.Declarations.Concat(_decls).Concat(_defines).Concat(_assertions.Take(assertionCount)));

    /// <summary>
    /// The premises a callee guarantee is checked against (#205): every assertion made before it, and every assertion
    /// made after it except the guarantees of calls (this one included). The later ones are the translation's own facts
    /// (decimal rounding, strings, collections, calendars, type ranges, the definitions of later values) and the rules
    /// assumed of later values. Each of them holds wherever the method runs, each under its own path, so a guarantee that
    /// clashes with one of them on its path makes every later goal on that path vacuous, although the method's premises
    /// hold as a whole. A later guarantee is left out: it is checked on its own, with this one among its earlier assertions,
    /// so a clash between the two is reported at the guarantee that comes second.
    /// </summary>
    internal string GuaranteePremises(CalleeGuarantee guarantee)
    {
        var prefix = PremisePrefix(guarantee.AssertionsBefore);
        var later = new List<string>();
        for (var i = guarantee.AssertionsBefore; i < _assertions.Count; i++)
        {
            if (_assertionKinds[i] != "CalleeEnsures") later.Add(_assertions[i]);
        }

        return later.Count == 0 ? prefix : prefix + "\n" + string.Join("\n", later);
    }

    /// <summary>Test seam: when set on the current async flow, lowering throws an unexpected exception.</summary>
    internal static readonly System.Threading.AsyncLocal<bool> SimulateInternalFailure = new();

    public LoweringOutcome Lower(ControlFlowGraph cfg, ImmutableArray<IOperation> rawOperationBlocks)
    {
        if (SimulateInternalFailure.Value)
        {
            throw new InvalidOperationException("simulated lowering bug");
        }

        try
        {
            return LowerCore(cfg, rawOperationBlocks);
        }
        catch (ContractLoweringException ex)
        {
            // Body and CFG expressions can be unsupported just like specification predicates.
            _errors.Add((_method.Name, _method.Locations.FirstOrDefault() ?? Location.None, ex.Message));
            return new LoweringOutcome(_obligations, _errors);
        }
    }

    private LoweringOutcome LowerCore(ControlFlowGraph cfg, ImmutableArray<IOperation> rawOperationBlocks)
    {
        var methodLoc = _method.Locations.FirstOrDefault() ?? Location.None;
        var entryEnv = new BlockEnv { BuildsThis = BuildsThis };
        _entryParamVars.Clear();
        _cfg = cfg;
        // A void method's or constructor's postconditions are checked where its body ends, not where an initializer
        // or a primary constructor's base call (lowered with the constructor as its method) ends (#116).
        _checkVoidExit = _method.ReturnsVoid &&
                         cfg.OriginalOperation is IConstructorBodyOperation or IMethodBodyOperation or IBlockOperation;
        _entryThis = null;

        RequireCheckedStaticInitializationOnEntry();

        DeclareEntryReceiver(entryEnv, methodLoc);

        CheckTypeNotNullable(_method.ReturnType, 0);
        DeclareEntryParameters(entryEnv, methodLoc);

        ReadMethodSpecs(rawOperationBlocks);

        AssumeEntryPreconditions(entryEnv);

        LowerMethodDecreasesOnEntry(entryEnv);

        AssumeQueryAssumptionOnEntry(entryEnv, methodLoc);

        EntryAssertionCount = _assertions.Count;
        EntryUserRuleCount = _userRuleCount;

        if (_entryOnly || _errors.Count > 0 || cfg.Blocks.Length == 0)
        {
            return new LoweringOutcome(_obligations, _errors);
        }

        var backEdges = FindBackEdges(cfg);
        var (loopBlocksByHeader, innerLoopBlocks) = FindNaturalLoops(cfg, backEdges);

        _loopBlocksByHeader = loopBlocksByHeader;
        var rpo = ComputeRpoIgnoringBackEdges(cfg, backEdges);
        var incoming = new Dictionary<BasicBlock, List<IncomingEdge>>();
        foreach (var b in cfg.Blocks) incoming[b] = new List<IncomingEdge>();

        incoming[cfg.Blocks[0]].Add(new IncomingEdge(cfg.Blocks[0], "true", entryEnv));

        foreach (var block in rpo)
        {
            if (block.Kind == BasicBlockKind.Exit || innerLoopBlocks.Contains(block))
            {
                continue;
            }

            var edges = incoming[block];
            if (edges.Count == 0)
            {
                continue;
            }

            if (loopBlocksByHeader.TryGetValue(block, out var loopBody))
            {
                LowerNaturalLoop(block, loopBody, edges, backEdges, incoming);
                continue;
            }

            var (gamma, env) = MergeIncomingEdges(edges);
            LowerBasicBlock(block, gamma, env, incoming);
        }

        return new LoweringOutcome(_obligations, _errors);
    }

    /// <summary>Declares the receiver of an instance method, and assumes what its type says of it.</summary>
    private void DeclareEntryReceiver(BlockEnv entryEnv, Location methodLoc)
    {
        if (!_method.IsStatic && _method.ContainingType is { } recvType)
        {
            var sort = _types.GetSort(recvType);
            // Not "p_this": a parameter named @this would get that name.
            const string thisSmt = "p_$this";
            _decls.Add($"(declare-const {thisSmt} {sort})");
            _trackedParams.Add(("this", thisSmt));
            var thisTerm = new SmtTypedTerm(thisSmt, recvType);
            AssumeNotNull(thisTerm, methodLoc);
            _entryThis = thisTerm;
            entryEnv.ThisOverride = thisTerm;
            _entryAssumptionDepth++;
            if (_method.MethodKind == MethodKind.Constructor)
            {
                // The object a constructor builds does not keep its type's rules yet: its fields hold defaults, then what
                // the base constructor and this body store. Only the shape of its fields' types is assumed (#108).
                _withoutTypeRules++;
                try
                {
                    EmitTypeAssumptions(thisTerm, methodLoc);
                }
                finally
                {
                    _withoutTypeRules--;
                }
            }
            else
            {
                EmitTypeAssumptions(thisTerm, methodLoc);
            }

            _entryAssumptionDepth--;
        }
    }

    /// <summary>Declares each parameter, and assumes what its type and attributes say of it.</summary>
    private void DeclareEntryParameters(BlockEnv entryEnv, Location methodLoc)
    {
        foreach (var p in _method.Parameters)
        {
            CheckTypeNotNullable(p.Type, 0);
            var sort = _types.GetSort(p.Type);
            var smtName = "p_" + SmtTypeSystem.SymbolPart(p.Name);
            _decls.Add($"(declare-const {smtName} {sort})");
            _trackedParams.Add((p.Name, smtName));
            var pTerm = new SmtTypedTerm(smtName, p.Type);
            entryEnv.Vars[p] = pTerm;
            _entryParamVars[p] = pTerm;
            var pLoc = p.Locations.FirstOrDefault() ?? methodLoc;
            _entryAssumptionDepth++;
            EmitParameterAssumptions(p, pTerm, pLoc);
            AssumeStringReadInFits(pTerm, "true", pLoc);
            if (!_nonDefaultImmutableArrays &&
                VerifiableSymbolHelpers.IsNonDefaultParameter(p, globalNonDefault: false) &&
                _types.TryGetSequenceInfo(p.Type, out _, out var pSeqId, out _, out var pIsImmArr) &&
                pIsImmArr)
            {
                AddAssertion($"(not (seq_is_default_{pSeqId} {pTerm.Term}))", "NonDefault", $"[NonDefault] parameter '{p.Name}'", pLoc);
            }

            _entryAssumptionDepth--;
        }
    }

    /// <summary>Reads the method's contracts, and refuses what cannot be checked: code that depends on a run-time type, and a postcondition on an iterator.</summary>
    private void ReadMethodSpecs(ImmutableArray<IOperation> rawOperationBlocks)
    {
        _currentSpecs = ExtractMethodSpecs(_compilation, _method, rawOperationBlocks);
        foreach (var err in _currentSpecs.Errors)
        {
            _errors.Add(err);
        }

        foreach (var block in rawOperationBlocks)
        {
            if (FindRuntimeTypeDependence(block, _compilation) is { } runtimeTypeReason)
            {
                throw new ContractLoweringException(runtimeTypeReason);
            }
        }

        // An iterator's postcondition is about the sequence it yields, which the model does not build: each
        // `yield return` hands out one item and `yield break` ends the sequence, so nothing would check it (#151).
        if (IsIterator(_method))
        {
            foreach (var ens in _currentSpecs.Ensures)
            {
                _errors.Add((ens.DisplayText, ens.Location,
                    "A postcondition on an iterator (a method with 'yield return' or 'yield break') is not checked: it is about the sequence the iterator yields, which the prover does not build. Return an ImmutableArray<T> built in the method instead, or state the facts as preconditions of the code that uses the items."));
            }
        }
    }

    /// <summary>Assumes the method's preconditions at its entry.</summary>
    private void AssumeEntryPreconditions(BlockEnv entryEnv)
    {
        // Method Spec.Requires / Spec.RequiresWhen entry assumptions
        var unguardedRequires = new List<string>();
        _entryAssumptionDepth++;
        foreach (var req in _currentSpecs.Requires)
        {
            try
            {
                if (req.GuardCondition is not null)
                {
                    var guardTerm = LowerSpecGoal(req.GuardCondition, "true", entryEnv);
                    var reqTerm = LowerSpecGoal(req.Condition, guardTerm.Term, entryEnv);
                    AddAssertion($"(=> {guardTerm.Term} {reqTerm.Term})", "Requires", req.DisplayText, req.Location, req.Because, req.Clause);
                }
                else
                {
                    var reqTerm = LowerSpecGoal(req.Condition, "true", entryEnv);
                    AddAssertion(reqTerm.Term, "Requires", req.DisplayText, req.Location, req.Because, req.Clause);
                    unguardedRequires.Add(reqTerm.Term);
                }
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((req.DisplayText, req.Location, ex.Message));
            }
        }

        _entryAssumptionDepth--;

        // Every unguarded precondition holds on every path: what they say of a decimal's places and size (#163).
        if (unguardedRequires.Count > 0)
        {
            RecordDecimalShapesFromPremise($"(and {string.Join(" ", unguardedRequires)})");
        }
    }

    /// <summary>Evaluates the method's own measure at its entry, so that an error in it is reported.</summary>
    private void LowerMethodDecreasesOnEntry(BlockEnv entryEnv)
    {
        // A method's own Spec.Decreases measure is evaluated on entry, after its preconditions.
        foreach (var dec in _currentSpecs.MethodDecreases)
        {
            try
            {
                LowerSpecGoal(dec.Measure, "true", entryEnv);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((dec.DisplayText, dec.Location, ex.Message));
            }
        }
    }

    /// <summary>Assumes the assumption of a query, when it does not name the result.</summary>
    private void AssumeQueryAssumptionOnEntry(BlockEnv entryEnv, Location methodLoc)
    {
        if (_queryAssumeOp is not null && !_queryAssumeUsesResult)
        {
            try
            {
                var assumeEnv = BuildQueryEnv(entryEnv, resultTerm: null);
                var assumeTerm = LowerExpression(_queryAssumeOp, "true", assumeEnv, emitObligations: false);
                AddAssertion(assumeTerm.Term, "QueryAssumption", _queryAssumeDisplay ?? "assumption", methodLoc);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((_queryAssumeDisplay ?? "assumption", methodLoc, ex.Message));
            }
        }
    }

    /// <summary>The blocks of each natural loop, by loop header, and the blocks that are inside a loop but are not its header.</summary>
    private static (Dictionary<BasicBlock, HashSet<BasicBlock>> LoopBlocksByHeader, HashSet<BasicBlock> InnerLoopBlocks) FindNaturalLoops(ControlFlowGraph cfg, HashSet<(BasicBlock Src, BasicBlock Dst)> backEdges)
    {
        var loopHeaders = new Dictionary<BasicBlock, List<BasicBlock>>();
        foreach (var (src, dst) in backEdges)
        {
            if (!loopHeaders.TryGetValue(dst, out var srcs))
            {
                srcs = new List<BasicBlock>();
                loopHeaders[dst] = srcs;
            }
            srcs.Add(src);
        }

        var loopBlocksByHeader = new Dictionary<BasicBlock, HashSet<BasicBlock>>();
        var innerLoopBlocks = new HashSet<BasicBlock>();
        foreach (var kv in loopHeaders)
        {
            var body = CollectNaturalLoopBlocks(kv.Key, kv.Value, cfg);
            loopBlocksByHeader[kv.Key] = body;
            foreach (var b in body)
            {
                if (!ReferenceEquals(b, kv.Key))
                {
                    innerLoopBlocks.Add(b);
                }
            }
        }

        return (loopBlocksByHeader, innerLoopBlocks);
    }

    public static bool MethodHasSpecRequires(Compilation compilation, IMethodSymbol method)
    {
        // A partial method's contract is in its implementing declaration (#252).
        foreach (var synRef in VerifiableSymbolHelpers.CodeSyntaxReferences(method))
        {
            // A constructor too: its preconditions are checked where `: base(...)` or `: this(...)` calls it.
            if (synRef.GetSyntax() is BaseMethodDeclarationSyntax md &&
                compilation.ContainsSyntaxTree(md.SyntaxTree))
            {
                var model = compilation.GetSemanticModel(md.SyntaxTree);
                foreach (var inv in LeadingContractBlock.GetLeadingSpecCalls(md, c => VerifiableSymbolHelpers.BindsToSpec(model, c)))
                {
                    if (model.GetSymbolInfo(inv).Symbol is IMethodSymbol target &&
                        (VerifiableSymbolHelpers.IsSpecCall(target, "Requires") ||
                         VerifiableSymbolHelpers.IsSpecCall(target, "RequiresWhen")))
                    {
                        return true;
                    }
                }
            }
        }
        return CrossAssemblyContractCache.HasRequires(compilation, method);
    }

    /// <summary>True if this <c>Spec.Requires</c> / <c>Spec.RequiresWhen</c> is in its member's leading contract block.</summary>
    private static bool IsPreconditionCall(Compilation compilation, IInvocationOperation inv)
    {
        var model = inv.SemanticModel;
        if (model is null || model.SyntaxTree != inv.Syntax.SyntaxTree)
        {
            if (!compilation.ContainsSyntaxTree(inv.Syntax.SyntaxTree))
            {
                return false;
            }
            model = compilation.GetSemanticModel(inv.Syntax.SyntaxTree);
        }
        return VerifiableSymbolHelpers.IsPrecondition(model, inv.Syntax);
    }

    /// <summary>What reading the contracts of one method needs, and where the contracts it finds go.</summary>
    private sealed record SpecWalk(
        Compilation Compilation,
        IMethodSymbol Method,
        MethodSpecs Specs,
        Dictionary<ILoopOperation, LoopSpecGroup> LoopGroups,
        Dictionary<ILoopOperation, HashSet<SyntaxNode>> LoopLeadingCalls);

    /// <summary>One call of a Spec method, with what every kind of clause reads from it.</summary>
    private sealed record SpecCall(IInvocationOperation Inv, Location Loc, string Text, string? Because, string? Clause);

    private static MethodSpecs ExtractMethodSpecs(
        Compilation compilation,
        IMethodSymbol method,
        ImmutableArray<IOperation> existingBlocks)
    {
        if (existingBlocks.IsDefaultOrEmpty && VerifiableSymbolHelpers.PartialImplementation(method) is { } partialImpl)
        {
            return BindPartialImplementationSpecs(compilation, partialImpl);
        }

        var specs = new MethodSpecs();
        var roots = CollectSpecRoots(compilation, method, existingBlocks);

        if (roots.Count == 0 &&
            existingBlocks.IsDefaultOrEmpty &&
            CrossAssemblyContractCache.TryGetMethodSpecs(compilation, method, out var extReqs, out var extEns))
        {
            AddExternalSpecs(specs, extReqs, extEns);

            return specs;
        }

        var loopGroups = new Dictionary<ILoopOperation, LoopSpecGroup>();
        var loopLeadingCalls = new Dictionary<ILoopOperation, HashSet<SyntaxNode>>();
        var walk = new SpecWalk(compilation, method, specs, loopGroups, loopLeadingCalls);

        foreach (var root in roots)
        {
            WalkSpecs(root, enclosingLoop: null, walk);
        }

        return specs;
    }

    /// <summary>The contract of a partial method: written in the implementing declaration, against its parameters.</summary>
    private static MethodSpecs BindPartialImplementationSpecs(Compilation compilation, IMethodSymbol partialImpl)
    {
        // A call binds to a partial method's defining declaration, which has no body; the contract is written in the
        // implementing declaration, against its parameters (#252: before, a caller assumed no precondition at all).
        var implSpecs = ExtractMethodSpecs(compilation, partialImpl, default);
        var bound = new MethodSpecs();
        bound.MethodDecreases.AddRange(implSpecs.MethodDecreases);
        bound.AnnotationCalls.UnionWith(implSpecs.AnnotationCalls);
        bound.Requires.AddRange(implSpecs.Requires.Select(r => r.StubMethod is null ? r with { StubMethod = partialImpl } : r));
        bound.Ensures.AddRange(implSpecs.Ensures.Select(e => e.StubMethod is null ? e with { StubMethod = partialImpl } : e));
        bound.Loops.AddRange(implSpecs.Loops);
        bound.Errors.AddRange(implSpecs.Errors);
        return bound;
    }

    /// <summary>The operations to read contracts from: the blocks given, or the method's bodies in this compilation.</summary>
    private static List<IOperation> CollectSpecRoots(Compilation compilation, IMethodSymbol method, ImmutableArray<IOperation> existingBlocks)
    {
        var roots = new List<IOperation>();

        if (!existingBlocks.IsDefaultOrEmpty)
        {
            roots.AddRange(existingBlocks);
        }
        else
        {
            foreach (var synRef in method.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if (!compilation.SyntaxTrees.Contains(syn.SyntaxTree))
                {
                    continue;
                }

                var model = compilation.GetSemanticModel(syn.SyntaxTree);
                if (model.GetOperation(syn) is { } bodyOp)
                {
                    roots.Add(bodyOp);
                }
            }
        }

        return roots;
    }

    /// <summary>The contract another assembly recorded for the method.</summary>
    private static void AddExternalSpecs(MethodSpecs specs, IReadOnlyList<CrossAssemblyContractCache.StubEntry> extReqs, IReadOnlyList<CrossAssemblyContractCache.StubEntry> extEns)
    {
        foreach (var req in extReqs)
        {
            specs.Requires.Add(new RequiresSpec(
                req.Expression,
                Location.None,
                $"Spec.Requires({req.RawExpression})",
                req.Description,
                req.StubMethod));
        }

        foreach (var ens in extEns)
        {
            var resultParam = ens.StubMethod.Parameters.LastOrDefault(p => p.Name == CrossAssemblyContractCache.ResultPlaceholder);
            specs.Ensures.Add(new EnsuresSpec(
                resultParam,
                ens.Expression,
                Location.None,
                $"Spec.Ensures({ens.RawExpression})",
                ens.Description,
                ens.StubMethod));
        }
    }

    /// <summary>Walks the operations of a body and records each Spec call; a nested function is not read.</summary>
    private static void WalkSpecs(IOperation op, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        if (op is ILocalFunctionOperation or IAnonymousFunctionOperation)
        {
            return;
        }

        if (op is ILoopOperation loopOp)
        {
            if (!walk.LoopGroups.ContainsKey(loopOp))
            {
                RegisterLoop(loopOp, walk);
            }

            foreach (var child in op.ChildOperations)
            {
                WalkSpecs(child, loopOp, walk);
            }
            return;
        }

        if (op is IInvocationOperation inv &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal) &&
            TryReadSpecCall(inv, enclosingLoop, walk))
        {
            return;
        }

        foreach (var child in op.ChildOperations)
        {
            WalkSpecs(child, enclosingLoop, walk);
        }
    }

    /// <summary>Starts the contract group of a loop, with the calls that lead its body.</summary>
    private static void RegisterLoop(ILoopOperation loopOp, SpecWalk walk)
    {
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;

        var grp = new LoopSpecGroup(loopOp, new(), new());
        loopGroups[loopOp] = grp;
        specs.Loops.Add(grp);
        loopLeadingCalls[loopOp] = LeadingLoopContractCalls(loopOp);
    }

    /// <summary>Records the clause of one Spec call. False when the call is no contract clause, so the walk goes on into it.</summary>
    private static bool TryAddSpecClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        switch (inv.TargetMethod.Name)
        {
            case "Requires" when inv.Arguments.Length is 2 or 3:
                specs.Requires.Add(new RequiresSpec(GetOrderedArgOp(inv, 0), loc, text, because, Clause: clause));
                return true;

            case "RequiresWhen" when inv.Arguments.Length is 3 or 4:
                specs.Requires.Add(new RequiresSpec(GetOrderedArgOp(inv, 1), loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
                return true;

            case "Ensures" when inv.TargetMethod.TypeArguments.Length == 1 && inv.Arguments.Length is 2 or 3:
                AddTypedEnsuresClause(call, walk);
                return true;

            case "Ensures" when inv.TargetMethod.TypeArguments.Length == 0 && inv.Arguments.Length is 2 or 3:
                specs.Ensures.Add(new EnsuresSpec(null, GetOrderedArgOp(inv, 0), loc, text, because, Clause: clause));
                return true;

            case "EnsuresWhen" when inv.TargetMethod.TypeArguments.Length == 1 && inv.Arguments.Length is 3 or 4:
                AddTypedEnsuresWhenClause(call, walk);
                return true;

            case "EnsuresWhen" when inv.TargetMethod.TypeArguments.Length == 0 && inv.Arguments.Length is 3 or 4:
                specs.Ensures.Add(new EnsuresSpec(null, GetOrderedArgOp(inv, 1), loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
                return true;

            case "LoopInvariant" when inv.Arguments.Length is 2 or 3:
                AddLoopInvariantClause(call, enclosingLoop, walk);
                return true;

            case "Decreases" when inv.Arguments.Length is 2 or 3:
                AddDecreasesClause(call, enclosingLoop, walk);
                return true;
        }

        return false;
    }

    /// <summary>Reads one Spec call: refuses a state change in its arguments, drops a misplaced Requires, records the clause.</summary>
    private static bool TryReadSpecCall(IInvocationOperation inv, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var compilation = walk.Compilation;
        var method = walk.Method;
        var specs = walk.Specs;

        var loc = inv.Syntax.GetLocation();
        var text = inv.Syntax.ToString();
        if (inv.TargetMethod.Name is "Ensures" or "EnsuresWhen" or "Requires" or "RequiresWhen" or "LoopInvariant" or "Decreases")
            specs.AnnotationCalls.Add(inv.Syntax);

        if (SpecArgumentStateChange(inv) is { } specEffect)
        {
            // #266: a contract is a fact, and the compiler removes the call with its arguments.
            specs.Errors.Add((text, loc, specEffect));
            return true;
        }

        var because = ReadBecause(inv);
        var clause = ClauseCatalog.FromInvocation(inv, method)?.Clause;

        // A Requires outside the leading contract block is not a precondition. VerifiableSmtAnalyzer reports it
        // as VER101; here it is dropped, so it is neither assumed at entry nor required of callers.
        if (inv.TargetMethod.Name is "Requires" or "RequiresWhen" &&
            !IsPreconditionCall(compilation, inv))
        {
            return true;
        }

        return TryAddSpecClause(new SpecCall(inv, loc, text, because, clause), enclosingLoop, walk);
    }

    /// <summary>The plain-English reason of a Spec call: its last argument, when it is written.</summary>
    private static string? ReadBecause(IInvocationOperation inv)
    {
        var isWhen = inv.TargetMethod.Name is "RequiresWhen" or "EnsuresWhen";
        var becauseIdx = isWhen ? 2 : 1;
        var because = inv.Arguments.Length > becauseIdx
            ? ExtractConstantStringArg(GetOrderedArgOp(inv, becauseIdx))
            : null;
        return because;
    }

    /// <summary>Spec.Ensures&lt;T&gt;: a postcondition about the result, written as a lambda.</summary>
    private static void AddTypedEnsuresClause(SpecCall call, SpecWalk walk)
    {
        var method = walk.Method;
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        var declaredType = inv.TargetMethod.TypeArguments[0];
        // The contract is written against the declaration: a generic method's Spec.Ensures<Box<T>> is checked
        // against the declaration's result, not an instantiation's Box<int> (#228).
        if (!SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method)) &&
            !SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method.OriginalDefinition)))
        {
            specs.Errors.Add((text, loc,
                $"Spec.Ensures<{declaredType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}> type argument does not match method return type '{ResultType(method).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'."));
            return;
        }

        if (!TryExtractLambdaPredicate(GetOrderedArgOp(inv, 0), out var lambdaParam, out var bodyExpr, out var lambdaError))
        {
            specs.Errors.Add((text, loc, lambdaError!));
            return;
        }

        specs.Ensures.Add(new EnsuresSpec(lambdaParam, bodyExpr!, loc, text, because, Clause: clause));
    }

    /// <summary>Spec.EnsuresWhen&lt;T&gt;: a guarded postcondition about the result, written as a lambda.</summary>
    private static void AddTypedEnsuresWhenClause(SpecCall call, SpecWalk walk)
    {
        var method = walk.Method;
        var specs = walk.Specs;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;
        var clause = call.Clause;

        var declaredType = inv.TargetMethod.TypeArguments[0];
        // The contract is written against the declaration: a generic method's Spec.EnsuresWhen<Box<T>> is checked
        // against the declaration's result, not an instantiation's Box<int> (#228).
        if (!SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method)) &&
            !SymbolEqualityComparer.Default.Equals(declaredType, ResultType(method.OriginalDefinition)))
        {
            specs.Errors.Add((text, loc,
                $"Spec.EnsuresWhen<{declaredType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}> type argument does not match method return type '{ResultType(method).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'."));
            return;
        }

        if (!TryExtractLambdaPredicate(GetOrderedArgOp(inv, 1), out var lambdaParam, out var bodyExpr, out var lambdaError))
        {
            specs.Errors.Add((text, loc, lambdaError!));
            return;
        }

        specs.Ensures.Add(new EnsuresSpec(lambdaParam, bodyExpr!, loc, text, because, GuardCondition: GetOrderedArgOp(inv, 0), Clause: clause));
    }

    /// <summary>Spec.LoopInvariant: an invariant of the loop whose body it leads.</summary>
    private static void AddLoopInvariantClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;

        if (enclosingLoop is null)
        {
            specs.Errors.Add((text, loc, "Spec.LoopInvariant(...) must be called inside a loop body."));
            return;
        }
        if (!loopLeadingCalls[enclosingLoop].Contains(inv.Syntax))
        {
            loopGroups[enclosingLoop].Misplaced.Add((loc, text));
            return;
        }
        loopGroups[enclosingLoop].LoopInvariants.Add((GetOrderedArgOp(inv, 0), loc, text, because));
    }

    /// <summary>Spec.Decreases: the measure of its loop, or of the method when it is in the leading contract block.</summary>
    private static void AddDecreasesClause(SpecCall call, ILoopOperation? enclosingLoop, SpecWalk walk)
    {
        var compilation = walk.Compilation;
        var specs = walk.Specs;
        var loopGroups = walk.LoopGroups;
        var loopLeadingCalls = walk.LoopLeadingCalls;
        var inv = call.Inv;
        var loc = call.Loc;
        var text = call.Text;
        var because = call.Because;

        if (enclosingLoop is null)
        {
            if (IsPreconditionCall(compilation, inv))
            {
                specs.MethodDecreases.Add((GetOrderedArgOp(inv, 0), loc, text, because));
                return;
            }
            specs.Errors.Add((text, loc, "Spec.Decreases(...) must be called inside a loop body, or at the top of a recursive method."));
            return;
        }
        if (!loopLeadingCalls[enclosingLoop].Contains(inv.Syntax))
        {
            loopGroups[enclosingLoop].Misplaced.Add((loc, text));
            return;
        }
        loopGroups[enclosingLoop].Decreases.Add((GetOrderedArgOp(inv, 0), loc, text, because));
    }

    /// <summary>
    /// What a postcondition's result is: the return type, or for a constructor the type it builds, since its "result"
    /// is the object it built (#116).
    /// </summary>
    internal static ITypeSymbol ResultType(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Constructor && method.ContainingType is { } built ? built : method.ReturnType;

    private static bool TryExtractLambdaPredicate(
        IOperation argOp,
        out IParameterSymbol? param,
        out IOperation? bodyExpr,
        out string? error)
    {
        var cur = argOp;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
        }

        if (cur is IDelegateCreationOperation del)
        {
            cur = del.Target;
        }

        if (cur is IAnonymousFunctionOperation anon &&
            anon.Symbol.Parameters.Length == 1 &&
            anon.Body is { Operations.Length: 1 } block &&
            block.Operations[0] is IReturnOperation { ReturnedValue: { } retExpr })
        {
            param = anon.Symbol.Parameters[0];
            bodyExpr = retExpr;
            error = null;
            return true;
        }

        param = null;
        bodyExpr = null;
        error = "Spec.Ensures<TResult> requires a single-expression lambda predicate such as 'result => ...'.";
        return false;
    }

    private LoopSpecGroup? FindLoopSpecGroup(BasicBlock header, HashSet<BasicBlock> loopBody)
    {
        var anchorSpan = header.BranchValue?.Syntax.Span
            ?? CommonSpanOfLoopOperations(loopBody);

        if (anchorSpan is null)
        {
            return null;
        }

        LoopSpecGroup? best = null;
        foreach (var grp in _currentSpecs.Loops)
        {
            var loopSpan = grp.Loop.Syntax.Span;
            if (loopSpan.Contains(anchorSpan.Value))
            {
                if (best is null || loopSpan.Length < best.Loop.Syntax.Span.Length)
                {
                    best = grp;
                }
            }
        }
        return best;
    }

    private void LowerNaturalLoop(
        BasicBlock header,
        HashSet<BasicBlock> loopBody,
        List<IncomingEdge> preEdges,
        HashSet<(BasicBlock Src, BasicBlock Dst)> backEdges,
        Dictionary<BasicBlock, List<IncomingEdge>> incoming,
        EdgeSink? enclosingExit = null)
    {
        // Where an edge that leaves this loop goes: to the code after it, or (for a loop nested in another loop's
        // body) back into the enclosing loop's own dispatch.
        var exit = enclosingExit ?? ((src, dst, edgeGamma, edgeEnv) =>
        {
            if (dst.Kind != BasicBlockKind.Exit)
            {
                incoming[dst].Add(new IncomingEdge(src, edgeGamma, edgeEnv.Clone()));
            }
            else
            {
                VerifyVoidExit(edgeGamma, edgeEnv);
            }
        });
        var (preGamma, preEnv) = MergeIncomingEdges(preEdges);
        var headerLoc = header.BranchValue?.Syntax.GetLocation() ?? _method.Locations.FirstOrDefault() ?? Location.None;

        var loopSpecs = FindLoopSpecGroup(header, loopBody);
        var loopInvs = loopSpecs?.LoopInvariants ?? new List<(IOperation Condition, Location Location, string DisplayText, string? Because)>();
        var decreasesExprs = loopSpecs?.Decreases ?? new List<(IOperation Measure, Location Location, string DisplayText, string? Because)>();
        CheckLoopRules(loopSpecs, headerLoc);

        CheckLoopSpecsOnEntry(loopInvs, decreasesExprs, preGamma, preEnv);

        var loopEnv = HavocLoopVariables(header, loopBody, preEnv, preGamma, headerLoc);

        var invAssumptions = AssumeLoopInvariants(loopInvs, loopBody, preEnv, loopEnv, preGamma);

        var (decBeforeTerms, bodyEntryAssumptions) = LowerLoopMeasures(decreasesExprs, preGamma, loopEnv);

        var loopGamma = preGamma;
        foreach (var a in invAssumptions)
        {
            loopGamma = CombineAnd(loopGamma, a);
        }

        // Simulate header condition in loopEnv
        var headerWorkEnv = loopEnv.Clone();
        foreach (var op in header.Operations)
        {
            LowerOperation(op, loopGamma, headerWorkEnv);
        }

        var condDest = header.ConditionalSuccessor?.Destination;
        var fallDest = header.FallThroughSuccessor?.Destination;
        var (condBranchCond, fallBranchCond) = LowerLoopHeaderBranch(header, loopGamma, headerWorkEnv);

        var bodyIncoming = new Dictionary<BasicBlock, List<IncomingEdge>>();
        foreach (var b in loopBody) bodyIncoming[b] = new List<IncomingEdge>();
        var frame = new LoopFrame(header, loopBody, bodyIncoming, exit, loopInvs, decBeforeTerms);

        // The header's own edges go through the same dispatch as every other block's. An edge from the header back to
        // itself (a do-while whose body is one block) is a back edge: the invariant and measure are checked on it.
        if (condDest is not null)
        {
            var edgeGamma = condBranchCond is not null ? CombineAnd(loopGamma, condBranchCond) : loopGamma;
            edgeGamma = AssumeMeasuresIfEntering(edgeGamma, condDest, header, loopBody, bodyEntryAssumptions);
            DispatchLoopBodyEdge(header, condDest, edgeGamma, ThroughFinally(header.ConditionalSuccessor, edgeGamma, headerWorkEnv), frame);
        }

        if (fallDest is not null && header.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Regular)
        {
            var edgeGamma = fallBranchCond is not null ? CombineAnd(loopGamma, fallBranchCond) : loopGamma;
            edgeGamma = AssumeMeasuresIfEntering(edgeGamma, fallDest, header, loopBody, bodyEntryAssumptions);
            DispatchLoopBodyEdge(header, fallDest, edgeGamma, ThroughFinally(header.FallThroughSuccessor, edgeGamma, headerWorkEnv), frame);
        }

        var bodyOrder = ComputeSubgraphRpo(header, loopBody, backEdges);
        var nestedLoopBlocks = new HashSet<BasicBlock>();
        foreach (var b in bodyOrder)
        {
            if (ReferenceEquals(b, header)) continue;
            if (nestedLoopBlocks.Contains(b)) continue;
            var bEdges = bodyIncoming[b];
            if (bEdges.Count == 0) continue;

            // A loop nested in this loop's body is lowered as a loop of its own, entered by the edges collected so far.
            if (_loopBlocksByHeader.TryGetValue(b, out var nestedBody))
            {
                foreach (var nb in nestedBody)
                {
                    if (!ReferenceEquals(nb, b)) nestedLoopBlocks.Add(nb);
                }
                LowerNaturalLoop(b, nestedBody, bEdges, backEdges, incoming,
                    (nSrc, nDst, nGamma, nEnv) => DispatchLoopBodyEdge(nSrc, nDst, nGamma, nEnv, frame));
                continue;
            }

            LowerLoopBodyBlock(b, bEdges, frame);
        }
    }

    /// <summary>Each loop invariant holds, and each measure is not negative, before the first pass.</summary>
    private void CheckLoopSpecsOnEntry(List<(IOperation Condition, Location Location, string DisplayText, string? Because)> loopInvs, List<(IOperation Measure, Location Location, string DisplayText, string? Because)> decreasesExprs, string preGamma, BlockEnv preEnv)
    {
        // 1. Check LoopInvariant entry and Decreases >= 0 at pre-loop state
        foreach (var (condOp, loc, display, because) in loopInvs)
        {
            try
            {
                var invTerm = LowerSpecGoal(condOp, preGamma, preEnv);
                AddObligation("LoopInvariantEntry", $"{display} on entry", loc, preGamma, invTerm.Term, because);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }

        foreach (var (decOp, loc, display, because) in decreasesExprs)
        {
            try
            {
                var decTerm = LowerSpecGoal(decOp, preGamma, preEnv);
                var zero = _translator.FormatIntLiteral(0, _types.GetSort(decTerm.Type) == "(_ BitVec 64)" ? 64 : 32);
                var geOp = ContractExpressionTranslator.IsBitVecSort(_types.GetSort(decTerm.Type)) ? "bvsge" : ">=";
                AddObligation("LoopDecreasesEntry", $"{display} >= 0 on entry", loc, preGamma, $"({geOp} {decTerm.Term} {zero})", because);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }
    }

    /// <summary>The state at the loop head: each variable the body assigns gets a fresh value, with what is assumed of it on every pass.</summary>
    private BlockEnv HavocLoopVariables(BasicBlock header, HashSet<BasicBlock> loopBody, BlockEnv preEnv, string preGamma, Location headerLoc)
    {
        // 2. Havoc loop-modified variables
        var modifiedVars = CollectModifiedSymbols(loopBody);
        var loopEnv = preEnv.Clone();
        var nonNullLoopVars = new List<ISymbol>();
        _nonNullLoopVars[header] = nonNullLoopVars;
        var ruleChecked = new List<ISymbol>();
        var partsChecked = new List<(ISymbol Symbol, ITypeSymbol HeadType)>();
        _loopCarriedParts[header] = partsChecked;
        foreach (var sym in modifiedVars)
        {
            var type = GetSymbolType(sym);
            var headType = LoopHeadType(sym, type, preEnv, partsChecked);
            var smtVar = BindSsaValue("loop_" + SmtTypeSystem.SymbolPart(sym.Name), new SmtTypedTerm(_types.GetDefaultTerm(type), headType), isFreshFreeSymbol: true);
            loopEnv.Vars[sym] = smtVar;
            // A value carried round the loop is assumed to keep its type's rules at the head, so it is checked on entry
            // and after every pass (#145); a local declared in the body is assigned before it is read, so nothing is
            // assumed of it.
            var carried = sym is IParameterSymbol || preEnv.Vars.ContainsKey(sym);
            if (carried && HasValidityRule(type)) ruleChecked.Add(sym);
            AssumeCollectionStaysNonNull(header, sym, smtVar, preEnv, headerLoc);
            AssumeLoopHeadValue(smtVar, carried, headerLoc);
            if (preEnv.Vars.TryGetValue(sym, out var preValue) &&
                (IsAnnotatedNonNullReference(type) || HoldsNewObjectOnEntry(sym, preValue)))
            {
                nonNullLoopVars.Add(sym);
                CheckStaysNonNull(sym, preValue, preGamma, headerLoc, "LoopInvariantEntry", "on entry");
                AssumeNotNull(smtVar, headerLoc);
            }
        }
        _loopCarriedRuleVars[header] = ruleChecked;
        foreach (var sym in ruleChecked)
        {
            if (preEnv.Vars.TryGetValue(sym, out var entryValue))
            {
                EmitLoopCarriedValidity(sym, entryValue, preGamma, headerLoc, "on entry");
            }
        }

        // A constructor that stores a field of the object it builds inside the loop: the object is havocked too (#116).
        if (BuildsThis && loopBody.Any(b => LoopBlockOperations(b).Any(op => op.DescendantsAndSelf().Any(WritesThis))))
        {
            loopEnv.ThisOverride = FreshConstructedThis();
        }

        return loopEnv;
    }

    /// <summary>The loop invariants as terms over the state at the loop head, which the body may assume.</summary>
    private List<string> AssumeLoopInvariants(List<(IOperation Condition, Location Location, string DisplayText, string? Because)> loopInvs, HashSet<BasicBlock> loopBody, BlockEnv preEnv, BlockEnv loopEnv, string preGamma)
    {
        var invAssumptions = new List<string>();
        invAssumptions.AddRange(HavocEnumeratorCaptures(loopBody, preEnv, loopEnv));
        foreach (var (condOp, loc, display, _) in loopInvs)
        {
            try
            {
                var invTerm = LowerExpression(condOp, preGamma, loopEnv, emitObligations: false);
                invAssumptions.Add(invTerm.Term);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }

        return invAssumptions;
    }

    /// <summary>Each measure at the loop head, and the fact that it is not negative on a pass that enters the body.</summary>
    private (List<(IOperation MeasureOp, Location Loc, string Display, string? Because, SmtTypedTerm Term)> DecBeforeTerms, List<string> BodyEntryAssumptions) LowerLoopMeasures(List<(IOperation Measure, Location Location, string DisplayText, string? Because)> decreasesExprs, string preGamma, BlockEnv loopEnv)
    {
        var decBeforeTerms = new List<(IOperation MeasureOp, Location Loc, string Display, string? Because, SmtTypedTerm Term)>();
        var bodyEntryAssumptions = new List<string>();
        foreach (var (decOp, loc, display, because) in decreasesExprs)
        {
            try
            {
                var decTerm = LowerExpression(decOp, preGamma, loopEnv, emitObligations: false);
                var zero = _translator.FormatIntLiteral(0, _types.GetSort(decTerm.Type) == "(_ BitVec 64)" ? 64 : 32);
                var geOp = ContractExpressionTranslator.IsBitVecSort(_types.GetSort(decTerm.Type)) ? "bvsge" : ">=";
                // The measure is evaluated inside the body, so it is non-negative only on the iterations that enter it
                // (an iteration that exits the loop may leave it negative): assumed on the edges into the body below.
                bodyEntryAssumptions.Add($"({geOp} {decTerm.Term} {zero})");
                decBeforeTerms.Add((decOp, loc, display, because, decTerm));
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }

        return (decBeforeTerms, bodyEntryAssumptions);
    }

    /// <summary>The loop condition, as the condition of each of the header's two edges.</summary>
    private (string? CondBranchCond, string? FallBranchCond) LowerLoopHeaderBranch(BasicBlock header, string loopGamma, BlockEnv headerWorkEnv)
    {
        string? condBranchCond = null;
        string? fallBranchCond = null;

        if (header.BranchValue is { } bv && header.ConditionalSuccessor is not null && !IsAnnotationFragment(bv))
        {
            var condVal = LowerExpression(bv, loopGamma, headerWorkEnv);
            if (header.ConditionKind == ControlFlowConditionKind.WhenTrue)
            {
                condBranchCond = condVal.Term;
                fallBranchCond = $"(not {condVal.Term})";
            }
            else if (header.ConditionKind == ControlFlowConditionKind.WhenFalse)
            {
                condBranchCond = $"(not {condVal.Term})";
                fallBranchCond = condVal.Term;
            }
        }

        return (condBranchCond, fallBranchCond);
    }

    /// <summary>One block of the loop body: its operations, then each of its edges.</summary>
    private void LowerLoopBodyBlock(BasicBlock b, List<IncomingEdge> bEdges, LoopFrame frame)
    {
        var (bGamma, bEnv) = MergeIncomingEdges(bEdges);

        foreach (var op in b.Operations)
        {
            LowerOperation(op, bGamma, bEnv);
        }

        if (b.ConditionalSuccessor?.Destination is { } bCondDest)
        {
            DispatchLoopBodyBranch(b, bCondDest, bGamma, bEnv, frame);
        }
        else if (b.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return)
        {
            HandleReturnBranch(b, bGamma, bEnv);
        }
        else if (EmitImplicitSwitchThrowObligation(b, bGamma))
        {
        }
        else if (b.FallThroughSuccessor?.Destination is { } bFallOnly && b.FallThroughSuccessor.Semantics == ControlFlowBranchSemantics.Regular)
        {
            DispatchLoopBodyEdge(b, bFallOnly, bGamma, ThroughFinally(b.FallThroughSuccessor, bGamma, bEnv), frame);
        }
    }

    /// <summary>The two edges of a block that ends in a condition.</summary>
    private void DispatchLoopBodyBranch(BasicBlock b, BasicBlock bCondDest, string bGamma, BlockEnv bEnv, LoopFrame frame)
    {
        var bvTerm = b.BranchValue is { } branch && !IsAnnotationFragment(branch)
            ? LowerExpression(branch, bGamma, bEnv) : null;
        string cTerm = "true", fTerm = "true";
        if (bvTerm is not null)
        {
            if (b.ConditionKind == ControlFlowConditionKind.WhenTrue)
            {
                cTerm = bvTerm.Term;
                fTerm = $"(not {bvTerm.Term})";
            }
            else if (b.ConditionKind == ControlFlowConditionKind.WhenFalse)
            {
                cTerm = $"(not {bvTerm.Term})";
                fTerm = bvTerm.Term;
            }
        }

        var bCondGamma = CombineAnd(bGamma, cTerm);
        DispatchLoopBodyEdge(b, bCondDest, bCondGamma, ThroughFinally(b.ConditionalSuccessor, bCondGamma, bEnv), frame);
        if (b.FallThroughSuccessor?.Destination is { } bFallDest)
        {
            var bFallGamma = CombineAnd(bGamma, fTerm);
            DispatchLoopBodyEdge(b, bFallDest, bFallGamma, ThroughFinally(b.FallThroughSuccessor, bFallGamma, bEnv), frame);
        }
    }

    private string AssumeMeasuresIfEntering(string gamma, BasicBlock dst, BasicBlock header, HashSet<BasicBlock> loopBody, List<string> assumptions)
    {
        if (ReferenceEquals(dst, header) || !loopBody.Contains(dst)) return gamma;
        foreach (var a in assumptions) gamma = CombineAnd(gamma, a);
        return gamma;
    }

    /// <summary>
    /// The term that says the next iteration enters the loop body, read in the environment at a back edge; null when the
    /// header is not a plain condition (then the measure check falls back to requiring the measure to be valid unconditionally).
    /// </summary>
    private string? NextIterationEntersBody(BasicBlock header, HashSet<BasicBlock> loopBody, string gamma, BlockEnv env)
    {
        if (header.Operations.Any(o => !IsAnnotationFragment(o))) return null;
        if (header.BranchValue is not { } bv || IsAnnotationFragment(bv) || header.ConditionalSuccessor is null) return null;
        var kind = header.ConditionKind;
        if (kind != ControlFlowConditionKind.WhenTrue && kind != ControlFlowConditionKind.WhenFalse) return null;
        var condDest = header.ConditionalSuccessor.Destination;
        var fallDest = header.FallThroughSuccessor?.Destination;
        var condEnters = condDest is not null && !ReferenceEquals(condDest, header) && loopBody.Contains(condDest);
        var fallEnters = fallDest is not null && !ReferenceEquals(fallDest, header) && loopBody.Contains(fallDest);
        if (condEnters == fallEnters) return null;
        try
        {
            var c = LowerExpression(bv, gamma, env.Clone(), emitObligations: false).Term;
            var whenTrue = kind == ControlFlowConditionKind.WhenTrue;
            return condEnters == whenTrue ? c : $"(not {c})";
        }
        catch (ContractLoweringException)
        {
            return null;
        }
    }

    /// <summary>A primary-constructor parameter read from a member of its type is the stored field of the receiver.</summary>
    /// <summary>
    /// A parameter the current scope has no value for. Only a parameter of the method being checked has one of its own,
    /// its entry constant <c>p_&lt;name&gt;</c>: any other (a parameter of an inlined body, an extension block's receiver
    /// parameter, a lambda's) would become that constant by its name alone and stand for the caller's parameter of that
    /// name, so it is refused (#251 review).
    /// </summary>
    private SmtTypedTerm EntryParameter(IParameterSymbol parameter)
    {
        if (_method is not null &&
            SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol?.OriginalDefinition, _method.OriginalDefinition))
        {
            return new SmtTypedTerm("p_" + SmtTypeSystem.SymbolPart(parameter.Name), parameter.Type);
        }

        throw new ContractLoweringException(parameter.ContainingSymbol is INamedTypeSymbol
            ? $"The receiver parameter '{parameter.Name}' of an extension block is not modelled, so its members' code cannot be followed: write a static method that takes '{parameter.Name}' as a parameter."
            : $"The parameter '{parameter.Name}' of '{parameter.ContainingSymbol?.Name}' has no value where it is read here, so its code cannot be followed.");
    }

    private SmtTypedTerm? TryReadCapturedPrimaryParameter(IParameterSymbol parameter, BlockEnv env)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol ctor || !InitializerProjection.IsPrimaryNonRecordConstructor(ctor))
            return null;
        var self = env.ThisOverride ?? _entryThis;
        if (self is null || !_types.TryGetComposite(self.Type, out var comp) || comp is null)
            return null;
        // The slot of this parameter on the object's own type (#249), not a slot named like it.
        var field = comp.SlotOf(parameter);
        return field is null || !field.Name.StartsWith(InitializerProjection.CapturedFieldPrefix, StringComparison.Ordinal)
            ? null
            : new SmtTypedTerm($"({field.AccessorName} {self.Term})", field.Type);
    }

    /// <summary>Per loop header, the non-nullable class or record locals the loop assigns (see the havoc step).</summary>
    private readonly Dictionary<BasicBlock, List<ISymbol>> _nonNullLoopVars = new();

    /// <summary>A local declared with <c>var</c>: C# gives it a nullable type whatever it holds.</summary>
    /// <summary>A <see langword="var"/> local of a class or record type that holds a value known not to be null when the loop begins.</summary>
    private bool HoldsNewObjectOnEntry(ISymbol sym, SmtTypedTerm onEntry) =>
        _knownNonNullTerms.Contains(onEntry.Term) && IsVarDeclaredLocal(sym) && _types.TryGetNullTerm(onEntry.Type, out _);

    private static bool IsVarDeclaredLocal(ISymbol sym) =>
        sym is ILocalSymbol local && local.DeclaringSyntaxReferences.Any(r =>
            r.GetSyntax() is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: true } });

    private void CheckStaysNonNull(ISymbol sym, SmtTypedTerm value, string gamma, Location loc, string kind, string when)
    {
        if (_knownNonNullTerms.Contains(value.Term) || !_types.TryGetNullTerm(value.Type, out var nullTerm)) return;
        AddObligation(kind, $"'{sym.Name}' is not null {when}", loc, gamma, $"(not (= {value.Term} {nullTerm}))",
            $"'{sym.Name}' has a non-nullable type, so the loop assumes it is not null on every iteration.");
    }

    /// <summary>What every edge inside one loop needs: the loop, where its edges are collected, and what is checked on a back edge.</summary>
    private sealed record LoopFrame(
        BasicBlock Header,
        HashSet<BasicBlock> LoopBody,
        Dictionary<BasicBlock, List<IncomingEdge>> BodyIncoming,
        EdgeSink Exit,
        List<(IOperation Condition, Location Location, string DisplayText, string? Because)> LoopInvs,
        List<(IOperation MeasureOp, Location Loc, string Display, string? Because, SmtTypedTerm Term)> DecBeforeTerms);

    private void DispatchLoopBodyEdge(BasicBlock src, BasicBlock dst, string edgeGamma, BlockEnv env, LoopFrame frame)
    {
        var header = frame.Header;
        var loopBody = frame.LoopBody;
        var bodyIncoming = frame.BodyIncoming;
        var outerExit = frame.Exit;
        if (ReferenceEquals(dst, header))
        {
            CheckLoopBackEdge(env, edgeGamma, frame);
        }
        else if (loopBody.Contains(dst))
        {
            bodyIncoming[dst].Add(new IncomingEdge(src, edgeGamma, env.Clone()));
        }
        else
        {
            // An edge to the method's end goes out too: through the enclosing loops to the outermost one, which checks
            // a void method's or constructor's postconditions there.
            outerExit(src, dst, edgeGamma, env);
        }
    }

    /// <summary>An edge back to the loop head: what the loop assumed at its head is checked after this pass.</summary>
    private void CheckLoopBackEdge(BlockEnv env, string edgeGamma, LoopFrame frame)
    {
        var header = frame.Header;
        CheckLoopCarriedValues(header, env, edgeGamma);
        CheckLoopInvariantsPreserved(frame.LoopInvs, env, edgeGamma);
        CheckLoopMeasuresDecrease(frame, env, edgeGamma);
    }

    /// <summary>The values carried round the loop are still not null and still keep their types' rules.</summary>
    private void CheckLoopCarriedValues(BasicBlock header, BlockEnv env, string edgeGamma)
    {
        if (_nonNullLoopVars.TryGetValue(header, out var nonNullVars))
        {
            foreach (var sym in nonNullVars)
            {
                if (env.Vars.TryGetValue(sym, out var next))
                    CheckStaysNonNull(sym, next, edgeGamma, header.BranchValue?.Syntax.GetLocation() ?? Location.None, "LoopInvariantStep", "preservation");
            }
        }

        CheckCollectionStaysNonNull(header, env, edgeGamma, header.BranchValue?.Syntax.GetLocation() ?? Location.None);
        CheckLoopCarriedParts(header, env, edgeGamma);

        if (_loopCarriedRuleVars.TryGetValue(header, out var carriedVars))
        {
            foreach (var sym in carriedVars)
            {
                if (env.Vars.TryGetValue(sym, out var carriedValue))
                {
                    EmitLoopCarriedValidity(sym, carriedValue, edgeGamma,
                        header.BranchValue?.Syntax.GetLocation() ?? _method.Locations.FirstOrDefault() ?? Location.None, "after a pass");
                }
            }
        }
    }

    /// <summary>Each loop invariant holds again after a pass.</summary>
    private void CheckLoopInvariantsPreserved(List<(IOperation Condition, Location Location, string DisplayText, string? Because)> loopInvs, BlockEnv env, string edgeGamma)
    {
        foreach (var (condOp, loc, display, because) in loopInvs)
        {
            try
            {
                var invTerm = LowerSpecGoal(condOp, edgeGamma, env);
                AddObligation("LoopInvariantStep", $"{display} preservation", loc, edgeGamma, invTerm.Term, because);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }
    }

    /// <summary>Each Spec.Decreases measure is lower after a pass that enters the body again, and not negative.</summary>
    private void CheckLoopMeasuresDecrease(LoopFrame frame, BlockEnv env, string edgeGamma)
    {
        var header = frame.Header;
        var loopBody = frame.LoopBody;
        var decBeforeTerms = frame.DecBeforeTerms;
        foreach (var (decOp, loc, display, because, beforeTerm) in decBeforeTerms)
        {
            try
            {
                // The measure is evaluated (and its arithmetic must not overflow) only on an iteration that enters the body.
                var enters = NextIterationEntersBody(header, loopBody, edgeGamma, env);
                var afterTerm = LowerSpecGoal(decOp, enters is null ? edgeGamma : CombineAnd(edgeGamma, enters), env);
                var zero = _translator.FormatIntLiteral(0, _types.GetSort(afterTerm.Type) == "(_ BitVec 64)" ? 64 : 32);
                var isBv = ContractExpressionTranslator.IsBitVecSort(_types.GetSort(afterTerm.Type));
                var geOp = isBv ? "bvsge" : ">=";
                var ltOp = isBv ? "bvslt" : "<";
                // The measure is evaluated only on an iteration that enters the body, so the check is conditional on that.
                var stepOk = $"(and ({geOp} {afterTerm.Term} {zero}) ({ltOp} {afterTerm.Term} {beforeTerm.Term}))";
                AddObligation("LoopDecreasesStep", $"{display} decreases", loc, edgeGamma,
                    enters is null ? stepOk : $"(=> {enters} {stepOk})", because);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((display, loc, ex.Message));
            }
        }
    }

    private void LowerBasicBlock(
        BasicBlock block,
        string gamma,
        BlockEnv env,
        Dictionary<BasicBlock, List<IncomingEdge>> incoming)
    {
        foreach (var op in block.Operations)
        {
            LowerOperation(op, gamma, env);
        }

        if (block.ConditionalSuccessor?.Destination is { } condDest)
        {
            string condTerm = "true", fallTerm = "true";
            if (block.BranchValue is { } bv && !IsAnnotationFragment(bv))
            {
                var c = LowerExpression(bv, gamma, env);
                if (block.ConditionKind == ControlFlowConditionKind.WhenTrue)
                {
                    condTerm = c.Term;
                    fallTerm = $"(not {c.Term})";
                }
                else if (block.ConditionKind == ControlFlowConditionKind.WhenFalse)
                {
                    condTerm = $"(not {c.Term})";
                    fallTerm = c.Term;
                }
            }

            var condGamma = CombineAnd(gamma, condTerm);
            var condEnv = ThroughFinally(block.ConditionalSuccessor, condGamma, env);
            if (condDest.Kind != BasicBlockKind.Exit)
            {
                incoming[condDest].Add(new IncomingEdge(block, condGamma, condEnv.Clone()));
            }
            else
            {
                VerifyVoidExit(condGamma, condEnv);
            }

            var fallGamma = CombineAnd(gamma, fallTerm);
            if (block.FallThroughSuccessor?.Destination is { Kind: not BasicBlockKind.Exit } fallDest &&
                block.FallThroughSuccessor.Semantics == ControlFlowBranchSemantics.Regular)
            {
                incoming[fallDest].Add(new IncomingEdge(block, fallGamma, ThroughFinally(block.FallThroughSuccessor, fallGamma, env).Clone()));
            }
            else if (block.FallThroughSuccessor is { Destination.Kind: BasicBlockKind.Exit, Semantics: ControlFlowBranchSemantics.Regular or ControlFlowBranchSemantics.Return })
            {
                VerifyVoidExit(fallGamma, ThroughFinally(block.FallThroughSuccessor, fallGamma, env));
            }
            return;
        }

        if (block.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return)
        {
            HandleReturnBranch(block, gamma, env);
            return;
        }

        if (EmitImplicitSwitchThrowObligation(block, gamma))
        {
            return;
        }

        if (block.FallThroughSuccessor?.Destination is { Kind: not BasicBlockKind.Exit } next &&
            block.FallThroughSuccessor.Semantics == ControlFlowBranchSemantics.Regular)
        {
            incoming[next].Add(new IncomingEdge(block, gamma, ThroughFinally(block.FallThroughSuccessor, gamma, env).Clone()));
        }
        else if (block.FallThroughSuccessor is { Destination.Kind: BasicBlockKind.Exit, Semantics: ControlFlowBranchSemantics.Regular })
        {
            VerifyVoidExit(gamma, ThroughFinally(block.FallThroughSuccessor, gamma, env));
        }
    }

    private void HandleReturnBranch(BasicBlock block, string gamma, BlockEnv env)
    {
        if (block.BranchValue is null)
        {
            VerifyVoidExit(gamma, ThroughFinally(block.FallThroughSuccessor, gamma, env));
            return;
        }

        // The value is evaluated before the finally blocks the return runs (a using's Dispose), the postconditions after.
        var retTerm = LowerExpression(block.BranchValue, gamma, env);
        env = ThroughFinally(block.FallThroughSuccessor, gamma, env);
        var retLoc = block.BranchValue.Syntax.GetLocation();
        if (_queryAssertOp is not null)
        {
            RecordQueryObligation(retTerm, gamma, retLoc, env);
            return;
        }
        VerifyReturnSpecsAndInvariants(retTerm, gamma, retLoc, env);
    }

    private BlockEnv BuildQueryEnv(BlockEnv baseEnv, SmtTypedTerm? resultTerm)
    {
        var queryEnv = baseEnv.Clone();
        foreach (var kv in _entryParamVars)
        {
            queryEnv.Vars[kv.Key] = kv.Value;
        }
        if (_entryThis is not null)
        {
            queryEnv.ThisOverride = _entryThis;
            if (_queryThisParam is not null)
            {
                queryEnv.Vars[_queryThisParam] = _entryThis;
            }
        }
        if (_queryProbeParams is not null)
        {
            var resultName = _queryResultParam?.Name;
            foreach (var probeParam in _queryProbeParams)
            {
                if (resultName is not null && probeParam.Name == resultName)
                {
                    if (resultTerm is not null)
                    {
                        queryEnv.Vars[probeParam] = resultTerm;
                    }
                    continue;
                }

                if (_entryThis is not null && probeParam.Name == "__ver_this")
                {
                    queryEnv.Vars[probeParam] = _entryThis;
                    continue;
                }

                var matchingMethodParam = _method.Parameters.FirstOrDefault(p => p.Name == probeParam.Name);
                if (matchingMethodParam is not null && _entryParamVars.TryGetValue(matchingMethodParam, out var pTerm))
                {
                    queryEnv.Vars[probeParam] = pTerm;
                }
            }
        }
        if (resultTerm is not null)
        {
            if (_queryResultParam is not null)
            {
                queryEnv.Vars[_queryResultParam] = resultTerm;
            }
            queryEnv.SpecResult = resultTerm;
        }
        return queryEnv;
    }

    private void RecordQueryObligation(SmtTypedTerm retTerm, string gamma, Location retLoc, BlockEnv postEnv)
    {
        try
        {
            var boundRet = BindSsaValue("query_result", retTerm);
            var queryEnv = BuildQueryEnv(postEnv, boundRet);

            NamedPremise? resultAssumption = null;
            if (_queryAssumeOp is not null && _queryAssumeUsesResult)
            {
                var assumeTerm = LowerExpression(_queryAssumeOp, gamma, queryEnv, emitObligations: false);
                // No lowerer name starts with "assume_", so this label cannot clash with a parameter or local.
                var assumeId = $"assume_result_{++_premiseCounter}";
                var (filePath, line) = ExtractFileAndLine(retLoc);
                resultAssumption = new NamedPremise(
                    assumeId,
                    "QueryAssumption",
                    _queryAssumeDisplay ?? "assumption",
                    null,
                    filePath,
                    line,
                    assumeTerm.Term);
            }

            var goalGamma = resultAssumption is null ? gamma : CombineAnd(gamma, resultAssumption.SmtFormula);
            var goal = LowerExpression(_queryAssertOp!, goalGamma, queryEnv, emitObligations: false);
            var queryClauses = ExtractGoalClauses(_queryAssertOp!, goalGamma, queryEnv);
            var tracked = _trackedParams.ToList();
            tracked.Add(("result", boundRet.Term));
            var conjuncts = FlattenConjuncts(gamma);
            var preamble = string.Join("\n", _types.Declarations.Concat(_decls).Concat(_defines).Concat(_assertions));
            var methodDisplay = $"{_method.ContainingType?.Name}.{_method.Name}";

            _queryObligations.Add(new QueryObligation(
                methodDisplay,
                _queryAssertDisplay ?? _queryAssertOp!.Syntax.ToString(),
                retLoc,
                gamma,
                conjuncts,
                resultAssumption,
                goal.Term,
                boundRet.Term,
                preamble,
                tracked,
                _premises.ToList(),
                queryClauses));
        }
        catch (ContractLoweringException ex)
        {
            _errors.Add((_queryAssertDisplay ?? "query", retLoc, ex.Message));
        }
    }

    /// <summary>Whether the graph being lowered is the body of a void method or constructor, whose end checks its postconditions.</summary>
    private bool _checkVoidExit;

    /// <summary>
    /// A path that reaches the end of a void method or of a constructor: its postconditions must hold there, as at a
    /// method's <c>return</c>. A constructor's are about the object it built, which is <c>this</c> at that point, and
    /// also its "result" (<c>Spec.Ensures&lt;T&gt;</c> with <c>T</c> its type, or <c>Spec.Result&lt;T&gt;()</c>) (#116).
    /// </summary>
    private void VerifyVoidExit(string gamma, BlockEnv env)
    {
        if (_checkVoidExit && _queryAssertOp is null) VerifyNonNullExit(retTerm: null, gamma, VoidExitLocation(), env);
        if (!_checkVoidExit || _queryAssertOp is not null || _currentSpecs.Ensures.Count == 0) return;

        var loc = VoidExitLocation();
        if (BuildsThis)
        {
            var built = env.ThisOverride ?? _entryThis;
            if (built is null) return;
            VerifyEnsures(built, gamma, loc, env, built);
        }
        else
        {
            VerifyEnsures(null, gamma, loc, env, _entryThis);
        }
    }

    /// <summary>The closing brace of the body (or its expression), where a void method or constructor ends.</summary>
    private Location VoidExitLocation()
    {
        var decl = _method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        return decl switch
        {
            BaseMethodDeclarationSyntax { Body: { } body } => body.CloseBraceToken.GetLocation(),
            BaseMethodDeclarationSyntax { ExpressionBody: { } arrow } => arrow.Expression.GetLocation(),
            _ => _method.Locations.FirstOrDefault() ?? Location.None
        };
    }

    /// <summary>
    /// Emits a goal for each of the method's postconditions where it returns <paramref name="retTerm"/> (null for a
    /// void method): the parameters are their values on entry, and <c>this</c> is <paramref name="self"/>.
    /// </summary>
    private void VerifyEnsures(SmtTypedTerm? retTerm, string gamma, Location retLoc, BlockEnv postEnv, SmtTypedTerm? self)
    {
        foreach (var ens in _currentSpecs.Ensures)
        {
            try
            {
                var ensEnv = postEnv.Clone();
                // A postcondition is read of the finished object, and does not run.
                ensEnv.BuildsThis = false;
                foreach (var kv in _entryParamVars)
                {
                    ensEnv.Vars[kv.Key] = kv.Value;
                }
                if (self is not null)
                {
                    ensEnv.ThisOverride = self;
                }
                if (ens.LambdaParam is not null && retTerm is not null)
                {
                    ensEnv.Vars[ens.LambdaParam] = retTerm;
                }
                ensEnv.SpecResult = retTerm;

                var effectiveGamma = gamma;
                if (ens.GuardCondition is not null)
                {
                    var guardTerm = LowerSpecGoal(ens.GuardCondition, gamma, ensEnv);
                    effectiveGamma = CombineAnd(gamma, guardTerm.Term);
                }

                var goal = LowerSpecGoal(ens.BodyExpr, effectiveGamma, ensEnv);
                var clauses = ExtractGoalClauses(ens.BodyExpr, effectiveGamma, ensEnv);
                AddObligation(
                    "Postcondition",
                    ens.DisplayText,
                    retLoc,
                    effectiveGamma,
                    goal.Term,
                    ens.Because,
                    contractLocation: ens.Location,
                    contractLocationLabel: "The postcondition that failed is declared here:",
                    resultSmtTerm: retTerm?.Term,
                    goalClauses: clauses);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((ens.DisplayText, ens.Location, ex.Message));
            }
        }
    }

    private void VerifyReturnSpecsAndInvariants(SmtTypedTerm retTerm, string gamma, Location retLoc, BlockEnv postEnv)
    {
        VerifyEnsures(retTerm, gamma, retLoc, postEnv, _entryThis);
        VerifyNonNullExit(retTerm, gamma, retLoc, postEnv);

        if (VerifiableSymbolHelpers.IsNonDefaultReturn(_method, _nonDefaultImmutableArrays) &&
            _types.TryGetSequenceInfo(retTerm.Type, out _, out var retSeqId, out _, out var retIsImmArr) &&
            retIsImmArr)
        {
            AddObligation(
                "Postcondition",
                $"[NonDefault] return of '{_method.Name}'",
                retLoc,
                gamma,
                $"(not (seq_is_default_{retSeqId} {retTerm.Term}))",
                "Return value must be an initialized ImmutableArray (not default).",
                resultSmtTerm: retTerm.Term);
        }

        EmitReturnInvariantObligations(retTerm, gamma, retLoc);
    }

    /// <summary>
    /// A goal that what the method gives back is not null where its type says so: the returned value when the return
    /// type is a non-nullable reference type, and each <see langword="out"/> or <see langword="ref"/> parameter of one (#250). Every caller
    /// assumes it (<see cref="EmitTypeAssumptions"/>), so nothing must rely on it unproved: a `null!`, a nullable
    /// local returned with only a warning, or <see langword="default"/> would otherwise reach a caller that is proved not to throw.
    /// </summary>
    private void VerifyNonNullExit(SmtTypedTerm? retTerm, string gamma, Location loc, BlockEnv env)
    {
        if (_method.IsAsync || _method.ReturnsByRef || _method.ReturnsByRefReadonly || BuildsThis)
        {
            return;
        }

        if (retTerm is not null)
        {
            VerifyNonNullReturn(retTerm, gamma, loc);
        }

        foreach (var parameter in _method.Parameters.Where(p => p.RefKind is RefKind.Out or RefKind.Ref))
        {
            VerifyNonNullParameter(parameter, gamma, loc, env);
        }
    }

    /// <summary>The goal of <see cref="VerifyNonNullExit"/> for the returned value <paramref name="retTerm"/>.</summary>
    private void VerifyNonNullReturn(SmtTypedTerm retTerm, string gamma, Location loc)
    {
        CheckNestedNonNullReturn(retTerm, gamma, loc);
        if (NonNullGoal(retTerm, _method.ReturnType, () => MayGiveNull(loc)) is not { } goal)
        {
            return;
        }

        AddObligation(
            "Postcondition",
            $"non-null return of '{_method.Name}'",
            loc,
            gamma,
            goal,
            $"The return type '{_method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not nullable, and every caller relies on that. Return a value that is not null on every path, or make the return type nullable.",
            resultSmtTerm: retTerm.Term);
    }

    /// <summary>The goals of <see cref="VerifyNonNullExit"/> for the <see langword="out"/> or <see langword="ref"/> parameter <paramref name="parameter"/>.</summary>
    private void VerifyNonNullParameter(IParameterSymbol parameter, string gamma, Location loc, BlockEnv env)
    {
        var name = $"non-null {(parameter.RefKind == RefKind.Out ? "out" : "ref")} parameter '{parameter.Name}' of '{_method.Name}'";
        var message = $"The type of '{parameter.Name}' is not nullable, and every caller relies on that. Set it to a value that is not null on every path, or make its type nullable.";
        if (env.Vars.TryGetValue(parameter, out var value) && NonNullGoal(value, parameter.Type, MethodMayGiveNull) is { } goal)
        {
            AddObligation("Postcondition", name, loc, gamma, goal, message);
        }
    }

    /// <summary>
    /// Whether the returned expression (or argument, or stored value: #268) at <paramref name="loc"/> can be null although
    /// its type says it is not: C#'s null-state analysis says it may be null (a warning only), or a value that analysis
    /// was told is not null can be its value (#250, <see cref="CarriesNull"/>).
    /// </summary>
    private bool MayGiveNull(Location loc, SemanticModel? model = null)
    {
        // Code of another compilation (a member of another assembly lowered from its source) is read with that
        // compilation's model, when the operation came with one; without a model nothing can be ruled out.
        if (loc.SourceTree is not { } tree ||
            !(_compilation.ContainsSyntaxTree(tree) || model is not null && model.SyntaxTree == tree))
        {
            return true;
        }

        var node = tree.GetRoot().FindNode(loc.SourceSpan, getInnermostNodeForTie: true);
        // The operation of `x!` is that of `x`: the `!` around it is what silenced the analysis.
        while (node.Parent is { } around && (around.IsKind(SyntaxKind.SuppressNullableWarningExpression) || around is ParenthesizedExpressionSyntax))
        {
            node = around;
        }

        node = node switch
        {
            ReturnStatementSyntax { Expression: { } returned } => returned,
            ArrowExpressionClauseSyntax arrow => arrow.Expression,
            ArgumentSyntax argument => argument.Expression,
            _ => node,
        };
        model = model is not null && model.SyntaxTree == tree ? model : SemanticModelOf(tree);
        if (CarriesNull(node, model))
        {
            return true;
        }

        return node is ExpressionSyntax expression && (AnalysisSaysMayBeNull(expression, model) || IsOblivious(expression, model));
    }

    /// <summary>Whether the method's code holds anything that can give null where a type says it cannot (<see cref="MayGiveNull"/>), for its <see langword="out"/> and <see langword="ref"/> parameters.</summary>
    private bool MethodMayGiveNull() =>
        _method.DeclaringSyntaxReferences.Any(r => r.GetSyntax().DescendantNodes().Any(IsNullSource) ||
            r.GetSyntax().DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a =>
                _compilation.ContainsSyntaxTree(a.SyntaxTree) &&
                _compilation.GetSemanticModel(a.SyntaxTree).GetTypeInfo(a.Right).Nullability.FlowState == NullableFlowState.MaybeNull));

    /// <summary>A <c>!</c>, or a <see langword="null"/> or <see langword="default"/> that is a value (not one that a test compares with: <c>x is null</c>, <c>x == null</c>).</summary>
    private static bool IsNullSource(SyntaxNode node) =>
        node.IsKind(SyntaxKind.SuppressNullableWarningExpression) ||
        node.Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression or SyntaxKind.DefaultExpression &&
        node.Parent?.Kind() is not (SyntaxKind.ConstantPattern or SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression);

    private void EmitReturnInvariantObligations(SmtTypedTerm retTerm, string gamma, Location retLoc)
    {
        if (retTerm.Type is INamedTypeSymbol named &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
            _types.TryGetComposite(named, out var resComp))
        {
            var isSuccessField = resComp!.Fields.First(f => f.Name == "IsSuccess");
            var valField = resComp.Fields.First(f => f.Name == "Value");
            var successCond = $"({isSuccessField.AccessorName} {retTerm.Term})";
            var valTerm = new SmtTypedTerm($"({valField.AccessorName} {retTerm.Term})", valField.Type);
            var effectiveGamma = CombineAnd(gamma, successCond);
            if (_nonDefaultImmutableArrays &&
                _types.TryGetSequenceInfo(valTerm.Type, out _, out var resSeqId, out _, out var resIsImmArr) &&
                resIsImmArr)
            {
                AddObligation(
                    "TypeInvariant",
                    $"[NonDefault] Result payload of '{_method.Name}'",
                    retLoc,
                    effectiveGamma,
                    $"(not (seq_is_default_{resSeqId} {valTerm.Term}))",
                    "Success payload ImmutableArray must be initialized (not default).");
            }
            EmitValueInvariantObligations(valTerm, effectiveGamma, retLoc);
            return;
        }

        EmitValueInvariantObligations(retTerm, gamma, retLoc);
    }

    private int _typeWalkDepth;

    private void EmitValueInvariantObligations(SmtTypedTerm value, string gamma, Location loc)
    {
        // Cycle guard: a type reaching itself through its fields is unfolded to a bounded depth only. A part left that has
        // rules is refused: its readers assume them (#320).
        if (_typeWalkDepth >= MaxAssumptionDepth)
        {
            if (HasValidityRule(value.Type) || SmtTypeSystem.HasAnyNonDefaultImmutableArray(value.Type, _nonDefaultImmutableArrays))
            {
                RefuseUncheckedPart($"that a '{value.Type.Name}' inside the value keeps the rules of its type", loc,
                    $"it is nested more than {MaxAssumptionDepth.ToString(CultureInfo.InvariantCulture)} levels deep inside the value (a type that holds a value of itself has no last level), and parts that deep are not checked",
                    "Fix: Nest the value less deeply, or build it in a method of its own whose result is checked where it is made.");
            }

            return;
        }

        _typeWalkDepth++;
        try
        {
            EmitValueInvariantObligationsCore(value, gamma, loc);
        }
        finally
        {
            _typeWalkDepth--;
        }
    }

    private void EmitValueInvariantObligationsCore(SmtTypedTerm value, string gamma, Location loc)
    {
        if (TryEmitCompoundValidity(value, gamma, loc)) return;

        if (SmtTypeSystem.TryGetIsValidMethod(value.Type, out var isValidMethod) &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, isValidMethod!, out var paramSym, out var isValidBody))
        {
            try
            {
                SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _, out var typeDescription);
                var unwrapped = _translator.UnwrapRefinedIfApplicable(value);
                var valEnv = new BlockEnv();
                if (paramSym is not null) valEnv.Vars[paramSym] = unwrapped;
                var goal = LowerExpression(isValidBody!, gamma, valEnv, emitObligations: false);
                var clauses = ExtractGoalClauses(isValidBody!, gamma, valEnv);
                AddValidityObligation(
                    "TypeInvariant",
                    $"{value.Type.Name}.IsValid",
                    loc,
                    gamma,
                    goal.Term,
                    typeDescription,
                    contractLocation: isValidMethod!.Locations.FirstOrDefault(l => l.IsInSource),
                    contractLocationLabel: $"The `{value.Type.Name}.IsValid` predicate is declared here:",
                    resultSmtTerm: unwrapped.Term,
                    goalClauses: clauses);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{value.Type.Name}.IsValid", loc, ex.Message));
            }
            return;
        }

        foreach (var invMember in SmtTypeSystem.GetInvariantMembers(value.Type))
        {
            if (!SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, invMember, out _, out var invBody))
            {
                // An [Invariant] of another assembly that is not in its contract metadata (#104): constructing the type
                // here is refused (VER006), so values here come from that assembly and keep it; it is just not used.
                if (CrossAssemblyContractCache.IsForeign(_compilation, invMember)) continue;
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc,
                    $"[Invariant] member '{invMember.Name}' must be a single-expression method or property."));
                continue;
            }

            using var invariantTypeArguments = _types.PushTypeArguments(invMember);
            try
            {
                var invDescription = SmtTypeSystem.GetInvariantDescription(invMember);
                var invEnv = new BlockEnv { ThisOverride = value };
                var goal = LowerExpression(invBody!, gamma, invEnv, emitObligations: false);
                var clauses = ExtractGoalClauses(invBody!, gamma, invEnv);
                AddValidityObligation(
                    "TypeInvariant",
                    $"[Invariant] {value.Type.Name}.{invMember.Name}",
                    loc,
                    gamma,
                    goal.Term,
                    invDescription,
                    contractLocation: invMember.Locations.FirstOrDefault(l => l.IsInSource),
                    contractLocationLabel: $"The `[Invariant]` member `{value.Type.Name}.{invMember.Name}` is declared here:",
                    resultSmtTerm: value.Term,
                    goalClauses: clauses);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc, ex.Message));
            }
        }

        if (IsClosedEnum(value.Type, out var enumType, out var enumVals))
        {
            var domainFormula = BuildClosedEnumFormula(value.Term, enumVals);
            AddValidityObligation("TypeInvariant", $"Closed enum domain for '{enumType!.Name}'", loc, gamma, domainFormula,
                $"Values of closed enum '{enumType.Name}' must be one of its declared members.");
            return;
        }

        if (_types.TryGetNullableInfo(value.Type, out _, out var optId, out var optInner) &&
            IsClosedEnum(optInner!, out var optEnumType, out var optEnumVals))
        {
            var domainFormula = BuildClosedEnumFormula($"(opt-val-{optId} {value.Term})", optEnumVals);
            AddValidityObligation("TypeInvariant", $"Closed enum domain for '{optEnumType!.Name}'", loc,
                CombineAnd(gamma, $"(not (= {value.Term} opt-none-{optId}))"),
                domainFormula,
                $"Values of closed enum '{optEnumType.Name}' must be one of its declared members.");
            return;
        }

        if (_types.TryGetComposite(value.Type, out var comp) && !SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _))
        {
            foreach (var f in comp!.Fields)
            {
                if ((f.IsNonDefault || _nonDefaultImmutableArrays) &&
                    _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                    fIsImmArr)
                {
                    AddValidityObligation(
                        "TypeInvariant",
                        $"[NonDefault] field '{value.Type.Name}.{f.Name}'",
                        loc,
                        gamma,
                        $"(not (seq_is_default_{fSeqId} ({f.AccessorName} {value.Term})))",
                        $"Field '{f.Name}' on '{value.Type.Name}' must be an initialized ImmutableArray (not default).");
                }

                if (HasValidityRule(f.Type) ||
                    SmtTypeSystem.HasAnyNonDefaultImmutableArray(f.Type, _nonDefaultImmutableArrays))
                {
                    EmitValueInvariantObligations(new SmtTypedTerm($"({f.AccessorName} {value.Term})", f.Type), gamma, loc);
                }
            }
        }
    }

    // Roslyn splits short-circuit annotation arguments across CFG blocks. They are
    // checked from the original operation tree, not executed as body statements.
    // Both edges of an annotation-only condition remain reachable in body simulation.
    private bool IsAnnotationFragment(IOperation op) =>
        _currentSpecs.AnnotationCalls.Count != 0 &&
        op.Syntax.AncestorsAndSelf().Any(_currentSpecs.AnnotationCalls.Contains);

    // A member's leading entry guard call (#323) checks at run time the facts this proof assumes where it starts, and
    // changes nothing: it is skipped. Any other call of guard code is refused: its arguments run only in a build with the
    // run-time checks, so no one model of it holds in every build.
    private static bool IsLeadingEntryGuardCall(IOperation op)
    {
        var call = op is IExpressionStatementOperation { Operation: IInvocationOperation inner } ? inner : op as IInvocationOperation;
        if (call is null || !VerifiableSymbolHelpers.IsEntryGuardCode(call.TargetMethod))
        {
            return false;
        }

        if (VerifiableSymbolHelpers.IsLeadingEntryGuardCall(call))
        {
            return true;
        }

        throw new ContractLoweringException(
            $"'{call.Syntax}' calls an entry guard, which may only be called as the first statement of the member it was generated for, given that member's receiver and parameters: its arguments run only in a build with VerifiableRuntimeBoundaryChecks.");
    }

    // An operation that is not executed as a body statement: an annotation fragment or the leading entry guard call.
    private bool IsNotLowered(IOperation op) => IsAnnotationFragment(op) || IsLeadingEntryGuardCall(op);

    private void LowerOperation(IOperation op, string gamma, BlockEnv env)
    {
        if (IsNotLowered(op)) return;

        switch (op)
        {
            case IExpressionStatementOperation es:
                _ = LowerExpression(es.Operation, gamma, env);
                break;

            case IVariableDeclarationGroupOperation dg:
                foreach (var decl in dg.Declarations)
                {
                    foreach (var d in decl.Declarators)
                    {
                        LowerVariableDeclarator(d, gamma, env);
                    }
                }
                break;

            case IVariableDeclarationOperation sd:
                foreach (var d in sd.Declarators)
                {
                    LowerVariableDeclarator(d, gamma, env);
                }
                break;

            case IVariableDeclaratorOperation vd:
                LowerVariableDeclarator(vd, gamma, env);
                break;

            case IReturnOperation ret when ret.ReturnedValue is not null:
                var retVal = LowerExpression(ret.ReturnedValue, gamma, env);
                VerifyReturnSpecsAndInvariants(retVal, gamma, ret.Syntax.GetLocation(), env);
                break;

            default:
                _ = LowerExpression(op, gamma, env);
                break;
        }
    }

    private void LowerVariableDeclarator(IVariableDeclaratorOperation vd, string gamma, BlockEnv env)
    {
        if (vd.Initializer is not null)
        {
            var rhs = LowerExpression(vd.Initializer.Value, gamma, env);
            var converted = _translator.ConvertTo(rhs, vd.Symbol.Type);
            var ssa = BindSsaValue(vd.Symbol.Name, converted);
            env.Vars[vd.Symbol] = ssa;
        }
        else
        {
            env.Vars[vd.Symbol] = new SmtTypedTerm(_types.GetDefaultTerm(vd.Symbol.Type), vd.Symbol.Type);
        }
    }

    private SmtTypedTerm LowerExpression(
        IOperation op,
        string gamma,
        BlockEnv env,
        bool emitObligations = true,
        int inlineDepth = 0)
    {
        var outerSite = _site;
        _site = op.Syntax;
        var result = LowerTrackedExpression(op, gamma, env, emitObligations, inlineDepth);
        _site = outerSite;
        CheckNonNullHandOff(op, result, gamma, emitObligations);
        CheckCastKeepsParts(op, result, gamma, emitObligations);
        CheckTypeArgumentsNotNullable(op);

        // A value read from outside the method's own arithmetic is a real C# value of its type. The Math intrinsics
        // are arithmetic of the method itself (`Math.Abs(int.MinValue)` is out of range, and throws), so their
        // result must not be assumed to be in range: that would make their overflow check pass by assumption. The
        // same holds for the generic-math statics of the numeric types (`int.Abs`, `long.Clamp`, ...), which are
        // lowered by the same code. Spec.Sum is the same: its value is the exact sum, which fits only where its
        // overflow check holds. The value is real only where it is read, so the range is assumed under the path
        // condition (#149): `int.Abs(x)` read where x != int.MinValue says nothing about other paths.
        if (op is IPropertyReferenceOperation or IFieldReferenceOperation or IInvocationOperation or IArrayElementReferenceOperation &&
            !(op is IInvocationOperation { TargetMethod.ContainingType: { Name: "Math", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } math } &&
              Verifiable.Shared.CheckedCodeRules.IsFramework(math)) &&
            !(op is IInvocationOperation
            {
                TargetMethod:
                {
                    IsStatic: true, ContainingType.SpecialType: SpecialType.System_Int32 or SpecialType.System_Int64 or
                SpecialType.System_UInt32 or SpecialType.System_UInt64 or SpecialType.System_Int16 or SpecialType.System_UInt16 or
                SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Decimal
                }
            }) &&
            !(op is IInvocationOperation sumCall && VerifiableSymbolHelpers.IsSpecCall(sumCall.TargetMethod, "Sum")) &&
            _inQuantifierDepth == 0 && !IsNumeralTerm(result.Term) && !result.Term.Contains("str.len", StringComparison.Ordinal))
        {
            AssumeIntegralRange(result, op.Syntax.GetLocation(), gamma);
        }

        if (emitObligations &&
            _nonNullTargetSpan is { } targetSpan &&
            !op.IsImplicit &&
            op.Syntax.Span == targetSpan)
        {
            if (result.Type.SpecialType == SpecialType.System_String)
            {
                AddObligation(
                    "NonNullCheck",
                    $"{op.Syntax} != null",
                    op.Syntax.GetLocation(),
                    gamma,
                    $"(not (= {result.Term} str-null))");
            }
            else if (_types.TryGetNullableInfo(result.Type, out _, out var optId, out _))
            {
                AddObligation(
                    "NonNullCheck",
                    $"{op.Syntax} != null",
                    op.Syntax.GetLocation(),
                    gamma,
                    $"(not (= {result.Term} opt-none-{optId}))");
            }
            else if (_types.TryGetNullTerm(result.Type, out var nullTerm))
            {
                AddObligation(
                    "NonNullCheck",
                    $"{op.Syntax} != null",
                    op.Syntax.GetLocation(),
                    gamma,
                    $"(not (= {result.Term} {nullTerm}))");
            }
        }

        return result;
    }

    private SmtTypedTerm LowerExpressionCore(
        IOperation op,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        switch (op)
        {
            case IConversionOperation conv:
                return LowerConversion(conv, gamma, env, emitObligations, inlineDepth);

            case IParenthesizedOperation paren:
                return LowerExpression(paren.Operand, gamma, env, emitObligations, inlineDepth);

            case ILocalReferenceOperation lr:
                if (env.Vars.TryGetValue(lr.Local, out var lVal)) return lVal;
                // C# reads a local only once it is assigned, so a local with no value here is one the lowering lost track
                // of (a local of other code, read from a body lowered without it): its default would be a guess, as a
                // parameter's name was (#251 review).
                throw new ContractLoweringException(
                    $"The local '{lr.Local.Name}' has no value where it is read here, so this code cannot be followed.");

            case IParameterReferenceOperation pr:
                if (env.Vars.TryGetValue(pr.Parameter, out var pVal)) return pVal;
                if (pr.Parameter.Name == CrossAssemblyContractCache.ThisPlaceholder && env.ThisOverride is not null) return env.ThisOverride;
                if (pr.Parameter.Name == CrossAssemblyContractCache.ResultPlaceholder && env.SpecResult is not null) return env.SpecResult;
                if (TryReadCapturedPrimaryParameter(pr.Parameter, env) is { } capturedRead) return capturedRead;
                return EntryParameter(pr.Parameter);

            case IInstanceReferenceOperation inst when inst.ReferenceKind == InstanceReferenceKind.ContainingTypeInstance:
                RefuseEscapeOfObjectBeingBuilt(inst, env);
                if (env.ThisOverride is not null) return env.ThisOverride;
                if (_entryThis is not null) return _entryThis;
                return new SmtTypedTerm(_types.GetDefaultTerm(op.Type!), op.Type!);

            case IFlowCaptureOperation cap:
                return LowerFlowCapture(cap, gamma, env, emitObligations, inlineDepth);

            case IFlowCaptureReferenceOperation capRef:
                if (env.Captures.TryGetValue(capRef.Id, out var captured)) return captured;
                throw new ContractLoweringException(
                    $"A value of '{capRef.Syntax}' has no value where it is read here, so this code cannot be followed.");

            case ILiteralOperation lit:
                return LowerLiteralOperation(lit);

            case IDefaultValueOperation def:
                // A reference is null, and a struct's reference-type fields are too (#152), not empty collections.
                return ZeroValue(def.Type!, $"'{def.Syntax}'");

            case ISimpleAssignmentOperation sa:
                var saRhs = LowerExpression(sa.Value, gamma, env, emitObligations, inlineDepth);
                AssignTarget(sa.Target, saRhs, env);
                return saRhs;

            case IDeconstructionAssignmentOperation da:
                var daRhs = LowerExpression(da.Value, gamma, env, emitObligations, inlineDepth);
                AssignDeconstruction(da.Target, daRhs, env, DeconstructionInfoOf(da), da.Value, new DeconstructionSite(da.Syntax, gamma, emitObligations, inlineDepth));
                return daRhs;

            case ICompoundAssignmentOperation ca:
                return LowerCompoundAssignment(ca, gamma, env, emitObligations, inlineDepth);

            case IIncrementOrDecrementOperation inc:
                return LowerIncrementOrDecrement(inc, gamma, env, emitObligations, inlineDepth);

            case IUnaryOperation un:
                return LowerUnary(un, gamma, env, emitObligations, inlineDepth);

            case IBinaryOperation bin:
                return LowerBinary(bin, gamma, env, emitObligations, inlineDepth);

            case ITupleBinaryOperation tupleBin:
                return LowerTupleBinary(tupleBin, gamma, env, emitObligations, inlineDepth);

            case IIsNullOperation isNull:
                var subject = LowerExpression(isNull.Operand, gamma, env, emitObligations, inlineDepth);
                return new SmtTypedTerm(NullTest(subject), _compilation.GetSpecialType(SpecialType.System_Boolean));

            case ICoalesceOperation coalesce:
                // The value is used twice (the null test and the present value), and again inside the left operand of an
                // enclosing ??, so a chain would double at every level. A name keeps the formula linear.
                var value = ShareTerm("coalesce", LowerExpression(coalesce.Value, gamma, env, emitObligations, inlineDepth));
                var nullTest = NullTestOf(value, coalesce.Value.Type);
                if (coalesce.ValueConversion.IsUserDefined)
                    throw new ContractLoweringException($"Unsupported user-defined ?? conversion in '{op.Syntax}'.");
                var present = value;
                // In generic code expanded for its type arguments, `a ?? b` on a T has the type argument's type (#228).
                var coalesceType = _types.Resolve(coalesce.Type!);
                if (_types.TryGetNullableInfo(value.Type, out _, out var id, out var payloadType) &&
                    !SymbolEqualityComparer.Default.Equals(value.Type, coalesceType))
                    present = new SmtTypedTerm($"(opt-val-{id} {value.Term})", payloadType!);
                present = ConvertNullableValue(present, coalesceType);
                var fallback = LowerConditionalOperand(coalesce.WhenNull, gamma, nullTest, env, emitObligations, inlineDepth);
                fallback = ConvertNullableValue(fallback, coalesceType);
                // Either value: a part is not null by the type only where it is so in both (#342).
                return new SmtTypedTerm($"(ite {nullTest} {fallback.Term} {present.Term})",
                    _translator.PartsKnownOfAll([_translator.PartsAsKnown(present.Type, coalesceType), _translator.PartsAsKnown(fallback.Type, coalesceType)]));

            case IConditionalOperation cond:
                var cTerm = LowerExpression(cond.Condition, gamma, env, emitObligations, inlineDepth);
                var (tTerm, fTerm) = LowerConditionalArms(cond.WhenTrue, cond.WhenFalse!, gamma, cTerm.Term, env, emitObligations, inlineDepth);
                var (pt, pf, uType) = _translator.UnifyForComparison(tTerm, fTerm);
                // Either arm: a part is not null by the type only where it is so in both (#342).
                uType = _translator.PartsKnownOfAll([_translator.PartsAsKnown(tTerm.Type, uType), _translator.PartsAsKnown(fTerm.Type, uType)]);
                return new SmtTypedTerm($"(ite {cTerm.Term} {pt} {pf})", uType);

            case IIsPatternOperation isPat:
                var subj = LowerExpression(isPat.Value, gamma, env, emitObligations, inlineDepth);
                return LowerPatternOp(subj, isPat.Pattern, gamma, env, emitObligations, inlineDepth);

            case IIsTypeOperation isType:
                var typeSubject = LowerExpression(isType.ValueOperand, gamma, env, emitObligations, inlineDepth);
                var typeTest = LowerTypeTest(typeSubject, isType.TypeOperand, isType);
                return new SmtTypedTerm(isType.IsNegated ? $"(not {typeTest})" : typeTest, _compilation.GetSpecialType(SpecialType.System_Boolean));

            case IPropertyReferenceOperation propRef:
                return LowerPropertyReference(propRef, gamma, env, emitObligations, inlineDepth);

            case IFieldReferenceOperation fieldRef:
                return LowerFieldReference(fieldRef, gamma, env, emitObligations, inlineDepth);

            case IWithOperation withOp:
            {
                var withed = LowerWithOperation(withOp, gamma, env, emitObligations, inlineDepth);
                if (withed.Type.IsReferenceType && withed.Type.SpecialType != SpecialType.System_String && _inQuantifierDepth == 0)
                {
                    var ssa = BindSsaValue("obj", withed);
                    AddAssertion($"(not (= {ssa.Term} {GetOrDeclareNullRefTerm(withed.Type)}))", "NonNullCtor", ssa.Term, withOp.Syntax.GetLocation());
                    _knownNonNullTerms.Add(ssa.Term);
                    return ssa;
                }
                return withed;
            }

            case IObjectCreationOperation objCreate:
            {
                var created = LowerObjectCreation(objCreate, gamma, env, emitObligations, inlineDepth);
                HavocThisIfPassedByReference(objCreate.Arguments, env);
                HavocByReferenceArguments(objCreate.Arguments, env);
                if (created.Type.IsReferenceType && created.Type.SpecialType != SpecialType.System_String && _inQuantifierDepth == 0)
                {
                    var ssa = BindSsaValue("obj", created);
                    AddAssertion($"(not (= {ssa.Term} {GetOrDeclareNullRefTerm(created.Type)}))", "NonNullCtor", ssa.Term, objCreate.Syntax.GetLocation());
                    _knownNonNullTerms.Add(ssa.Term);
                    return ssa;
                }
                return created;
            }

            case ITupleOperation tuple:
                return LowerTuple(tuple, gamma, env, emitObligations, inlineDepth);

            case IInvocationOperation inv:
            {
                var called = LowerInvocation(inv, gamma, env, emitObligations, inlineDepth);
                HavocThisIfPassedByReference(inv.Arguments, env);
                HavocByReferenceArguments(inv.Arguments, env);
                return called;
            }

            case ICollectionExpressionOperation colExpr:
                return LowerCollectionExpression(colExpr, gamma, env, emitObligations, inlineDepth);

            case IImplicitIndexerReferenceOperation implicitIndexer:
                return LowerImplicitIndexer(implicitIndexer, gamma, env, emitObligations, inlineDepth);

            case IRangeOperation rangeOp:
                return LowerRangeOperation(rangeOp, gamma, env, emitObligations, inlineDepth);

            default:
                if (!emitObligations || op.Type is not null)
                {
                    throw new ContractLoweringException($"Unsupported C# syntax '{op.Kind}' ('{op.Syntax}').");
                }
                return new SmtTypedTerm("0", _compilation.GetSpecialType(SpecialType.System_Int32));
        }
    }

    /// <summary>Whether <see cref="NullTest"/> has a null of its own for a value of <paramref name="type"/>.</summary>
    private bool HasModelledNull(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String || _types.TryGetNullableInfo(type, out _, out _, out _) ||
        _types.TryGetNullTerm(type, out _) || TryGetCollectionCount(type, out _);

    private string NullTest(SmtTypedTerm value)
    {
        if (value.Type is ITypeParameterSymbol typeParameter)
            return TypeParameterNullTest(value, typeParameter);
        if (_types.TryGetNullableInfo(value.Type, out _, out var id, out _))
            return $"(= {value.Term} opt-none-{id})";
        if (value.Type.SpecialType == SpecialType.System_String)
            return $"(= {value.Term} str-null)";
        if (_types.TryGetNullTerm(value.Type, out var nullTerm))
            return $"(= {value.Term} {nullTerm})";
        // An immutable collection's null is modelled too (#268: its count is -1).
        if (TryGetCollectionCount(value.Type, out _))
            return $"(= {value.Term} {GetOrDeclareNullRefTerm(value.Type)})";
        throw new ContractLoweringException($"No SMT null representation for '{value.Type}'.");
    }

    private void EmitDictionaryKeyNonNullObligation(SmtTypedTerm key, string context, Location loc, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations))
            return;
        if (key.Type.SpecialType == SpecialType.System_String)
        {
            EmitSafetyObligation("Precondition", context, loc, gamma, $"(not (= {key.Term} str-null))");
        }
        else if (_types.TryGetNullableInfo(key.Type, out _, out var optId, out _))
        {
            EmitSafetyObligation("Precondition", context, loc, gamma, $"(not (= {key.Term} opt-none-{optId}))");
        }
        else if (_types.TryGetNullTerm(key.Type, out var nullKey))
        {
            // A record class key may be null too (#202).
            EmitSafetyObligation("Precondition", context, loc, gamma, $"(not (= {key.Term} {nullKey}))");
        }
    }

    private SmtTypedTerm ConvertNullableValue(SmtTypedTerm value, ITypeSymbol target)
    {
        if (SymbolEqualityComparer.Default.Equals(value.Type, target))
            return value;
        if (_types.TryGetNullableInfo(target, out _, out var id, out var payloadType))
        {
            var payload = ConvertNullableValue(value, payloadType!);
            return new SmtTypedTerm($"(opt-some-{id} {payload.Term})", target);
        }
        if ((value.Type.SpecialType, target.SpecialType) is
            (SpecialType.System_Int32, SpecialType.System_Int64 or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single) or
            (SpecialType.System_Int64, SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single) or
            (SpecialType.System_Single, SpecialType.System_Double))
            return _translator.ConvertTo(value, target);
        throw new ContractLoweringException($"Unsupported nullable conversion from '{value.Type}' to '{target}'.");
    }

    private SmtTypedTerm LowerLiftedComparison(IBinaryOperation bin, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var equality = bin.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals;
        if (bin.Type?.SpecialType != SpecialType.System_Boolean ||
            (!equality && bin.OperatorKind is not (BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or
                BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual)) ||
            (bin.OperatorMethod is { } method &&
             method.ContainingType.SpecialType != SpecialType.System_Decimal &&
             CalendarArithmetic.Classify(method.ContainingType) == CalendarTypeKind.None))
            throw new ContractLoweringException($"Unsupported lifted operator in '{bin.Syntax}'.");

        var left = ShareTerm("lifted", LowerExpression(bin.LeftOperand, gamma, env, emitObligations, inlineDepth));
        var right = ShareTerm("lifted", LowerExpression(bin.RightOperand, gamma, env, emitObligations, inlineDepth));
        if (!_types.TryGetNullableInfo(left.Type, out _, out var leftId, out var inner) ||
            !_types.TryGetNullableInfo(right.Type, out _, out var rightId, out _) || leftId != rightId ||
            (inner!.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single)
                && CalendarArithmetic.Classify(inner) == CalendarTypeKind.None
                && !(equality && (inner.SpecialType == SpecialType.System_Boolean || inner.TypeKind == TypeKind.Enum))))
            throw new ContractLoweringException($"Unsupported lifted operand types in '{bin.Syntax}'.");

        // Datatype equality already compares the presence tag as well as the payload
        // (except DateTimeOffset which compares UtcTicks).
        if (equality && CalendarArithmetic.Classify(inner) != CalendarTypeKind.DateTimeOffset && !SmtFloat.IsFloatingPointType(inner))
            return LowerBinaryOperator(bin.OperatorKind, left, right, bin.Type, gamma, bin.Syntax.GetLocation(), emitObligations);

        var cmp = LowerBinaryOperator(bin.OperatorKind,
            new SmtTypedTerm($"(opt-val-{leftId} {left.Term})", inner),
            new SmtTypedTerm($"(opt-val-{rightId} {right.Term})", inner), bin.Type, gamma, bin.Syntax.GetLocation(), emitObligations);

        if (equality)
        {
            var bothNull = $"(and {NullTest(left)} {NullTest(right)})";
            var bothPresentEq = $"(and (not {NullTest(left)}) (not {NullTest(right)}) {cmp.Term})";
            return bin.OperatorKind == BinaryOperatorKind.Equals
                ? new SmtTypedTerm($"(or {bothNull} {bothPresentEq})", bin.Type)
                : new SmtTypedTerm($"(not (or {bothNull} (and (not {NullTest(left)}) (not {NullTest(right)}) (not {cmp.Term}))))", bin.Type);
        }

        return new SmtTypedTerm($"(and (not {NullTest(left)}) (not {NullTest(right)}) {cmp.Term})", bin.Type);
    }

    private SmtTypedTerm LowerLiteralOperation(ILiteralOperation lit)
    {
        var type = lit.Type ?? _compilation.GetSpecialType(SpecialType.System_String);
        if (!lit.ConstantValue.HasValue)
            return new SmtTypedTerm("str-null", type);

        return FormatConstantScalarValue(lit.ConstantValue.Value, type);
    }

    private SmtTypedTerm FormatConstantScalarValue(object? val, ITypeSymbol type)
    {
        if (val is null)
        {
            if (_types.TryGetNullableInfo(type, out _, out var optId, out _))
                return new SmtTypedTerm($"opt-none-{optId}", type);
            return new SmtTypedTerm("str-null", _compilation.GetSpecialType(SpecialType.System_String));
        }
        if (type.TypeKind == TypeKind.Enum)
        {
            var bi = ConvertToBigInteger(val);
            return new SmtTypedTerm(CalendarArithmetic.FormatBigInt(bi), type);
        }
        if (val is bool b)
            return new SmtTypedTerm(b ? "true" : "false", type);
        if (IsNativeInteger(type))
            return new SmtTypedTerm(CalendarArithmetic.FormatBigInt(ConvertToBigInteger(val)), type);
        if (val is int iv)
            return new SmtTypedTerm(_translator.FormatIntLiteral(iv, 32), type);
        if (val is long lv)
            return new SmtTypedTerm(_translator.FormatLongLiteral(lv), type);
        if (val is ulong ulv)
            return new SmtTypedTerm(ulv.ToString(CultureInfo.InvariantCulture), type);
        if (val is decimal dv)
        {
            var decTerm = ContractExpressionTranslator.FormatDecimalLiteral(dv);
            RecordDecimalLiteralShape(decTerm, dv);
            return new SmtTypedTerm(decTerm, type);
        }
        if (val is not (bool or string or char) && type.TypeKind != TypeKind.Enum && SmtFloat.IsFloatSort(_types.GetSort(type)))
        {
            // A constant of type double or float: its exact bits (a float constant stays a float).
            var fpSort = _types.GetSort(type);
            return new SmtTypedTerm(val is float f32 ? SmtFloat.Literal((double)f32, fpSort) : SmtFloat.Literal(Convert.ToDouble(val, CultureInfo.InvariantCulture), fpSort), type);
        }
        if (val is double dbl)
            return new SmtTypedTerm(ContractExpressionTranslator.FormatDoubleLiteral(dbl), type);
        if (val is float flt)
            return new SmtTypedTerm(ContractExpressionTranslator.FormatDoubleLiteral(flt), type);
        if (val is string sv)
            return new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(sv)})", type);
        if (val is char ch)
            return new SmtTypedTerm(((int)ch).ToString(CultureInfo.InvariantCulture), type);

        var num = ConvertToBigInteger(val);
        return new SmtTypedTerm(CalendarArithmetic.FormatBigInt(num), type);
    }

    /// <summary>
    /// Refuses a cast that tests the runtime type: an explicit or <c>as</c> reference conversion to a type that is not a
    /// supertype of the operand's static type (<c>(Square)shape</c>, <c>(Square)(object)shape</c>, <c>(Square)(IMark)shape</c>),
    /// and an unboxing (<c>(int)o</c>). The model of a value holds no runtime type, and such a conversion only relabels
    /// the term, so it would be read as if it always succeeded. It is kept when the value was converted up from a type
    /// the cast cannot fail on, in the same expression: <c>(Square)(object)square</c>, <c>(int)(object)i</c> (#243 review).
    /// </summary>
    private void ThrowIfUncheckedCast(IConversionOperation conv)
    {
        if (UncheckedCastReason(conv, _compilation) is { } reason) throw new ContractLoweringException(reason);
    }

    /// <summary>
    /// Why <paramref name="conv"/> is refused as a cast that tests the runtime type (see <see cref="ThrowIfUncheckedCast"/>),
    /// or null when it is not one. Shared with the analyzer, which makes a method holding one an error even with no
    /// contracts, since such a cast can throw or give null where callers are proved as if it did not.
    /// </summary>
    internal static string? UncheckedCastReason(IConversionOperation conv, Compilation compilation)
    {
        if (conv.Conversion.IsUserDefined || conv.Type is not { } target || conv.Operand.Type is not { } operandType)
        {
            return null;
        }

        if (target.TypeKind == TypeKind.Dynamic || operandType.TypeKind == TypeKind.Dynamic)
        {
            return DynamicReason(conv);
        }

        var conversion = Classify(compilation, operandType, target);
        var testsRuntimeType = TestsRuntimeType(compilation, conversion, operandType, target);
        if (!conversion.Exists || conversion.IsImplicit || !testsRuntimeType)
        {
            return null; // an implicit conversion never fails, and a numeric or nullable one is modelled where it is lowered
        }

        // The static type of the value before the implicit conversions up that it went through in this expression.
        IOperation known = conv.Operand;
        while (true)
        {
            if (known is IParenthesizedOperation paren)
            {
                known = paren.Operand;
            }
            else if (known is IConversionOperation { Conversion.IsUserDefined: false } up && up.Operand.Type is { } upFrom && up.Type is { } upTo &&
                     IsSafeUpConversion(Classify(compilation, upFrom, upTo)))
            {
                known = up.Operand;
            }
            else
            {
                break;
            }
        }

        if (known.Type is { } knownType)
        {
            var fromKnown = Classify(compilation, knownType, target);
            var unboxesItself = SymbolEqualityComparer.Default.Equals(knownType, target) ||
                                (target.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                                 target is INamedTypeSymbol { TypeArguments.Length: 1 } nullableTarget &&
                                 SymbolEqualityComparer.Default.Equals(nullableTarget.TypeArguments[0], knownType));
            if (unboxesItself || IsSafeUpConversion(fromKnown))
            {
                return null;
            }
        }

        return $"The cast '{conv.Syntax}' from '{Shown(operandType)}' to '{Shown(target)}' is not modelled: it depends on the runtime type of the value, " +
               "which the model does not hold. Keep the value's own type (take a parameter of that type), or cast back only what was converted up in the same expression.";
    }

    /// <summary>
    /// Whether an explicit conversion from <paramref name="from"/> to <paramref name="to"/> checks the runtime type: a
    /// reference conversion, an unboxing, one to or from a type parameter, or a tuple conversion with such an element
    /// (<c>((Square, int))pair</c> when <c>pair</c> is an <c>(object, int)</c>).
    /// </summary>
    private static bool TestsRuntimeType(Compilation compilation, Microsoft.CodeAnalysis.CSharp.Conversion conversion, ITypeSymbol from, ITypeSymbol to)
    {
        if (conversion.IsReference || conversion.IsUnboxing || to is ITypeParameterSymbol || from is ITypeParameterSymbol)
        {
            return true;
        }

        if (UnwrapNullable(from) is INamedTypeSymbol { IsTupleType: true } fromTuple &&
            UnwrapNullable(to) is INamedTypeSymbol { IsTupleType: true } toTuple &&
            fromTuple.TupleElements.Length == toTuple.TupleElements.Length)
        {
            for (var i = 0; i < fromTuple.TupleElements.Length; i++)
            {
                var elementFrom = fromTuple.TupleElements[i].Type;
                var elementTo = toTuple.TupleElements[i].Type;
                var element = Classify(compilation, elementFrom, elementTo);
                if (!element.IsImplicit && TestsRuntimeType(compilation, element, elementFrom, elementTo))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string DynamicReason(IOperation op) =>
        $"'{op.Syntax}' uses 'dynamic', which is not modelled: what it does is decided at run time by the runtime binder, " +
        "which may convert, round or throw where the model would not. Use the value's own static type.";

    /// <summary>
    /// The first operation under <paramref name="root"/> whose meaning depends on a runtime type the model does not hold:
    /// a cast that tests it (<see cref="UncheckedCastReason"/>), or anything typed <c>dynamic</c>. The lowerer looks at
    /// most conversions where it lowers them, but several shortcuts (a sequence passed to a collection builder, a LINQ
    /// pipeline, a receiver unwrapped for a known call) step over a conversion without lowering it; checking the whole
    /// method first means no such shortcut can read a failing cast as if it succeeded (#243 review).
    /// </summary>
    internal static string? FindRuntimeTypeDependence(IOperation root, Compilation compilation)
    {
        foreach (var op in root.DescendantsAndSelf())
        {
            if (op is IConversionOperation conv && UncheckedCastReason(conv, compilation) is { } reason)
            {
                return reason;
            }

            if (op.Type?.TypeKind == TypeKind.Dynamic ||
                op is IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation or IDynamicObjectCreationOperation)
            {
                return DynamicReason(op);
            }
        }

        return null;
    }

    private static string Shown(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();

    private static Microsoft.CodeAnalysis.CSharp.Conversion Classify(Compilation compilation, ITypeSymbol from, ITypeSymbol to) =>
        ((Microsoft.CodeAnalysis.CSharp.CSharpCompilation)compilation).ClassifyConversion(from, to);

    /// <summary>An identity, or an implicit reference or boxing conversion: it cannot fail, and the value keeps its runtime type.</summary>
    private static bool IsSafeUpConversion(Microsoft.CodeAnalysis.CSharp.Conversion conversion) =>
        conversion.Exists && (conversion.IsIdentity || (conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing)));

    /// <summary>A conversion of a lowered operand that is not folded, user-defined or of a null literal.</summary>
    private SmtTypedTerm LowerConversionTail(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target, bool inCoalesce, string gamma, bool emitObligations)
    {
        if (TryLowerTypeParameterUpcast(conv, inner, target, out var upcast))
            return upcast;
        var convChecked = IsConversionChecked(conv, _compilation);
        if (TryLowerBclConversion(conv, inner, target, convChecked, inCoalesce && conv.IsImplicit, gamma, emitObligations, out var bclConverted))
            return bclConverted;
        if (TryLowerBclNullableConversion(conv, inner, target, convChecked, inCoalesce && conv.IsImplicit, gamma, emitObligations, out var nullableConverted))
            return nullableConverted;

        if (!SymbolEqualityComparer.Default.Equals(inner.Type, target) &&
            !_types.TryGetNullableInfo(inner.Type, out _, out _, out _) &&
            !_types.TryGetNullableInfo(target, out _, out _, out _) &&
            TryLowerIntegralOrEnumConversion(inner, target, convChecked, gamma, conv.Syntax.GetLocation(), out var directConverted))
        {
            return directConverted;
        }

        if (TryLowerIntegralToFloat(inner, target, out var intToFloat))
            return intToFloat;
        // (decimal)d throws for NaN, an infinity and a value beyond decimal.MaxValue (#149), and rounds; (double)m rounds.
        if (TryLowerFloatDecimalConversion(inner, target, conv.Syntax.ToString(), gamma, conv.Syntax.GetLocation(), emitObligations, out var floatDecimal))
            return floatDecimal;
        if (inCoalesce && conv.IsImplicit)
            return ConvertNullableValue(inner, target);
        if (TryWidenIntToBitVec(inner, target, out var widened))
            return widened;
        if (CastKeepingValue(conv, inner, target) is { } kept)
            return kept;
        var plainConverted = _translator.ConvertTo(inner, target);
        if (target.SpecialType == SpecialType.System_Decimal && inner.Type.TypeKind != TypeKind.Enum)
            RecordConvertedIntegerShape(plainConverted.Term, inner.Type);
        return plainConverted;
    }

    /// <summary>
    /// An explicit reference cast (<c>(Box&lt;Square&gt;)(object)b</c>) keeps its value, through any conversion to
    /// <see cref="object"/> or an interface on the way, so it keeps that value's parts (#342): its type says a part is not
    /// null only where the type of the value's own term does (<see cref="ContractExpressionTranslator.PartsAsKnown"/>).
    /// The cast's goals for the parts its target says are not null are set apart (<see cref="CheckCastKeepsParts"/>).
    /// Null when the value is not one of the same model.
    /// </summary>
    private SmtTypedTerm? CastKeepingValue(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target)
    {
        if (conv.IsImplicit || !conv.Conversion.IsReference || !target.IsReferenceType)
        {
            return null;
        }

        var own = OwnTypedValue(conv, inner);
        return string.Equals(_types.GetSort(own.Type), _types.GetSort(target), StringComparison.Ordinal)
            ? new SmtTypedTerm(inner.Term, _translator.PartsAsKnown(own.Type, target))
            : null;
    }

    /// <summary>
    /// <c>-x</c> on an Int-sort integer. Null when the result stays the exact negation (a checked operation whose Overflow
    /// obligation was emitted). A wrapping operation, or a bit-vector value under [CheckedArithmetic] (which wraps whether
    /// or not the overflow was refuted, #274), is reduced into the type's range.
    /// </summary>
    private SmtTypedTerm? LowerIntegerNegation(IUnaryOperation un, SmtTypedTerm uOp, IntegralRange range, string gamma, bool emitObligations)
    {
        var negated = $"(- {uOp.Term})";
        var type = un.Type ?? uOp.Type;
        if (!MustNotOverflow(un.Syntax, un.IsChecked))
            return new SmtTypedTerm(WrapIntoRange(negated, range), type);
        if (ChecksThrowingOperations(emitObligations))
            EmitIntOverflowObligation("Negate", negated, range, gamma, un.Syntax.GetLocation(), uOp.Term);
        return _types.UseBitVec ? new SmtTypedTerm(WrapIntoRange(negated, range), type) : null;
    }

    /// <summary>A built-in unary operator (<c>-</c>, <c>+</c>, <c>~</c>, <c>!</c>) on a lowered operand.</summary>
    private SmtTypedTerm LowerBuiltInUnary(IUnaryOperation un, SmtTypedTerm uOp, string gamma, bool emitObligations)
    {
        if (un.OperatorKind is UnaryOperatorKind.Minus or UnaryOperatorKind.Plus &&
            TryLowerBclUnaryOperator(un.OperatorKind, uOp, un, gamma, emitObligations, out var decimalUnary))
            return decimalUnary;
        if (un.OperatorKind == UnaryOperatorKind.Hat)
            return LowerHat(un, uOp, gamma, emitObligations);
        if (un.OperatorKind == UnaryOperatorKind.BitwiseNegation)
            return LowerBitwiseComplement(uOp, un.Type ?? uOp.Type);
        if (un.OperatorKind == UnaryOperatorKind.Not)
            return new SmtTypedTerm($"(not {uOp.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
        if (un.OperatorKind == UnaryOperatorKind.Minus)
        {
            return LowerBuiltInNegation(un, uOp, gamma, emitObligations);
        }
        if (un.OperatorKind == UnaryOperatorKind.Plus)
            return uOp;
        if (!emitObligations)
            throw new ContractLoweringException($"Unsupported unary operator '{un.OperatorKind}' in specification.");
        return uOp;
    }

    /// <summary>Unary minus: a time span, a float, a bit-vector or an integer with its overflow check, or a real number.</summary>
    private SmtTypedTerm LowerBuiltInNegation(IUnaryOperation un, SmtTypedTerm uOp, string gamma, bool emitObligations)
    {
        if (TryLowerBclCalendarUnaryMinus(uOp, un, gamma, out var timeSpanNegation))
        {
            return timeSpanNegation;
        }
        uOp = _translator.UnwrapRefinedIfApplicable(uOp);
        var sort = _types.GetSort(uOp.Type);
        if (SmtFloat.IsFloatSort(sort))
            return new SmtTypedTerm($"(fp.neg {uOp.Term})", uOp.Type);
        if (_types.UseBitVec && sort is "(_ BitVec 32)" or "(_ BitVec 64)")
        {
            return LowerBitVecNegation(un, uOp, sort, gamma, emitObligations);
        }
        if (sort == "Int" && TryGetIntegralRange(un.Type ?? uOp.Type, out var negRange) &&
            LowerIntegerNegation(un, uOp, negRange, gamma, emitObligations) is { } negation)
        {
            return negation;
        }
        if (sort == "Real")
            PropagateDecimalNegation(uOp.Term, $"(- {uOp.Term})");
        return new SmtTypedTerm($"(- {uOp.Term})", uOp.Type);
    }

    /// <summary>Unary minus on a bit-vector: the smallest value has no negation, which is checked where overflow is.</summary>
    private SmtTypedTerm LowerBitVecNegation(IUnaryOperation un, SmtTypedTerm uOp, string sort, string gamma, bool emitObligations)
    {
        if (ChecksThrowingOperations(emitObligations) && MustNotOverflow(un.Syntax, un.IsChecked))
        {
            var minVal = sort == "(_ BitVec 32)" ? "(_ bv2147483648 32)" : "(_ bv9223372036854775808 64)";
            EmitSafetyObligation("Overflow", $"Unary negation overflow check on '{un.Syntax}'", un.Syntax.GetLocation(), gamma, $"(not (= {uOp.Term} {minVal}))");
        }
        return new SmtTypedTerm($"(bvneg {uOp.Term})", uOp.Type);
    }

    /// <summary>Where a binary operator is written, and which checks it emits.</summary>
    private readonly record struct OperatorSite(string Gamma, Location Loc, bool EmitObligations, bool CheckOverflow);

    private SmtTypedTerm LowerBinaryOperator(
        BinaryOperatorKind kind,
        SmtTypedTerm left,
        SmtTypedTerm right,
        ITypeSymbol resultType,
        string gamma,
        Location loc,
        bool emitObligations = true,
        bool checkOverflow = true)
    {
        // nint and nuint: the operator at each width of the process (#194).
        if (_nativeBits is null && InvolvesNativeInteger(left.Type, right.Type, resultType))
        {
            return AtEachNativeWidth(gamma, g => LowerBinaryOperator(kind, left, right, resultType, g, loc, emitObligations, checkOverflow));
        }

        if (TryLowerBclCalendarBinaryOperator(kind, left, right, resultType, gamma, loc, out var calRes))
        {
            return calRes;
        }

        if (IsStringConcatenation(kind, resultType, left, right))
        {
            return LowerStringConcatenation(left, right, operation: null, gamma, loc, emitObligations);
        }

        if (kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
        {
            return LowerEqualityOperator(kind, left, right, resultType, gamma, loc, emitObligations);
        }

        if (kind is BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual &&
            TryLowerBclStructOperator(kind, left, right, resultType, gamma, loc, emitObligations, out var structOrdering))
        {
            return structOrdering;
        }

        if (kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract &&
            TryLowerEnumArithmetic(kind, left, right, resultType, gamma, loc, emitObligations, checkOverflow, out var enumArith))
        {
            return enumArith;
        }

        return LowerUnifiedBinaryOperator(kind, left, right, resultType, new OperatorSite(gamma, loc, emitObligations, checkOverflow));
    }

    /// <summary>== and != : IEEE equality for floats, the decimal, string and struct operators, otherwise equality of the values.</summary>
    private SmtTypedTerm LowerEqualityOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, string gamma, Location loc, bool emitObligations)
    {
        RefuseReferenceEquality(left, right);
        if (LowerConstrainedFloatEquality(kind, left, right) is { } constrainedEquality)
        {
            return constrainedEquality;
        }
        if (IsFloatOperand(left) || IsFloatOperand(right))
        {
            // `==` on double and float is IEEE equality: NaN equals nothing, -0.0 equals 0.0 (#127).
            var (lFp, rFp, uFp) = _translator.UnifyNumericPair(left, right);
            return TryLowerBclBinaryOperator(kind, uFp.SpecialType, left, right, resultType, gamma, loc, emitObligations, out var fpEquality)
                ? fpEquality
                : LowerFloatOperator(kind, lFp, rFp, _types.GetSort(uFp), resultType, emitObligations);
        }
        if ((_translator.UnwrapRefinedIfApplicable(left).Type.SpecialType == SpecialType.System_Decimal ||
             _translator.UnwrapRefinedIfApplicable(right).Type.SpecialType == SpecialType.System_Decimal) &&
            TryLowerBclBinaryOperator(kind, SpecialType.System_Decimal, left, right, resultType, gamma, loc, emitObligations, out var decEquality))
        {
            return decEquality;
        }
        if (TryLowerBclStringEquality(kind, left, right, resultType, gamma, loc, emitObligations, out var strEquality))
        {
            return strEquality;
        }
        return TryLowerBclStructOperator(kind, left, right, resultType, gamma, loc, emitObligations, out var structEquality)
            ? structEquality
            : LowerStructuralEquality(kind, left, right);
    }

    /// <summary>The two operands of a binary operator in their common type, and the SMT sort of that type.</summary>
    private readonly record struct UnifiedOperands(string LTerm, string RTerm, ITypeSymbol Unified, string Sort, bool IsBv);

    /// <summary>A numeric or boolean operator, once both operands have one common type.</summary>
    private SmtTypedTerm LowerUnifiedBinaryOperator(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right, ITypeSymbol resultType, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var (lTerm, rTerm, unified) = _translator.UnifyNumericPair(left, right);
        var sort = _types.GetSort(unified);
        var isBv = ContractExpressionTranslator.IsBitVecSort(sort);

        if (SmtFloat.IsFloatSort(sort))
        {
            // The comparisons are manifest members (double.op_LessThan, ...); the arithmetic of double and float is the language's own.
            return TryLowerBclBinaryOperator(kind, unified.SpecialType, left, right, resultType, gamma, loc, emitObligations, out var fpResult)
                ? fpResult
                : LowerFloatOperator(kind, lTerm, rTerm, sort, resultType, emitObligations);
        }

        if (sort == "Real" && unified.SpecialType == SpecialType.System_Decimal &&
            TryLowerBclBinaryOperator(kind, SpecialType.System_Decimal, left, right, resultType, gamma, loc, emitObligations, out var decResult))
        {
            return decResult;
        }

        if (IsBitwiseOrShift(kind) && TryLowerBitwiseOperator(kind, lTerm, rTerm, sort, IsShift(kind) ? left.Type : unified, resultType, out var bitwise))
        {
            return bitwise;
        }

        return LowerCheckedArithmetic(kind, new UnifiedOperands(lTerm, rTerm, unified, sort, isBv), resultType, site);
    }

    /// <summary>Arithmetic, division and comparison on the unified operands, with the overflow and division checks.</summary>
    private SmtTypedTerm LowerCheckedArithmetic(BinaryOperatorKind kind, UnifiedOperands operands, ITypeSymbol resultType, OperatorSite site)
    {
        var lTerm = operands.LTerm;
        var rTerm = operands.RTerm;
        var sort = operands.Sort;
        var isBv = operands.IsBv;
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        CheckBitVecOverflow(kind, lTerm, rTerm, sort, isBv, site);

        if (TryLowerRangedIntegerArithmetic(kind, operands, resultType, site, out var rangedArithmetic))
        {
            return rangedArithmetic;
        }

        if (kind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder && sort != "Real")
        {
            return LowerIntegerDivision(kind, lTerm, rTerm, sort, resultType, gamma, loc, emitObligations);
        }

        CheckRealDivisor(kind, sort, rTerm, site);

        return LowerPlainBinaryOperator(kind, lTerm, rTerm, isBv, resultType, emitObligations);
    }

    /// <summary>Under [CheckedArithmetic], +, - and * on a bit-vector must not overflow.</summary>
    private void CheckBitVecOverflow(BinaryOperatorKind kind, string lTerm, string rTerm, string sort, bool isBv, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var checkOverflow = site.CheckOverflow;
        if (ChecksThrowingOperations(emitObligations) && checkOverflow && isBv && kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply)
        {
            EmitBitVecOverflowObligation(kind, lTerm, rTerm, sort, gamma, loc);
        }
    }

    /// <summary>+, - and * on an integer with a range: the overflow check, and the wrapped result where the value may wrap.</summary>
    private bool TryLowerRangedIntegerArithmetic(BinaryOperatorKind kind, UnifiedOperands operands, ITypeSymbol resultType, OperatorSite site, out SmtTypedTerm result)
    {
        var lTerm = operands.LTerm;
        var rTerm = operands.RTerm;
        var unified = operands.Unified;
        var sort = operands.Sort;
        var isBv = operands.IsBv;
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        var checkOverflow = site.CheckOverflow;
        if (!isBv && sort == "Int" && TryGetIntegralRange(unified, out var range) &&
            kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply)
        {
            var op = kind switch { BinaryOperatorKind.Add => "+", BinaryOperatorKind.Subtract => "-", _ => "*" };
            var exact = $"({op} {lTerm} {rTerm})";
            if (!checkOverflow)
            {
                // Arithmetic that may wrap: the C# result is the exact result reduced into the type's range.
                result = new SmtTypedTerm(WrapIntoRange(exact, range), resultType);
                return true;
            }

            if (ChecksThrowingOperations(emitObligations))
            {
                EmitIntOverflowObligation(kind.ToString(), exact, range, gamma, loc, lTerm, rTerm);
            }

            // Under [CheckedArithmetic] a value is a bit-vector, which wraps whether or not the overflow was refuted.
            if (_types.UseBitVec)
            {
                result = new SmtTypedTerm(WrapIntoRange(exact, range), resultType);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>/ and % on a real number: the divisor must not be zero.</summary>
    private void CheckRealDivisor(BinaryOperatorKind kind, string sort, string rTerm, OperatorSite site)
    {
        var gamma = site.Gamma;
        var loc = site.Loc;
        var emitObligations = site.EmitObligations;
        if (kind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder && sort == "Real")
        {
            if (ChecksThrowingOperations(emitObligations))
                EmitSafetyObligation("DivisionByZero", "Divisor must be non-zero", loc, gamma, $"(not (= {rTerm} 0.0))");
        }
    }

    /// <summary>The SMT operator for a C# operator that needs no check of its own.</summary>
    private SmtTypedTerm LowerPlainBinaryOperator(BinaryOperatorKind kind, string lTerm, string rTerm, bool isBv, ITypeSymbol resultType, bool emitObligations)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        return kind switch
        {
            BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual =>
                LowerOrdering(kind, lTerm, rTerm, isBv),
            BinaryOperatorKind.Add => new SmtTypedTerm($"({(isBv ? "bvadd" : "+")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Subtract => new SmtTypedTerm($"({(isBv ? "bvsub" : "-")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Multiply => new SmtTypedTerm($"({(isBv ? "bvmul" : "*")} {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Divide => new SmtTypedTerm($"(/ {lTerm} {rTerm})", resultType),
            BinaryOperatorKind.Remainder => new SmtTypedTerm(RealRemainder(lTerm, rTerm), resultType),
            BinaryOperatorKind.And => new SmtTypedTerm($"(and {lTerm} {rTerm})", boolType),
            BinaryOperatorKind.Or => new SmtTypedTerm($"(or {lTerm} {rTerm})", boolType),
            _ when !emitObligations => throw new ContractLoweringException($"Unsupported binary operator '{kind}' in specification."),
            _ => BindSsaValue("bin", new SmtTypedTerm(_types.GetDefaultTerm(resultType), resultType), isFreshFreeSymbol: true)
        };
    }

    private void EmitBitVecOverflowObligation(BinaryOperatorKind kind, string lTerm, string rTerm, string sort, string gamma, Location loc)
    {
        var extBits = sort == "(_ BitVec 32)" ? 32 : 64;
        var extSortWidth = sort == "(_ BitVec 32)" ? 64 : 128;
        var op = kind switch
        {
            BinaryOperatorKind.Add => "bvadd",
            BinaryOperatorKind.Subtract => "bvsub",
            BinaryOperatorKind.Multiply => "bvmul",
            _ => "bvadd"
        };

        var extResult = $"({op} ((_ sign_extend {extBits}) {lTerm}) ((_ sign_extend {extBits}) {rTerm}))";
        string minBv, maxBv;
        if (extSortWidth == 64)
        {
            minBv = "(bvneg (_ bv2147483648 64))";
            maxBv = "(_ bv2147483647 64)";
        }
        else
        {
            minBv = "(bvneg (_ bv9223372036854775808 128))";
            maxBv = "(_ bv9223372036854775807 128)";
        }

        var goal = $"(and (bvsge {extResult} {minBv}) (bvsle {extResult} {maxBv}))";
        EmitSafetyObligation("Overflow", $"Checked arithmetic overflow check ({kind})", loc, gamma, goal);
    }

    /// <summary>Whether a constant pattern matches the subject: its own null for <c>is null</c>, a float's or an equality test otherwise.</summary>
    private SmtTypedTerm LowerConstantPatternMatch(IConstantPatternOperation cp, SmtTypedTerm subject, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        if (cp.Value.ConstantValue is { HasValue: true, Value: null } && HasModelledNull(subject.Type))
        {
            // `x is null`: the subject's own null, not the null literal's (which reads as a string's).
            return new SmtTypedTerm(NullTest(subject), boolType);
        }

        var val = LowerExpression(cp.Value, gamma, env, emitObligations, inlineDepth);
        if (FloatConstantPattern(subject, val, cp.Value) is { } floatMatch)
            return new SmtTypedTerm(floatMatch, boolType);
        var (l, r, _) = _translator.UnifyForComparison(subject, val);
        return new SmtTypedTerm($"(= {l} {r})", boolType);
    }

    private SmtTypedTerm LowerPatternOp(
        SmtTypedTerm subject,
        IPatternOperation pattern,
        string gamma,
        BlockEnv env,
        bool emitObligations = true,
        int inlineDepth = 0)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        switch (pattern)
        {
            case IConstantPatternOperation cp:
                if (cp.InputType is ITypeParameterSymbol { } openInput)
                {
                    // `a is null` on a type parameter: the type argument's own test where it is known, otherwise an
                    // unknown fixed predicate of the value (#228). Another constant depends on the type argument.
                    if (cp.Value.ConstantValue is { HasValue: true, Value: null })
                        return new SmtTypedTerm(TypeParameterNullTest(subject, openInput), boolType);
                    throw new ContractLoweringException(
                        $"Unsupported pattern '{cp.Syntax}' on a value of the type parameter '{openInput.Name}': whether it matches depends on the type argument, which is not known here.");
                }
                return LowerConstantPatternMatch(cp, subject, gamma, env, emitObligations, inlineDepth);

            case INegatedPatternOperation np:
                var innerNeg = LowerPatternOp(subject, np.Pattern, gamma, env, emitObligations, inlineDepth);
                return new SmtTypedTerm($"(not {innerNeg.Term})", boolType);

            case IBinaryPatternOperation bp:
                var left = LowerPatternOp(subject, bp.LeftPattern, gamma, env, emitObligations, inlineDepth);
                var op = bp.OperatorKind == BinaryOperatorKind.And ? "and" : "or";
                // The right side is evaluated only when the left one has not decided the match.
                var right = LowerGuardedPattern(subject, bp.RightPattern, op == "and" ? left.Term : $"(not {left.Term})", gamma, env, emitObligations, inlineDepth);
                return new SmtTypedTerm($"({op} {left.Term} {right.Term})", boolType);

            case IRelationalPatternOperation rp:
                var rVal = LowerExpression(rp.Value, gamma, env, emitObligations, inlineDepth);
                if (_types.TryGetNullableInfo(subject.Type, out _, out var relOptId, out var relPayloadType))
                {
                    // `x is > 5` on an int? holds only when x has a value and the payload satisfies the relation.
                    var relPayload = new SmtTypedTerm($"(opt-val-{relOptId} {subject.Term})", relPayloadType!);
                    var relCmp = LowerBinaryOperator(rp.OperatorKind, relPayload, rVal, boolType, gamma, pattern.Syntax.GetLocation(), emitObligations);
                    return new SmtTypedTerm($"(and (not (= {subject.Term} opt-none-{relOptId})) {relCmp.Term})", boolType);
                }
                return LowerBinaryOperator(rp.OperatorKind, subject, rVal, boolType, gamma, pattern.Syntax.GetLocation(), emitObligations);

            case ITypePatternOperation tp:
                return new SmtTypedTerm(LowerTypeTest(subject, tp.MatchedType, pattern), boolType);

            case IDeclarationPatternOperation dp:
                // `is var t` (and a declaration of the subject's own nullable type) matches null; any other
                // declaration pattern is a type test that null fails.
                var notNull = dp.MatchesNull ? "true" : LowerTypeTest(subject, dp.MatchedType, pattern);
                if (dp.DeclaredSymbol is ILocalSymbol locSym)
                {
                    var bound = !dp.MatchesNull && _types.TryGetNullableInfo(subject.Type, out _, out var oId, out var innerT) &&
                                !_types.TryGetNullableInfo(locSym.Type, out _, out _, out _)
                        ? new SmtTypedTerm($"(opt-val-{oId} {subject.Term})", innerT!)
                        : subject;
                    env.Vars[locSym] = bound;
                }
                return new SmtTypedTerm(notNull, boolType);

            case IRecursivePatternOperation recPat:
                return LowerRecursivePattern(subject, recPat, gamma, env, emitObligations, inlineDepth);

            case IDiscardPatternOperation:
                return new SmtTypedTerm("true", boolType);

            case IListPatternOperation lp:
                return LowerListPattern(subject, lp, gamma, env, emitObligations, inlineDepth);

            default:
                // Unmodelled pattern kinds (list, slice, ITuple, ...) must never be assumed to match.
                throw new ContractLoweringException($"Unsupported pattern '{pattern.Kind}' in '{pattern.Syntax}'.");
        }
    }

    /// <summary>
    /// The SMT test for "<paramref name="subject"/> is <paramref name="matched"/>": null never matches a type test,
    /// a non-null value of the subject's own (underlying) type always does. Anything else is not modelled.
    /// </summary>
    private string LowerTypeTest(SmtTypedTerm subject, ITypeSymbol? matched, IOperation pattern)
    {
        if (matched is not null && (subject.Type is not INamedTypeSymbol named || _structure.Classify(named).TypeTest.IsModelled))
        {
            if (subject.Type.SpecialType == SpecialType.System_String &&
                matched.SpecialType == SpecialType.System_String)
            {
                return $"(not (= {subject.Term} str-null))";
            }
            if (_types.TryGetNullableInfo(subject.Type, out _, out var optId, out var payloadType))
            {
                var matchedUnderlying = _types.TryGetNullableInfo(matched, out _, out _, out var matchedPayload) ? matchedPayload! : matched;
                if (SymbolEqualityComparer.Default.Equals(matchedUnderlying, payloadType))
                    return $"(not (= {subject.Term} opt-none-{optId}))";
            }
            else if (SymbolEqualityComparer.Default.Equals(matched, subject.Type))
            {
                return SameTypeTestResult(subject, pattern);
            }
        }

        throw new ContractLoweringException($"Unsupported type pattern '{pattern.Syntax}' in specification or body.");
    }

    /// <summary>The test that a value of the matched type itself (a type pattern of the subject's own type) is not null; a value type always matches.</summary>
    private string SameTypeTestResult(SmtTypedTerm subject, IOperation pattern)
    {
        if (_types.TryGetNullTerm(subject.Type, out var subjectNull))
            return $"(not (= {subject.Term} {subjectNull}))";
        // An immutable collection may be null whatever its annotation says (`ImmutableList<int> a = null!`, #268).
        if (TryGetCollectionCount(subject.Type, out _))
            return $"(not (= {subject.Term} {GetOrDeclareNullRefTerm(subject.Type)}))";
        // Another reference type has no modelled null, so whether it matches is not known, whatever its annotation
        // says (#268: what code without annotations gives may be null).
        if (subject.Type.IsReferenceType)
        {
            throw new ContractLoweringException($"Type pattern '{pattern.Syntax}' on possibly-null '{subject.Type.Name}' is not modeled; check for null first.");
        }
        // A value type.
        return "true";
    }

    /// <summary>
    /// The test that a property or recursive pattern's subject is not null, which the pattern makes first: a string's, a
    /// value of a type parameter's (whatever the type argument), a record's or class's own null, an immutable collection's
    /// (whose count reads -1), or the null constant of another reference type (#268). None for a value type.
    /// </summary>
    private string? PatternSubjectNotNull(SmtTypedTerm subject)
    {
        if (subject.Type.SpecialType == SpecialType.System_String)
        {
            return $"(not (= {subject.Term} str-null))";
        }

        if (subject.Type is ITypeParameterSymbol typeParameter)
        {
            return $"(not {TypeParameterNullTest(subject, typeParameter)})";
        }

        if (subject.Type.IsValueType)
        {
            return null;
        }

        return $"(not (= {subject.Term} {(_types.TryGetNullTerm(subject.Type, out var subjectNull) ? subjectNull : GetOrDeclareNullRefTerm(subject.Type))}))";
    }

    private SmtTypedTerm LowerRecursivePattern(
        SmtTypedTerm subject,
        IRecursivePatternOperation recPat,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var clauses = new List<string>();
        var target = subject;

        if (_types.TryGetNullableInfo(subject.Type, out _, out var optId, out var innerType))
        {
            clauses.Add($"(not (= {subject.Term} opt-none-{optId}))");
            target = new SmtTypedTerm($"(opt-val-{optId} {subject.Term})", innerType!);
        }
        else if (PatternSubjectNotNull(subject) is { } notNull)
        {
            clauses.Add(notNull);
        }

        // `x is Derived { ... }` and `x is Derived(...)` first test the runtime type: only the subject's own type is
        // modelled (LowerTypeTest refuses any other), so the pattern is never read as if every value had the type.
        if (recPat.MatchedType is { } matchedType && !SymbolEqualityComparer.Default.Equals(StructuralModel.UnwrapNullable(matchedType), target.Type))
        {
            clauses.Add(LowerTypeTest(subject, matchedType, recPat));
        }

        if (recPat.DeclaredSymbol is ILocalSymbol locSym)
        {
            env.Vars[locSym] = target;
        }

        if (!recPat.DeconstructionSubpatterns.IsDefaultOrEmpty)
        {
            clauses.AddRange(LowerPositionalSubpatterns(target, recPat, clauses, gamma, env, emitObligations, inlineDepth));
        }

        if (!recPat.PropertySubpatterns.IsDefaultOrEmpty && target.Type is INamedTypeSymbol propertySubject &&
            _structure.Classify(propertySubject).PropertyMatch.Reason is { } propertyReason)
        {
            throw new ContractLoweringException(propertyReason);
        }

        foreach (var sub in recPat.PropertySubpatterns)
        {
            // The member the compiler bound for the subpattern, not one looked up by its name on the subject's type (#249).
            ISymbol? subMember = sub.Member switch
            {
                IPropertyReferenceOperation pr => pr.Property,
                IFieldReferenceOperation fr => fr.Field,
                _ => null
            };

            if (subMember is null)
            {
                throw new ContractLoweringException($"Unsupported property subpattern member '{sub.Member.Kind}' in specification.");
            }

            var memberTerm = ResolveMemberAccess(target, subMember, emitObligations, inlineDepth, gamma);
            var subPat = LowerGuardedPattern(memberTerm, sub.Pattern, AllOf(clauses), gamma, env, emitObligations, inlineDepth);
            clauses.Add(subPat.Term);
        }

        var combined = clauses.Count switch
        {
            0 => "true",
            1 => clauses[0],
            _ => $"(and {string.Join(" ", clauses)})"
        };
        return new SmtTypedTerm(combined, boolType);
    }

    /// <summary>
    /// The clauses of a positional pattern <c>x is (p1, p2)</c> on a value the null test has already admitted. A tuple's
    /// items are matched in order. A record's compiler-written <c>Deconstruct</c> (#203) is the one the compiler calls:
    /// each subpattern matches the member named like its out parameter, as <c>var (a, b) = x</c> reads it, behind the
    /// same gate (a hand-written, extension or framework <c>Deconstruct</c> is code the model does not follow, so it is
    /// refused). A null record never matches: the compiler tests for null before it calls <c>Deconstruct</c>.
    /// </summary>
    private List<string> LowerPositionalSubpatterns(SmtTypedTerm target, IRecursivePatternOperation recPat, IReadOnlyList<string> earlier,
        string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var subpatterns = recPat.DeconstructionSubpatterns;
        var parts = new SmtTypedTerm[subpatterns.Length];
        if (target.Type is not INamedTypeSymbol targetNamed)
        {
            throw new ContractLoweringException($"Unsupported positional pattern '{recPat.Syntax}': {StructuralModel.PositionalTupleOnlyReason}");
        }

        if (recPat.DeconstructSymbol is null)
        {
            // A tuple (or ITuple, which is refused): its items in order.
            var reason = targetNamed.IsTupleType ? _structure.Classify(targetNamed).PositionalMatch.Reason : StructuralModel.PositionalTupleOnlyReason;
            if (reason is null && (!_types.TryGetComposite(target.Type, out var tupComp) || tupComp!.Fields.Count != subpatterns.Length))
            {
                reason = StructuralModel.PositionalTupleOnlyReason;
            }
            if (reason is not null)
            {
                throw new ContractLoweringException($"Unsupported positional pattern '{recPat.Syntax}': {reason}");
            }
            _types.TryGetComposite(target.Type, out var tuple);
            for (var i = 0; i < parts.Length; i++)
            {
                parts[i] = new SmtTypedTerm($"({tuple!.Fields[i].AccessorName} {target.Term})", tuple.Fields[i].Type);
            }
        }
        else
        {
            // The call site's part: the Deconstruct the compiler chose is the record's own, with one out parameter per
            // subpattern; the type's part is the verdict, shared with deconstruction.
            if (recPat.DeconstructSymbol is not IMethodSymbol deconstruct || !_structure.IsCompilerDeconstruct(deconstruct) ||
                deconstruct.Parameters.Length != parts.Length || !deconstruct.Parameters.All(p => p.RefKind == RefKind.Out))
            {
                var declaring = (recPat.DeconstructSymbol as IMethodSymbol)?.ContainingType ?? targetNamed;
                throw new ContractLoweringException($"Unsupported positional pattern '{recPat.Syntax}': it {StructuralModel.NotModelledDeconstruct(declaring)}");
            }
            if (_structure.Classify(targetNamed).PositionalMatch.Reason is { } verdictReason)
            {
                throw new ContractLoweringException($"Unsupported positional pattern '{recPat.Syntax}': it {verdictReason}");
            }
            var record = _types.TryGetComposite(target.Type, out var rc) ? rc! : throw new ContractLoweringException(
                $"Unsupported positional pattern '{recPat.Syntax}': it {StructuralModel.NotModelledDeconstruct(deconstruct.ContainingType)}");
            for (var i = 0; i < parts.Length; i++)
            {
                // Each out parameter is the positional member the compiler's Deconstruct reads, found by symbol (#249),
                // never the field at the same position or a slot named like it.
                var field = StructuralModel.DeconstructedSlot(_compilation, record, deconstruct, deconstruct.Parameters[i], target.Type, out var why) ??
                    throw new ContractLoweringException($"Unsupported positional pattern '{recPat.Syntax}': it {why}");
                parts[i] = new SmtTypedTerm($"({field.AccessorName} {target.Term})", field.Type);
            }
        }

        var clauses = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            clauses.Add(LowerGuardedPattern(parts[i], subpatterns[i], AllOf(earlier.Concat(clauses).ToList()), gamma, env, emitObligations, inlineDepth).Term);
        }
        return clauses;
    }

    private SmtTypedTerm LowerConversion(
        IConversionOperation conv,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        // In the CFG the ?? arms and their conversions are separate operations;
        // do not reinterpret unsupported conversions (e.g. boxing) as identity.
        var inCoalesce = conv.Syntax.AncestorsAndSelf().Any(s => s.IsKind(SyntaxKind.CoalesceExpression));
        if (inCoalesce && conv.Conversion.IsUserDefined)
            throw new ContractLoweringException($"Unsupported user-defined conversion in '{conv.Syntax}' under ??.");
        if (LowerNullLiteralConversion(conv, inCoalesce) is { } nullLiteral)
            return nullLiteral;
        var inner = LowerExpression(conv.Operand, gamma, env, emitObligations, inlineDepth);
        if (conv.Type is { } castTarget && IsOpenSequenceInterface(inner.Type) && _types.GetSort(castTarget) != _types.GetSort(inner.Type))
        {
            // A cast from IReadOnlyList<T> to a collection may throw, and what it yields is not known (#152).
            ThrowIfOpenSequence(inner.Type, $"The cast '{conv.Syntax}'");
        }
        ThrowIfUncheckedCast(conv);
        if (TryLowerTupleConversion(conv, inner, gamma, emitObligations, inlineDepth, out var tupleConverted))
        {
            return tupleConverted;
        }
        if (conv.Conversion.IsUserDefined &&
            TryLowerWideIntegerOperator(conv.OperatorMethod, new[] { inner }, conv, gamma, emitObligations, out var wideConv))
        {
            return wideConv;
        }
        if (conv.Conversion.IsUserDefined &&
            TryLowerUserOperator(conv.OperatorMethod, new[] { inner }, gamma, conv.Syntax.GetLocation(), emitObligations, inlineDepth, out var userConv))
        {
            return userConv;
        }
        if (conv.Type is { } target)
        {
            if (TryFoldIntegralConstant(conv, out var foldedConv))
                return foldedConv;
            if (_nativeBits is null && InvolvesNativeInteger(inner.Type, target))
            {
                // A conversion to or from nint or nuint: at each width of the process (#194).
                var nativeInner = inner;
                return AtEachNativeWidth(gamma, g => LowerConversionTail(conv, nativeInner, target, inCoalesce, g, emitObligations));
            }
            return LowerConversionTail(conv, inner, target, inCoalesce, gamma, emitObligations);
        }
        return inner;
    }

    /// <summary>
    /// A conversion of the literal <see langword="null"/> to a typed target, or <see langword="null"/> when <paramref name="conv"/> is not one
    /// (the caller then lowers the operand as usual).
    /// </summary>
    private SmtTypedTerm? LowerNullLiteralConversion(IConversionOperation conv, bool inCoalesce)
    {
        if (conv.Operand is not ILiteralOperation litNull || !litNull.ConstantValue.HasValue || litNull.ConstantValue.Value is not null)
            return null;
        if (conv.Type is null)
            return null;
        if (_types.TryGetNullableInfo(conv.Type, out _, out var optId, out _))
            return new SmtTypedTerm($"opt-none-{optId}", conv.Type);
        if (conv.Type.SpecialType == SpecialType.System_String)
            return new SmtTypedTerm("str-null", conv.Type);
        if (_types.TryGetNullTerm(conv.Type, out var modelledNull))
            return new SmtTypedTerm(modelledNull, conv.Type);
        if (inCoalesce)
            throw new ContractLoweringException($"No SMT null representation for '{conv.Type}'.");
        if (conv.Type.IsReferenceType)
            return new SmtTypedTerm(GetOrDeclareNullRefTerm(conv.Type), conv.Type);
        return new SmtTypedTerm(_types.GetDefaultTerm(conv.Type), conv.Type);
    }

    private SmtTypedTerm LowerFlowCapture(
        IFlowCaptureOperation cap,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        if (TryLowerEnumeratorCapture(cap, gamma, env, emitObligations, inlineDepth, out var enumeratorStart))
            return enumeratorStart;
        var capVal = LowerExpression(cap.Value, gamma, env, emitObligations, inlineDepth);
        var capSsa = BindSsaValue("cap", capVal);
        env.Captures[cap.Id] = capSsa;
        env.CaptureAliasChoices.Remove(cap.Id);
        RecordCaptureAlias(cap, env);
        return capSsa;
    }

    /// <summary>What a capture of <paramref name="cap"/> stands for: the local or parameter it copies, or the choice of them.</summary>
    private static void RecordCaptureAlias(IFlowCaptureOperation cap, BlockEnv env)
    {
        if (cap.Value is ILocalReferenceOperation capLoc)
            env.CaptureAliases[cap.Id] = capLoc.Local;
        else if (cap.Value is IParameterReferenceOperation capParam)
            env.CaptureAliases[cap.Id] = capParam.Parameter;
        else if (cap.Value is IFlowCaptureReferenceOperation innerCap && env.CaptureAliases.TryGetValue(innerCap.Id, out var innerAlias))
            env.CaptureAliases[cap.Id] = innerAlias;
        else if (cap.Value is IFlowCaptureReferenceOperation innerChoiceCap && env.CaptureAliasChoices.TryGetValue(innerChoiceCap.Id, out var innerChoices))
        {
            env.CaptureAliases.Remove(cap.Id);
            env.CaptureAliasChoices[cap.Id] = innerChoices;
        }
        else
            env.CaptureAliases.Remove(cap.Id);
    }

    /// <summary>
    /// The operator fallback shared by compound assignment, ++/-- and a unary operator: a Half operator, then a wide-integer
    /// one, then a user-defined one, in that order (the first that applies wins). <see langword="null"/> when none applies.
    /// </summary>
    private SmtTypedTerm? TryLowerOperatorOverload(
        IMethodSymbol? method,
        IReadOnlyList<SmtTypedTerm> operands,
        IOperation op,
        string gamma,
        bool emitObligations,
        int inlineDepth)
    {
        if (TryLowerHalfOperator(method, operands, op.Type!, gamma, op.Syntax.GetLocation(), emitObligations, op.Syntax.ToString(), out var half))
            return half;
        if (TryLowerWideIntegerOperator(method, operands, op, gamma, emitObligations, out var wide))
            return wide;
        if (TryLowerUserOperator(method, operands, gamma, op.Syntax.GetLocation(), emitObligations, inlineDepth, out var user))
            return user;
        return null;
    }

    private SmtTypedTerm LowerCompoundAssignment(
        ICompoundAssignmentOperation ca,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var curTarget = LowerConcatenatedOperand(ca, ca.Target, gamma, env, emitObligations, inlineDepth);
        var rhsVal = LowerConcatenatedOperand(ca, ca.Value, gamma, env, emitObligations, inlineDepth);
        var combined = TryLowerOperatorOverload(ca.OperatorMethod, new[] { curTarget, rhsVal }, ca, gamma, emitObligations, inlineDepth)
            ?? LowerBuiltInCompound(ca, curTarget, rhsVal, gamma, emitObligations);
        var combinedSsa = BindSsaValue("assign", combined);
        AssignTarget(ca.Target, combinedSsa, env);
        return combinedSsa;
    }

    private SmtTypedTerm LowerBuiltInCompound(
        ICompoundAssignmentOperation ca,
        SmtTypedTerm curTarget,
        SmtTypedTerm rhsVal,
        string gamma,
        bool emitObligations)
    {
        var caChecked = MustNotOverflow(ca.Syntax, ca.IsChecked);
        SmtTypedTerm CompoundAt(string g)
        {
            if (!TryLowerIntegralUpdate(ca.OperatorKind, ca.Target.Type ?? ca.Type!, curTarget, rhsVal, ca.Value, caChecked, g, ca.Syntax.GetLocation(), emitObligations, out var c))
            {
                c = LowerCompoundOperator(ca, curTarget, rhsVal, g, emitObligations, caChecked);
            }

            return c;
        }

        return InvolvesNativeInteger(ca.Target.Type, ca.Type, rhsVal.Type) ? AtEachNativeWidth(gamma, CompoundAt) : CompoundAt(gamma);
    }

    private SmtTypedTerm LowerIncrementOrDecrement(
        IIncrementOrDecrementOperation inc,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var prev = LowerExpression(inc.Target, gamma, env, emitObligations, inlineDepth);
        var next = TryLowerOperatorOverload(inc.OperatorMethod, new[] { prev }, inc, gamma, emitObligations, inlineDepth);
        if (next is null)
        {
            next = InvolvesNativeInteger(inc.Target.Type, inc.Type)
                ? LowerNativeIncrement(inc, prev, gamma, emitObligations)
                : LowerBuiltInIncrement(inc, prev, gamma, emitObligations);
        }
        var nextSsa = BindSsaValue("inc", next);
        AssignTarget(inc.Target, nextSsa, env);
        return inc.IsPostfix ? prev : nextSsa;
    }

    /// <summary>nint++ and nuint--: at each width of the process (#194).</summary>
    private SmtTypedTerm LowerNativeIncrement(IIncrementOrDecrementOperation inc, SmtTypedTerm prev, string gamma, bool emitObligations)
    {
        var nativeKind = inc.Kind == OperationKind.Increment ? BinaryOperatorKind.Add : BinaryOperatorKind.Subtract;
        var nativeChecked = MustNotOverflow(inc.Syntax, inc.IsChecked);
        return AtEachNativeWidth(gamma, g =>
            TryLowerIntegralUpdate(nativeKind, inc.Target.Type ?? inc.Type!, prev, null, null, nativeChecked, g, inc.Syntax.GetLocation(), emitObligations, out var n)
                ? n
                : throw new ContractLoweringException($"Unsupported '{inc.Syntax}' on '{inc.Type}'."));
    }

    private SmtTypedTerm LowerBuiltInIncrement(IIncrementOrDecrementOperation inc, SmtTypedTerm prev, string gamma, bool emitObligations)
    {
        var binKind = inc.Kind == OperationKind.Increment ? BinaryOperatorKind.Add : BinaryOperatorKind.Subtract;
        var incChecked = MustNotOverflow(inc.Syntax, inc.IsChecked);
        if (TryLowerIntegralUpdate(binKind, inc.Target.Type ?? inc.Type!, prev, null, null, incChecked, gamma, inc.Syntax.GetLocation(), emitObligations, out var next))
            return next;
        var incSort = _types.GetSort(inc.Type!);
        var one = inc.Type!.TypeKind == TypeKind.Enum
            ? new SmtTypedTerm("1", inc.Type)
            : SmtFloat.IsFloatSort(incSort)
                ? new SmtTypedTerm(SmtFloat.Literal(1.0, incSort), inc.Type)
                : incSort == "Real"
                    ? new SmtTypedTerm("1.0", inc.Type)
                    : new SmtTypedTerm(_translator.FormatIntLiteral(1, inc.Type!.SpecialType == SpecialType.System_Int64 ? 64 : 32), inc.Type);
        return LowerBinaryOperator(binKind, prev, one, inc.Type, gamma, inc.Syntax.GetLocation(), emitObligations,
            checkOverflow: incChecked);
    }

    private SmtTypedTerm LowerUnary(
        IUnaryOperation un,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var uOp = LowerExpression(un.Operand, gamma, env, emitObligations, inlineDepth);
        if (TryFoldIntegralConstant(un, out var foldedUnary))
            return foldedUnary;
        if (TryLowerOperatorOverload(un.OperatorMethod, new[] { uOp }, un, gamma, emitObligations, inlineDepth) is { } overloaded)
            return overloaded;
        if (_nativeBits is null && InvolvesNativeInteger(un.Type, uOp.Type))
        {
            // -x and ~x on nint and nuint: at each width of the process (#194).
            var nativeOperand = uOp;
            return AtEachNativeWidth(gamma, g => LowerBuiltInUnary(un, nativeOperand, g, emitObligations));
        }
        return LowerBuiltInUnary(un, uOp, gamma, emitObligations);
    }

    private SmtTypedTerm LowerBinary(
        IBinaryOperation bin,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        if (!bin.IsLifted && TryFoldIntegralConstant(bin, out var foldedBinary))
            return foldedBinary;
        // s.KeyComparer == EqualityComparer<T>.Default: whether the collection uses the default comparer (#267).
        if (TryLowerComparerIsDefault(bin, gamma, env, emitObligations, inlineDepth, out var comparerIsDefault))
            return comparerIsDefault;
        if (bin.IsLifted)
            return LowerLiftedComparison(bin, gamma, env, emitObligations, inlineDepth);
        if (bin.OperatorKind == BinaryOperatorKind.ConditionalAnd)
        {
            var lAnd = LowerExpression(bin.LeftOperand, gamma, env, emitObligations, inlineDepth);
            var rAnd = LowerConditionalOperand(bin.RightOperand, gamma, lAnd.Term, env, emitObligations, inlineDepth);
            return new SmtTypedTerm($"(and {lAnd.Term} {rAnd.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
        }
        if (bin.OperatorKind == BinaryOperatorKind.ConditionalOr)
        {
            var lOr = LowerExpression(bin.LeftOperand, gamma, env, emitObligations, inlineDepth);
            var rOr = LowerConditionalOperand(bin.RightOperand, gamma, $"(not {lOr.Term})", env, emitObligations, inlineDepth);
            return new SmtTypedTerm($"(or {lOr.Term} {rOr.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
        }
        var lhs = LowerConcatenatedOperand(bin, bin.LeftOperand, gamma, env, emitObligations, inlineDepth);
        var rhs = LowerConcatenatedOperand(bin, bin.RightOperand, gamma, env, emitObligations, inlineDepth);
        // Unlike the unary and compound chains, a user ==/!= is tried between the wide-integer and the user operator.
        if (TryLowerHalfOperator(bin.OperatorMethod, new[] { lhs, rhs }, bin.Type!, gamma, bin.Syntax.GetLocation(), emitObligations, bin.Syntax.ToString(), out var halfBin))
            return halfBin;
        if (TryLowerWideIntegerOperator(bin.OperatorMethod, new[] { lhs, rhs }, bin, gamma, emitObligations, out var wideBin))
            return wideBin;
        if (bin.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals &&
            TryLowerUserEquality(bin, lhs, rhs, gamma, emitObligations, inlineDepth, out var userEq))
            return userEq;
        if (TryLowerUserOperator(bin.OperatorMethod, new[] { lhs, rhs }, gamma, bin.Syntax.GetLocation(), emitObligations, inlineDepth, out var userBin))
            return userBin;
        return LowerBinaryOperation(bin, lhs, rhs, gamma, emitObligations);
    }

    private SmtTypedTerm LowerPropertyReference(
        IPropertyReferenceOperation propRef,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var prop = propRef.Property;

        if (TryLowerEnumeratorCurrent(propRef, env, out var currentItem))
        {
            return currentItem;
        }

        // A getter of another assembly runs its code there: relied on only when that assembly recorded it as checked (#250).
        RequireCheckedCode(prop.GetMethod);

        if (prop.IsIndexer && propRef.Instance is not null && propRef.Arguments.Length == 1 && IsModelledFrameworkIndexer(prop))
        {
            var recv = LowerExpression(propRef.Instance, gamma, env, emitObligations, inlineDepth);
            var arg = LowerExpression(propRef.Arguments[0].Value, gamma, env, emitObligations, inlineDepth);
            if (TryLowerBclIndexer(propRef, recv, arg, gamma, emitObligations, out var indexed))
            {
                return indexed;
            }
        }

        if (propRef.Instance is null)
        {
            if (TryLowerStaticPropertyRead(propRef, gamma, emitObligations, inlineDepth, out var staticRead))
            {
                return staticRead;
            }
        }
        else
        {
            var recv = LowerExpression(propRef.Instance, gamma, env, emitObligations, inlineDepth);
            if (_types.TryGetNullableInfo(recv.Type, out _, out _, out _))
                recv = ShareTerm("nullable", recv);
            ThrowIfOpenSequence(recv.Type, $"'{propRef.Syntax}'");
            CheckReceiverNotNull(recv, propRef.Instance, propRef.Syntax, "Member access", gamma, emitObligations);
            CheckStringReceiverNotNull(propRef, recv, gamma, emitObligations);
            return LowerInstancePropertyRead(propRef, recv, gamma, env, emitObligations, inlineDepth);
        }

        if (!emitObligations)
            throw new ContractLoweringException($"Unsupported property reference '{prop.Name}' in specification.");
        return BindSsaValue("prop", new SmtTypedTerm(_types.GetDefaultTerm(prop.Type), prop.Type), isFreshFreeSymbol: true);
    }

    /// <summary>A property read of a string, or the Length of a string alias, throws when the string is null: that is checked here.</summary>
    private void CheckStringReceiverNotNull(IPropertyReferenceOperation propRef, SmtTypedTerm recv, string gamma, bool emitObligations)
    {
        var prop = propRef.Property;
        if (ChecksThrowingOperations(emitObligations))
        {
            if (recv.Type.SpecialType == SpecialType.System_String)
            {
                EmitStringNonNullObligation(recv, $"Receiver must be non-null for '{propRef.Syntax}'", propRef.Syntax.GetLocation(), gamma);
            }
            else if (prop.Name == "Length" &&
                     SmtTypeSystem.TryGetConstrainedUnderlying(recv.Type, out var aliasUnderlying) &&
                     aliasUnderlying!.SpecialType == SpecialType.System_String)
            {
                // A string alias's generated Length reads Value.Length, which throws when Value is null (#145).
                EmitStringNonNullObligation(_translator.UnwrapRefinedIfApplicable(recv),
                    $"Value must be non-null for '{propRef.Syntax}'", propRef.Syntax.GetLocation(), gamma);
            }
        }
    }

    /// <summary>A static property: a framework member, Unit.Value, an auto-property's stored value, or a proved getter. False when it is a trusted getter that has no model.</summary>
    private bool TryLowerStaticPropertyRead(IPropertyReferenceOperation propRef, string gamma, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        var prop = propRef.Property;
        if (prop.ContainingType is not null &&
            TryLowerBclStaticMember(prop, prop.Type, propRef.Syntax.GetLocation(), emitObligations, out var calStatic))
        {
            result = calStatic;
            return true;
        }
        var containing = Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(prop.ContainingType);
        if (containing == "Verifiable.Contracts.Unit" && prop.Name == "Value")
        {
            result = new SmtTypedTerm(_types.GetDefaultTerm(prop.Type), prop.Type);
            return true;
        }
        if (emitObligations && StaticAutoPropertyBackingField(prop) is { } backing)
        {
            result = ReadStaticAutoProperty(prop, backing, propRef);
            return true;
        }
        if (prop.GetMethod is { } staticGetter && VerifiableSymbolHelpers.IsProved(staticGetter))
        {
            result = LowerProvedStaticGetter(staticGetter, propRef, gamma, emitObligations, inlineDepth);
            return true;
        }
        if (!VerifiableSymbolHelpers.IsTrustedPropertyGetter(prop))
        {
            throw new ContractLoweringException($"Static property '{prop.ContainingType?.Name}.{prop.Name}' is not [Verifiable] and cannot be modeled.");
        }
        result = null!;
        return false;
    }

    /// <summary>The value a static auto-property holds: known only to have its type, and the same value at each read of a readonly one.</summary>
    private SmtTypedTerm ReadStaticAutoProperty(IPropertySymbol prop, IFieldSymbol backing, IPropertyReferenceOperation propRef)
    {
        // A static auto-property holds what its initializer stored, or default: nothing checked that against its
        // type's rules, so it is read like a static readonly field, which is only known to have its type (#145).
        if (_inQuantifierDepth == 0)
        {
            if (!_staticReadonlyFields.TryGetValue(backing, out var cachedProp))
            {
                cachedProp = BindSsaValue("sprop", new SmtTypedTerm(_types.GetDefaultTerm(prop.Type), prop.Type), isFreshFreeSymbol: true);
                AssumeAnnotatedNotNull(cachedProp, propRef.Syntax.GetLocation());
                if (backing.IsReadOnly) _staticReadonlyFields[backing] = cachedProp;
            }
            return cachedProp;
        }
        return BindSsaValue("sprop", new SmtTypedTerm(_types.GetDefaultTerm(prop.Type), prop.Type), isFreshFreeSymbol: true);
    }

    /// <summary>A proved static getter, lowered as a helper call; it is refused when it is already being expanded.</summary>
    private SmtTypedTerm LowerProvedStaticGetter(IMethodSymbol staticGetter, IPropertyReferenceOperation propRef, string gamma, bool emitObligations, int inlineDepth)
    {
        var prop = propRef.Property;
        if (!_expandingCalls.Add(staticGetter.OriginalDefinition))
        {
            throw new ContractLoweringException($"Recursive specification expansion of '{prop.Name}' is not supported.");
        }
        try
        {
            return LowerHelperCall(staticGetter, null, Array.Empty<SmtTypedTerm>(), gamma, propRef.Syntax.GetLocation(), emitObligations, inlineDepth);
        }
        finally
        {
            _expandingCalls.Remove(staticGetter.OriginalDefinition);
        }
    }

    /// <summary>
    /// True when a value of <paramref name="type"/> (as generic code declares it) may hold a value of a type parameter: the
    /// type parameter itself, an array of one, or a generic type with a stored field whose type depends on its type
    /// parameters (an item, an element, a <c>Lo</c> of an <c>Interval&lt;T&gt;</c>). Such a part was checked where the code
    /// was verified against a type parameter, which has no rules, so a caller does not assume the rules of the type
    /// argument of it (#145). A type parameter that no stored field depends on (the unit of a <c>Quantity&lt;TUnit&gt;</c>)
    /// changes no rule, so the rules of the type are assumed (#203).
    /// </summary>
    private static bool MentionsTypeParameter(ITypeSymbol type) => HoldsTypeParameterValue(type, 0);

    private static bool HoldsTypeParameterValue(ITypeSymbol type, int depth)
    {
        if (depth > 8) return SmtTypeSystem.MentionsTypeParameter(type);
        switch (type)
        {
            case ITypeParameterSymbol:
                return true;
            case IArrayTypeSymbol array:
                return HoldsTypeParameterValue(array.ElementType, depth + 1);
            case INamedTypeSymbol named when SmtTypeSystem.MentionsTypeParameter(named):
                if (named.ContainingType is { } outer && SmtTypeSystem.MentionsTypeParameter(outer)) return true;
                // A framework type (a collection, a nullable, a tuple) holds its type arguments; so does any type whose
                // fields this compilation cannot see.
                if (StructuralModel.IsFrameworkType(named) || named.IsTupleType || named.DeclaringSyntaxReferences.Length == 0) return true;
                var definition = named.OriginalDefinition;
                for (var i = 0; i < named.TypeArguments.Length; i++)
                {
                    if (!SmtTypeSystem.MentionsTypeParameter(named.TypeArguments[i])) continue;
                    var parameter = definition.TypeParameters[i];
                    if (definition.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic && Mentions(f.Type, parameter))) return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>True when <paramref name="type"/> mentions <paramref name="parameter"/> anywhere.</summary>
    private static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol tp => SymbolEqualityComparer.Default.Equals(tp, parameter),
        IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(a => Mentions(a, parameter)) ||
                                  (named.ContainingType is { } outer && Mentions(outer, parameter)),
        _ => false,
    };

    /// <summary>The compiler's backing field of a static property whose getter is <c>get;</c>, or null.</summary>
    private static IFieldSymbol? StaticAutoPropertyBackingField(IPropertySymbol prop)
    {
        if (!prop.IsStatic || prop.GetMethod is null || prop.ContainingType is null) return null;
        // A partial property's defining part (`static partial int P { get; }`) is not its getter (#252).
        if (VerifiableSymbolHelpers.IsPartialMember(prop)) return null;
        if (prop.GetMethod.DeclaringSyntaxReferences.Length == 0 ||
            prop.GetMethod.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not AccessorDeclarationSyntax { Body: null, ExpressionBody: null }))
        {
            return null;
        }
        return prop.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(f => f.IsStatic && SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, prop));
    }

    /// <summary>Terms known to be non-null objects: built here, or trusted on entry. No obligation is needed for them.</summary>
    private readonly HashSet<string> _knownNonNullTerms = new(StringComparer.Ordinal);

    /// <summary>
    /// Reading a member of, calling a method on, or copying (<c>with</c>) a null reference throws, so the receiver must be
    /// proved non-null under the path condition, like any other check (#150). A class or record is modelled with a null
    /// case of its own, so the check is made whatever the receiver's static annotation says (<c>x!</c> only silences the
    /// compiler). Other reference types (collections, arrays) have no null case: for them a receiver that the nullable
    /// annotations say may be null is checked against the null constant, and others are trusted.
    /// </summary>
    private void CheckReceiverNotNull(SmtTypedTerm recv, IOperation? instance, SyntaxNode at, string what, string gamma, bool emitObligations)
    {
        if (!recv.Type.IsReferenceType || recv.Type.SpecialType == SpecialType.System_String || _knownNonNullTerms.Contains(recv.Term))
            return;
        if (instance is IInstanceReferenceOperation)
            return; // `this` is never null; an inlined body's receiver was checked where it was read.
        if (IsKnownNonNullElementRead(instance))
            return; // The element of a list whose elements keep their type's rules, which say it is not null (EmitElementAssumptionsIfTrusted).

        var valueType = ReceiverValueType(recv, instance);
        if (valueType.IsValueType && valueType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
            return; // A boxed struct is never null.

        string nullTerm;
        if (valueType is ITypeParameterSymbol typeParameter && _types.Resolve(typeParameter) is ITypeParameterSymbol)
        {
            // A value of a type parameter is not taken as not null on what C#'s analysis says of it (#268): the goal is
            // always set. It holds of the method's own parameters where their type argument is not nullable (the premises
            // of WithTypeParameterPremises: every caller proves it), and of the values the model knows are not null: what
            // a verified method returns, a field, an element (AssumeTypeParameterValueNotNull). Not of a value an oblivious
            // member gives (CheckNotForgedByObliviousDeclaration refuses that), or of `default!`.
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("Precondition", $"Receiver must be non-null for '{at}'", at.GetLocation(), gamma,
                    WithTypeParameterPremises($"(not {TypeParameterReceiverNullTest(recv, typeParameter, at)})"), $"{what} '{at}' throws when the receiver is null.");
            }

            return;
        }

        // The receiver is checked always, not where C#'s analysis says it may be null: that analysis takes what code
        // without annotations gives as not null (#268). A record, a class and an immutable collection have a null of their
        // own, and one known not to be null (a parameter, a field, a collection built here) proves it. A value of another
        // reference type (an array, an interface, object, a delegate) has no modelled null, and a member read on one is
        // refused in verified code (VER002, VER006, VER101), so its null is not looked at.
        if (_types.TryGetNullTerm(valueType, out var modelledNull))
        {
            nullTerm = modelledNull;
        }
        else if (TryGetCollectionCount(recv.Type, out _))
        {
            if (IsBuiltCollection(recv))
                return;
            nullTerm = GetOrDeclareNullRefTerm(recv.Type);
        }
        else
        {
            return;
        }

        if (ChecksThrowingOperations(emitObligations))
        {
            // A value of a type parameter converted to its constraint (`Shape s = x`) is null where the value is: the
            // premises on the method's own parameters of a type parameter hold here too.
            EmitSafetyObligation("Precondition", $"Receiver must be non-null for '{at}'", at.GetLocation(), gamma,
                WithTypeParameterPremises($"(not (= {recv.Term} {nullTerm}))"), $"{what} '{at}' throws when the receiver is null.");
        }
    }

    /// <summary>
    /// The type whose null a receiver has. A reference or boxing conversion keeps the operand's term (see ConvertTo), so
    /// its null case is the operand's; an upcast to a base class makes a term of the base class, whose null is the
    /// operand's null (#243): the value's own null case is the one to test.
    /// </summary>
    private ITypeSymbol ReceiverValueType(SmtTypedTerm recv, IOperation? instance)
    {
        var valueType = recv.Type;
        for (var op = instance;
             op is IConversionOperation { Conversion.IsUserDefined: false, Type.IsReferenceType: true } conv && conv.Operand.Type is { } operandType;
             op = conv.Operand)
        {
            if (_types.GetSort(operandType) == _types.GetSort(valueType) || _types.IsProperBaseClass(operandType, valueType)) break;
            valueType = operandType;
        }

        return valueType;
    }

    /// <summary>
    /// The null test of a receiver whose value is of the type parameter <paramref name="typeParameter"/>: the value itself,
    /// or its conversion to a class it is constrained to, which is null exactly where the value is (<see cref="TryLowerTypeParameterUpcast"/>).
    /// </summary>
    private string TypeParameterReceiverNullTest(SmtTypedTerm recv, ITypeParameterSymbol typeParameter, SyntaxNode at)
    {
        if (recv.Type is ITypeParameterSymbol own)
        {
            return TypeParameterNullTest(recv, own);
        }

        if (_types.TryGetNullTerm(recv.Type, out var upcastNull))
        {
            return $"(= {recv.Term} {upcastNull})";
        }

        throw new ContractLoweringException($"The receiver of '{at}' is a '{typeParameter.Name}', which may be null, and its null cannot be followed here.");
    }

    private SmtTypedTerm LowerFieldReference(
        IFieldReferenceOperation fieldRef,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var field = fieldRef.Field;
        if (fieldRef.Instance is null)
        {
            if (field.ContainingType is not null &&
                TryLowerBclStaticMember(field, field.Type, fieldRef.Syntax.GetLocation(), emitObligations, out var calStatic))
            {
                return calStatic;
            }
            var containing = field.ContainingType?.OriginalDefinition.ToDisplayString() ?? string.Empty;
            if (field.HasConstantValue)
            {
                return FormatConstantScalarValue(field.ConstantValue, field.Type);
            }
            if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(field.ContainingType), "Verifiable.Contracts.Unit", StringComparison.Ordinal) && string.Equals(field.Name, "Value", StringComparison.Ordinal))
            {
                return new SmtTypedTerm(_types.GetDefaultTerm(field.Type), field.Type);
            }
            return LowerOpaqueStaticField(field, fieldRef.Syntax.GetLocation(), emitObligations);
        }

        var recv = LowerExpression(fieldRef.Instance, gamma, env, emitObligations, inlineDepth);
        CheckReceiverNotNull(recv, fieldRef.Instance, fieldRef.Syntax, "Field access", gamma, emitObligations);
        return TryLowerBclFieldRead(field, recv, gamma, emitObligations, inlineDepth, out var tupleItem)
            ? tupleItem
            : ResolveMemberAccess(recv, field, emitObligations, inlineDepth, gamma);
    }

    /// <summary>
    /// The getter that runs on a value of exactly <paramref name="type"/> for <paramref name="getter"/>: its most-derived
    /// override, or the interface implementation. Generic code binds a member of a generic interface over its own type
    /// parameters (<c>IGet&lt;U&gt;.V</c>); expanded for a type argument, it is the member of the interface that
    /// <paramref name="type"/> implements, and of only one construction of it.
    /// </summary>
    private static IMethodSymbol? GetterImplementation(ITypeSymbol type, IMethodSymbol getter)
    {
        if (ExactImplementation(type, getter) is { } found)
        {
            return found;
        }

        if (getter.ContainingType is not { TypeKind: TypeKind.Interface, IsGenericType: true } generic)
        {
            return null;
        }

        var constructions = type.AllInterfaces
            .Where(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, generic.OriginalDefinition))
            .ToList();
        if (constructions.Count != 1)
        {
            return null;
        }

        var member = constructions[0].GetMembers(getter.Name).OfType<IMethodSymbol>()
            .SingleOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, getter.OriginalDefinition));
        return member is null ? null : ExactImplementation(type, member);
    }

    /// <summary>
    /// For <c>base.X</c>, the base type, whose implementation of <c>X</c> runs without virtual dispatch; null for any other
    /// receiver. Roslyn types the <c>base</c> reference as the base type.
    /// </summary>
    internal static ITypeSymbol? BaseAccessType(IOperation? instance) =>
        instance is IInstanceReferenceOperation { Syntax: BaseExpressionSyntax, Type: { } baseType } ? baseType : null;

    /// <summary>
    /// The value of <paramref name="member"/>, the member the compiler bound, read on <paramref name="receiver"/>. C# binds
    /// a member statically, to the declaring type the compiler chose, so the member is never looked up again by its name
    /// on the receiver's type, which may be a derived type (a base method run on a derived object, generic code expanded
    /// for a type argument) that hides it with a member of the same name (#249). Only a virtual member is dispatched: to
    /// its implementation on the receiver's type when that is known exactly, or, for <c>base.X</c>, on the base type
    /// (<paramref name="baseType"/>), which runs without dispatch.
    /// </summary>
    private SmtTypedTerm ResolveMemberAccess(SmtTypedTerm receiver, ISymbol member, bool emitObligations, int inlineDepth, string gamma = "true", ITypeSymbol? baseType = null)
    {
        var memberName = member.Name;

        // A virtual or abstract property (a stored auto-property too) may be overridden: what is read is known only when
        // the receiver's type is a sealed class or a struct (#150), or for `base.X`. Otherwise the getter that runs is not
        // known, and may be code nobody checked (in a type derived in another assembly) that throws or breaks the
        // property's type, so the read is refused like a virtual call (#250).
        if (member is IPropertySymbol { IsStatic: false } bound && IsOverridable(bound))
        {
            if (PropertyThatRuns(receiver, bound, baseType) is not { } implementation)
            {
                return ReadUnknownOverridableProperty(receiver, bound);
            }

            member = implementation;
        }

        if (TryReadModelledMember(receiver, memberName, gamma, out var direct, member))
        {
            return direct;
        }

        // A member of a generic type has the type arguments of the receiver's value, not of its static type (#347).
        var prop = member is IPropertySymbol property ? _translator.MemberAsKnownOn(property, receiver.Type) : null;
        // The getter that runs, of another assembly, is relied on only when that assembly recorded it as checked (#250).
        RequireCheckedCode(prop?.GetMethod);
        if (prop is not null && inlineDepth < 8 &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, prop, out _, out var bodyOp))
        {
            return LowerPropertyBody(prop, bodyOp!, receiver, gamma, emitObligations, inlineDepth);
        }

        if (prop?.GetMethod is { } instGetter && VerifiableSymbolHelpers.IsProved(instGetter))
        {
            if (!_expandingCalls.Add(instGetter.OriginalDefinition))
            {
                throw new ContractLoweringException($"Recursive specification expansion of '{prop.Name}' is not supported.");
            }
            try
            {
                return LowerHelperCall(instGetter, receiver, Array.Empty<SmtTypedTerm>(), gamma, Location.None, emitObligations, inlineDepth);
            }
            finally
            {
                _expandingCalls.Remove(instGetter.OriginalDefinition);
            }
        }

        if (prop is { IsStatic: false, IsIndexer: false, GetMethod: not null } &&
            CrossAssemblyContractCache.IsForeign(_compilation, prop) &&
            _types.TryGetComposite(receiver.Type, out _))
        {
            // A computed property of another assembly whose body is not exported (#107): the getter may read state the
            // model does not hold, or differ between reads, so each read is a fresh value of its type. Types with a
            // model of their own (strings, collections, calendar types) are not composites and keep it.
            return BindSsaValue("prop_" + SmtTypeSystem.SymbolPart(prop.Name),
                new SmtTypedTerm(_types.GetDefaultTerm(prop.Type), prop.Type), isFreshFreeSymbol: true);
        }

        throw new ContractLoweringException($"Member '{memberName}' not found or unsupported on '{receiver.Type.Name}'.");
    }

    /// <summary>
    /// The value of the computed property <paramref name="prop"/> on <paramref name="receiver"/>: its body, lowered as user
    /// code run at the access (its checks, a division or an index, belong to the caller). The body is the value the getter
    /// returns with C#'s conversion to the property's type (#304), so it has the property's type; a value of another sort is
    /// one nothing converted, and is refused rather than read at the wrong sort.
    /// </summary>
    private SmtTypedTerm LowerPropertyBody(IPropertySymbol prop, IOperation body, SmtTypedTerm receiver, string gamma, bool emitObligations, int inlineDepth)
    {
        using var propTypeArguments = _types.PushTypeArguments(prop);
        var propEnv = new BlockEnv { ThisOverride = receiver };
        var propValue = LowerExpression(body, gamma, propEnv, emitObligations, inlineDepth + 1);
        var propType = _types.Resolve(prop.Type);
        if (!string.Equals(_types.GetSort(propValue.Type), _types.GetSort(propType), StringComparison.Ordinal))
        {
            throw new ContractLoweringException(
                $"The body of '{prop.ContainingType?.Name}.{prop.Name}' gives a '{propValue.Type.Name}', not a '{propType.Name}', so its value cannot be read here.");
        }

        // The property's type with its type arguments, which are the receiver's value's (#347), and no part the body's value
        // does not have.
        return propTypeArguments is null ? propValue : new SmtTypedTerm(propValue.Term, _translator.PartsAsKnown(propValue.Type, propType));
    }

    /// <summary>
    /// The property whose getter runs when the overridable <paramref name="bound"/> is read on <paramref name="receiver"/>:
    /// its implementation on the receiver's type when that is known exactly, or on <paramref name="baseType"/> for
    /// <c>base.X</c>. Null when the runtime type is not known (<see cref="ReadUnknownOverridableProperty"/>).
    /// </summary>
    private IPropertySymbol? PropertyThatRuns(SmtTypedTerm receiver, IPropertySymbol bound, ITypeSymbol? baseType)
    {
        var runsOn = baseType ?? (IsExactType(receiver.Type) ? receiver.Type : null);
        if (runsOn is null)
        {
            return null;
        }

        // The getter that runs: an override may replace the getter alone (`override int X => 7` over an auto-property).
        if (bound.GetMethod is not { } boundGetter ||
            GetterImplementation(_types.Resolve(runsOn), boundGetter) is not { AssociatedSymbol: IPropertySymbol implementation })
        {
            throw new ContractLoweringException($"The implementation of '{bound.ContainingType?.Name}.{bound.Name}' on '{runsOn.Name}' is not known here.");
        }

        return implementation;
    }

    /// <summary>Whether <paramref name="indexer"/> is one of the framework indexers the manifest models (<see cref="TryLowerBclIndexer"/>).</summary>
    private static bool IsModelledFrameworkIndexer(IPropertySymbol indexer) =>
        BclRegistry.TryResolve(indexer, out var entry, out _) && entry.Model is BclModel.ImmutableIndexer or BclModel.StringIndexer or BclModel.SpanMember;

    /// <summary>The value of the instance property or indexer <paramref name="propRef"/> reads on <paramref name="recv"/>, whose null was checked.</summary>
    private SmtTypedTerm LowerInstancePropertyRead(IPropertyReferenceOperation propRef, SmtTypedTerm recv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var prop = propRef.Property;
        if (prop.IsIndexer)
        {
            return LowerIndexerRead(propRef, recv, gamma, env, emitObligations, inlineDepth);
        }

        return TryLowerBclPropertyRead(prop, recv, gamma, propRef.Syntax, emitObligations, inlineDepth, out var modelledRead)
            ? modelledRead
            : ResolveMemberAccess(recv, prop, emitObligations, inlineDepth, gamma, BaseAccessType(propRef.Instance));
    }

    /// <summary>
    /// A read of an indexer the manifest does not model, a user-written one (#271): its arguments are lowered in C#'s order
    /// (each with its own checks and its hand-off goal, <see cref="HandOffTarget"/>) and bound to the getter's parameters, as
    /// for a method call, so the getter's contract and body read them. They used to be dropped: a contract that read one was
    /// refused, and the arguments of an indexer with more than one parameter were never checked.
    /// </summary>
    private SmtTypedTerm LowerIndexerRead(IPropertyReferenceOperation propRef, SmtTypedTerm receiver, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var evaluated = new List<(int Ordinal, SmtTypedTerm Value)>(propRef.Arguments.Length);
        foreach (var arg in propRef.Arguments)
        {
            var value = LowerExpression(arg.Value, gamma, env, emitObligations, inlineDepth);
            evaluated.Add((arg.Parameter?.Ordinal ?? evaluated.Count, _translator.ConvertTo(value, arg.Parameter?.Type ?? value.Type)));
        }

        var indexer = propRef.Property;
        if (IsOverridable(indexer))
        {
            if (PropertyThatRuns(receiver, indexer, BaseAccessType(propRef.Instance)) is not { } implementation)
            {
                return ReadUnknownOverridableProperty(receiver, indexer);
            }

            indexer = implementation;
        }

        // The getter that runs, of another assembly, is relied on only when that assembly recorded it as checked (#250).
        RequireCheckedCode(indexer.GetMethod);
        if (indexer.GetMethod is not { } getter || !VerifiableSymbolHelpers.IsProved(getter))
        {
            throw new ContractLoweringException($"The indexer of '{receiver.Type.Name}' is not [Verifiable], so what it returns is not known.");
        }

        var args = evaluated.OrderBy(a => a.Ordinal).Select(a => a.Value).ToList();
        return LowerHelperCallOnce(getter, receiver, args, gamma, propRef.Syntax.GetLocation(), emitObligations, inlineDepth);
    }

    /// <summary>
    /// The read of the overridable property <paramref name="bound"/> on <paramref name="receiver"/>, whose runtime type is not
    /// known exactly: a fresh value for a framework property, otherwise refused.
    /// </summary>
    private SmtTypedTerm ReadUnknownOverridableProperty(SmtTypedTerm receiver, IPropertySymbol bound)
    {
        // A framework interface's or class's property is the manifest's to trust (#131): its read is a fresh
        // value of its type that nothing is known about, its body and contract unused.
        if (Verifiable.Shared.CheckedCodeRules.IsFramework(bound))
        {
            // Of the type the receiver's value has as the property's type, not its static type (#347).
            var read = _translator.MemberAsKnownOn(bound, receiver.Type).Type;
            return BindSsaValue("virt_" + SmtTypeSystem.SymbolPart(bound.Name),
                new SmtTypedTerm(_types.GetDefaultTerm(read), read), isFreshFreeSymbol: true);
        }

        var shown = receiver.Type is ITypeParameterSymbol tp ? $"type parameter '{tp.Name}'" : $"unsealed type '{receiver.Type.Name}'";
        throw new ContractLoweringException(
            $"Virtual property read of '{bound.ContainingType?.Name}.{bound.Name}' on {shown} cannot be verified: a non-[Verifiable] subclass or implementation may override it. Seal the type or the property.");
    }

    private SmtTypedTerm LowerRecordClone(IInvocationOperation inv, INamedTypeSymbol type, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var shown = type.Name;
        if (_structure.CopyReason(type) is { } copyReason)
        {
            throw new ContractLoweringException(copyReason);
        }
        var recv = LowerExpression(inv.Instance!, gamma, env, emitObligations, inlineDepth);
        CheckReceiverNotNull(recv, inv.Instance, inv.Syntax, "'with'", gamma, emitObligations);
        if (!_types.TryGetComposite(type, out _))
        {
            throw new ContractLoweringException($"'with' on '{shown}' is not modelled.");
        }
        // A fresh object with the same field values (the model has no object identity: reference equality on records is refused elsewhere),
        // so the same parts: a part is not null only where the copied value's type says so, not where the static type does (#347).
        return new SmtTypedTerm(recv.Term, _translator.PartsAsKnown(recv.Type, type));
    }

    /// <summary>
    /// An object or <c>with</c> initializer runs the property's <c>init</c>/<c>set</c> accessor, whose precondition is
    /// not checked at the assignment (#104 found this while making accessor preconditions fail closed across assemblies),
    /// so such an assignment is refused rather than proved without it.
    /// </summary>
    private void RefuseAccessorPrecondition(IMemberReferenceOperation target)
    {
        // A set or init accessor of another assembly runs its code there (#250).
        if (target.Member is IPropertySymbol { SetMethod: { } anySetter }) RequireCheckedCode(anySetter);
        if (target.Member is IPropertySymbol { SetMethod: { } setter } prop && AccessorHasSpecRequires(_compilation, setter))
        {
            throw new ContractLoweringException(
                $"The precondition of the '{(setter.IsInitOnly ? "init" : "set")}' accessor of '{prop.ContainingType?.Name}.{prop.Name}' is not checked where the property is assigned. Put the precondition on a constructor or method instead.");
        }
    }

    internal static bool AccessorHasSpecRequires(Compilation compilation, IMethodSymbol accessor)
    {
        foreach (var synRef in accessor.DeclaringSyntaxReferences)
        {
            if (synRef.GetSyntax() is AccessorDeclarationSyntax decl && compilation.ContainsSyntaxTree(decl.SyntaxTree))
            {
                var model = compilation.GetSemanticModel(decl.SyntaxTree);
                foreach (var call in LeadingContractBlock.GetLeadingSpecCalls(decl, c => VerifiableSymbolHelpers.BindsToSpec(model, c)))
                {
                    if (model.GetSymbolInfo(call).Symbol is IMethodSymbol target &&
                        (VerifiableSymbolHelpers.IsSpecCall(target, "Requires") || VerifiableSymbolHelpers.IsSpecCall(target, "RequiresWhen")))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Refuses an assignment that runs a hand-written <c>set</c>/<c>init</c> body (or <c>get</c> body) of a stored property.</summary>
    private static void ThrowIfHandWrittenAccessor(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner)
    {
        if (StructuralModel.HandWrittenAccessorReason(member, comp, owner) is { } reason)
        {
            throw new ContractLoweringException(reason);
        }
    }

    private SmtTypedTerm LowerWithOperation(IWithOperation withOp, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (withOp.CloneMethod is not null && withOp.Type is INamedTypeSymbol { IsReferenceType: true } withType &&
            _structure.CopyReason(withType) is { } copyReason)
        {
            // The same rules as the clone call the control-flow graph makes of `with` (LowerRecordClone): the record must be
            // sealed (an unsealed record's value may be a derived record whose copy constructor changes fields), and its
            // copy constructor the compiler's, here or as its library says (#131).
            throw new ContractLoweringException(copyReason);
        }

        var baseVal = LowerExpression(withOp.Operand, gamma, env, emitObligations, inlineDepth);
        CheckReceiverNotNull(baseVal, withOp.Operand, withOp.Syntax, "'with'", gamma, emitObligations);
        if (!_types.TryGetComposite(withOp.Type!, out var comp))
        {
            if (withOp.Initializer is { Initializers.Length: > 0 })
            {
                throw new ContractLoweringException($"'with' on '{withOp.Type!.Name}' is not modelled.");
            }
            return baseVal;
        }

        var overrides = new Dictionary<string, SmtTypedTerm>(StringComparer.Ordinal);
        if (withOp.Initializer is not null)
        {
            foreach (var init in withOp.Initializer.Initializers)
            {
                var (accessor, value) = LowerWithInitializer(init, withOp, comp!, gamma, env, emitObligations, inlineDepth);
                overrides[accessor] = value;
            }
        }

        // The copy has the fields of the value it copies except those the initializer sets, so a part is not null only
        // where that value's type says so (#347): a part the copy leaves as it was may still be null.
        var copyType = _translator.PartsAsKnown(baseVal.Type, withOp.Type!);
        if (comp!.Fields.Count == 0)
        {
            return new SmtTypedTerm(comp.ConstructorName, copyType);
        }

        var fieldTerms = new List<string>(comp.Fields.Count);
        foreach (var f in comp.Fields)
        {
            if (overrides.TryGetValue(f.AccessorName, out var ov))
            {
                CheckNonDefaultArrayOverride(withOp, f, ov, gamma, emitObligations);
                fieldTerms.Add(ov.Term);
            }
            else
            {
                fieldTerms.Add($"({f.AccessorName} {baseVal.Term})");
            }
        }

        var constructed = new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", fieldTerms)})", copyType);
        return BindSsaValue("with", constructed);
    }

    /// <summary>One assignment of a 'with' initializer: the slot it sets and the value, converted to the member's type.</summary>
    private (string Accessor, SmtTypedTerm Value) LowerWithInitializer(IOperation init, IWithOperation withOp, SmtCompositeInfo comp, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (init is ISimpleAssignmentOperation sa && sa.Target is IMemberReferenceOperation mr)
        {
            RefuseAccessorPrecondition(mr);
            // Keyed by slot below: a member that is not a stored field, or whose accessor is hand-written, would
            // have its write dropped or taken for a plain store (#131), as object initializers already refuse. The
            // slot is the bound member's, never one found by its name (#249).
            if (StructuralModel.NotStoredFieldReason(mr.Member, comp, withOp.Type!) is { } notStored)
            {
                throw new ContractLoweringException(notStored);
            }
            ThrowIfHandWrittenAccessor(mr.Member, comp, withOp.Type!);
            var slot = InitializerProjection.AssignedSlot(comp, withOp.Type!, mr.Member, out _) ??
                throw new ContractLoweringException($"'with' assigning '{withOp.Type!.Name}.{mr.Member.Name}' is not modelled.");
            var val = LowerExpression(sa.Value, gamma, env, emitObligations, inlineDepth);
            return (slot.AccessorName, _translator.ConvertTo(val, mr.Member is IPropertySymbol p ? p.Type : ((IFieldSymbol)mr.Member).Type));
        }

        throw new ContractLoweringException($"Unsupported 'with' initializer '{init.Syntax}'.");
    }

    /// <summary>A [NonDefault] ImmutableArray field that 'with' sets must be set to an initialized array.</summary>
    private void CheckNonDefaultArrayOverride(IWithOperation withOp, SmtFieldInfo f, SmtTypedTerm ov, string gamma, bool emitObligations)
    {
        if (emitObligations &&
            (f.IsNonDefault || _nonDefaultImmutableArrays) &&
            _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
            fIsImmArr)
        {
            EmitSafetyObligation(
                "TypeInvariant",
                $"[NonDefault] field '{withOp.Type!.Name}.{f.Name}'",
                withOp.Syntax.GetLocation(),
                gamma,
                $"(not (seq_is_default_{fSeqId} {ov.Term}))",
                $"Field '{f.Name}' on '{withOp.Type!.Name}' must be an initialized ImmutableArray (not default).");
        }
    }

    private SmtTypedTerm LowerObjectCreation(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        if (TryLowerBclObjectCreation(objCreate, gamma, env, emitObligations, inlineDepth, out var calObj))
        {
            return calObj;
        }

        // A constructor of another assembly runs its code there (field initializers too): relied on only when that
        // assembly recorded it as checked (#250).
        RequireCheckedCode(objCreate.Constructor);

        if (TryLowerStaticInitializationRegex(objCreate, out var regex))
        {
            return regex;
        }

        if (!VerifiableSymbolHelpers.IsModelledFrameworkConstruction(objCreate.Type!, objCreate.Constructor))
        {
            // Before #131 such a construction was its type's default value (null for `new string('a', 3)`, 0 for
            // `new decimal(n)`), with no check that it does not throw (`new Guid(s)`).
            throw new ContractLoweringException(
                $"'{objCreate.Syntax}' calls a framework constructor the prover does not model: it may throw, or build a value the prover cannot see. " +
                "Modelled are a struct's `new S()`, `new T?(v)`, `new ValueTuple<...>(...)`, `new KeyValuePair<K, V>(k, v)` and the calendar constructors.");
        }

        return LowerStoredConstruction(objCreate, gamma, env, emitObligations, inlineDepth);
    }

    /// <summary>
    /// <c>new T(...)</c> of a type whose value the model stores as its fields (a record, a struct, a tuple, <c>KeyValuePair</c>), or as the type's
    /// default (an unlisted struct). The framework constructors the manifest lists reach it through their handlers; the types of this program directly.
    /// </summary>
    private SmtTypedTerm LowerStoredConstruction(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var targetType = objCreate.Type!;
        if (!_types.TryGetComposite(targetType, out var comp))
        {
            return new SmtTypedTerm(_types.GetDefaultTerm(targetType), targetType);
        }

        var ctorArgs = LowerConstructorArguments(objCreate, gamma, env, emitObligations, inlineDepth);

        var ctorFields = LowerConstructorBody(objCreate, comp!, ctorArgs, gamma, emitObligations, inlineDepth);

        // Verifiable.Contracts' own types (positional record structs such as ContractViolation) keep their model.
        // A ValueTuple constructor stores each argument in its field, so it binds them by name like a record (#131).
        // A constrained struct's generated positional constructor (not merely any constructor of a type with the
        // attribute, #318) stores Value, so it binds its argument by name.
        var isForeign = objCreate.Constructor is { } fc && CrossAssemblyContractCache.IsForeign(_compilation, fc) &&
            !VerifiableSymbolHelpers.IsGeneratedConstrainedMember(fc) &&
            !VerifiableSymbolHelpers.IsModelledTupleConstructor(targetType, fc) &&
            !Verifiable.Shared.CheckedCodeRules.IsContractsAssembly(_compilation, targetType.OriginalDefinition.ContainingAssembly);
        // The value of each slot, keyed by its accessor (#249: two slots may share a member name).
        var argMap = ctorFields ?? new Dictionary<string, SmtTypedTerm>(StringComparer.Ordinal);
        // With an explicit constructor body, LowerSourceConstructor has already bound the fields (and checked the
        // constructor's Spec.Requires). Otherwise each field takes the argument of its parameter: a captured parameter of
        // a primary constructor is its own slot, and a positional record's parameter is the property of its name.
        if (ctorFields is null && !isForeign && objCreate.Constructor is { } pc)
        {
            BindParametersToSlots(pc, comp!, targetType, ctorArgs, argMap);
        }

        if (emitObligations)
        {
            CheckConstructorCall(objCreate, ctorArgs, gamma, requiresAlreadyChecked: ctorFields is not null);
        }

        if (isForeign)
        {
            LowerForeignConstruction(objCreate, comp!, ctorArgs, argMap, gamma, emitObligations, inlineDepth);
        }

        LowerObjectInitializerStores(objCreate, comp!, argMap, gamma, env, emitObligations, inlineDepth);

        if (comp!.Fields.Count == 0)
        {
            return new SmtTypedTerm(comp.ConstructorName, targetType);
        }

        var args = LowerConstructedFieldTerms(objCreate, comp, argMap, gamma, emitObligations);

        var constructed = BindSsaValue("new_" + SmtTypeSystem.SymbolPart(targetType.Name),
            new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", args)})", targetType));
        CheckConstrainedStructValidity(objCreate, constructed, gamma, emitObligations);
        if (emitObligations && objCreate.Initializer is null && objCreate.Constructor is { } calledCtor && ctorArgs.All(a => a is not null))
        {
            AssumeConstructorEnsuresAtNew(calledCtor, ctorArgs.Select(a => a!).ToList(), constructed, gamma, objCreate.Syntax.GetLocation());
        }
        return constructed;
    }

    /// <summary>The constructor's arguments, lowered once in the order they are written and placed by parameter.</summary>
    private SmtTypedTerm?[] LowerConstructorArguments(IObjectCreationOperation objCreate, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        // The arguments are evaluated once, in the order they are written, and then bound to the parameters by
        // name (#151): before the constructor body, which LowerSourceConstructor follows with these values.
        var ctorArgs = new SmtTypedTerm?[objCreate.Constructor?.Parameters.Length ?? 0];
        foreach (var arg in objCreate.Arguments)
        {
            if (arg.Parameter is not null)
            {
                var v = LowerExpression(arg.Value, gamma, env, emitObligations, inlineDepth);
                if (arg.Parameter.Ordinal < ctorArgs.Length) ctorArgs[arg.Parameter.Ordinal] = _translator.ConvertTo(v, arg.Parameter.Type);
            }
        }
        return ctorArgs;
    }

    /// <summary>The fields a hand-written constructor body stores, or null when the constructor is a plain projection of its parameters.</summary>
    private Dictionary<string, SmtTypedTerm>? LowerConstructorBody(IObjectCreationOperation objCreate, SmtCompositeInfo comp, SmtTypedTerm?[] ctorArgs, string gamma, bool emitObligations, int inlineDepth)
    {
        Dictionary<string, SmtTypedTerm>? ctorFields = null;
        if (_structure.ProjectionReason(objCreate) is { } projErr)
        {
            // An object initializer after a constructor that is not a projection is not followed. A constructor body is
            // followed alike for a class, a struct and a record (#131): the fields it stores are what the model holds,
            // and a class's identity is refused where it matters, at equality.
            if (objCreate.Initializer is not null)
            {
                throw new ContractLoweringException(projErr);
            }
            if (_structure.ConstructionReason(objCreate) is { } unmodeled)
            {
                // User code (a constructor body, a property initializer): lower it, or refuse (see CfgSsaLowerer.Equality.cs).
                using var ctorTypeArguments = objCreate.Constructor is { } genericCtor ? _types.PushTypeArguments(genericCtor) : null;
                ctorFields = LowerSourceConstructor(objCreate, comp, unmodeled, ctorArgs, gamma, emitObligations, inlineDepth);
                if (ctorTypeArguments is not null)
                {
                    GiveFieldsTypeArgumentTypes(ctorFields);
                }
            }
        }
        return ctorFields;
    }

    /// <summary>Gives each field that leaves a constructor's generic code the type of the type arguments.</summary>
    private void GiveFieldsTypeArgumentTypes(Dictionary<string, SmtTypedTerm> ctorFields)
    {
        // The fields leave the constructor's generic code: give them the types of the type arguments.
        foreach (var key in ctorFields.Keys.ToList())
        {
            ctorFields[key] = new SmtTypedTerm(ctorFields[key].Term, _types.Resolve(ctorFields[key].Type));
        }
    }

    /// <summary>Gives each field the argument of its constructor parameter.</summary>
    private static void BindParametersToSlots(IMethodSymbol pc, SmtCompositeInfo comp, ITypeSymbol targetType, SmtTypedTerm?[] ctorArgs, Dictionary<string, SmtTypedTerm> argMap)
    {
        var primary = InitializerProjection.IsPrimaryNonRecordConstructor(pc);
        foreach (var p in pc.Parameters)
        {
            if (p.Ordinal < ctorArgs.Length && ctorArgs[p.Ordinal] is { } converted &&
                (primary ? comp.SlotOf(p) : comp.SlotOfParameter(p.Name, $"The constructor parameter '{p.Name}' of '{targetType.Name}'")) is { } slot)
            {
                argMap[slot.AccessorName] = converted;
            }
        }
    }

    /// <summary>The values an object initializer stores, each in the slot of the member the compiler bound.</summary>
    private void LowerObjectInitializerStores(IObjectCreationOperation objCreate, SmtCompositeInfo comp, Dictionary<string, SmtTypedTerm> argMap, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var targetType = objCreate.Type!;
        if (objCreate.Initializer is not null)
        {
            foreach (var init in objCreate.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation sa && sa.Target is IMemberReferenceOperation mr)
                {
                    RefuseAccessorPrecondition(mr);
                    var v = LowerExpression(sa.Value, gamma, env, emitObligations, inlineDepth);
                    // The slot of the member the compiler bound (IsSupportedProjection checked that it is a plain store).
                    var slot = InitializerProjection.AssignedSlot(comp, targetType, mr.Member, out _) ??
                        throw new ContractLoweringException(StructuralModel.NotStoredFieldAssignmentReason(mr.Member, comp, targetType) ??
                                                            $"Assigning '{targetType.Name}.{mr.Member.Name}' is not modelled.");
                    argMap[slot.AccessorName] = v;
                }
            }
        }
    }

    /// <summary>The term of each field of the new value: what the construction set, or the field's default.</summary>
    private List<string> LowerConstructedFieldTerms(IObjectCreationOperation objCreate, SmtCompositeInfo comp, Dictionary<string, SmtTypedTerm> argMap, string gamma, bool emitObligations)
    {
        var targetType = objCreate.Type!;
        var initializedLater = InitializerSlots(objCreate, comp, targetType);
        var args = new List<string>(comp.Fields.Count);
        foreach (var f in comp.Fields)
        {
            // A field the construction does not set keeps its default: null for a reference (#152). In the control-flow
            // graph an object initializer's assignments follow the creation, so a member it names is set there.
            var fieldTerm = argMap.TryGetValue(f.AccessorName, out var v)
                ? _translator.ConvertTo(v, f.Type).Term
                : initializedLater.Contains(f.AccessorName)
                    ? _types.GetDefaultTerm(f.Type)
                    : ZeroFieldTerm(targetType, f, $"'{objCreate.Syntax}'");
            if (emitObligations &&
                (f.IsNonDefault || _nonDefaultImmutableArrays) &&
                _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                fIsImmArr)
            {
                EmitSafetyObligation(
                    "TypeInvariant",
                    $"[NonDefault] field '{targetType.Name}.{f.Name}'",
                    objCreate.Syntax.GetLocation(),
                    gamma,
                    $"(not (seq_is_default_{fSeqId} {fieldTerm}))",
                    $"Field '{f.Name}' on '{targetType.Name}' must be an initialized ImmutableArray (not default).");
            }
            args.Add(fieldTerm);
        }
        return args;
    }

    /// <summary>The generated constructor of a constrained struct throws unless IsValid holds: that is checked here.</summary>
    private void CheckConstrainedStructValidity(IObjectCreationOperation objCreate, SmtTypedTerm constructed, string gamma, bool emitObligations)
    {
        var targetType = objCreate.Type!;
        if (ChecksThrowingOperations(emitObligations) && VerifiableSymbolHelpers.IsConstrainedStruct(targetType) &&
            objCreate.Constructor is { Parameters.Length: 1 })
        {
            // The generated positional constructor throws ArgumentOutOfRangeException unless IsValid holds (#145).
            var prevBoundary = _validityBoundary;
            _validityBoundary = $"'new {targetType.Name}(...)' throws unless {targetType.Name}.IsValid holds";
            try
            {
                EmitValueInvariantObligations(constructed, gamma, objCreate.Syntax.GetLocation());
            }
            finally
            {
                _validityBoundary = prevBoundary;
            }
        }
    }

    /// <summary>
    /// At <c>new T(...)</c>: the constructor's postconditions hold of the object it returns (#116). An object
    /// initializer changes the object after the constructor, so its postconditions are not assumed then.
    /// </summary>
    private void AssumeConstructorEnsuresAtNew(IMethodSymbol ctor, IReadOnlyList<SmtTypedTerm> args, SmtTypedTerm built, string gamma, Location loc)
    {
        var specs = ExtractMethodSpecs(_compilation, ctor, default);
        if (specs.Ensures.Count == 0) return;

        using var typeArguments = GenericMemberScope(ctor);
        var calleeEnv = new BlockEnv();
        for (var i = 0; i < ctor.Parameters.Length && i < args.Count; i++)
        {
            calleeEnv.Vars[ctor.Parameters[i]] = args[i];
            if (ctor.OriginalDefinition.Parameters.Length == ctor.Parameters.Length)
                calleeEnv.Vars[ctor.OriginalDefinition.Parameters[i]] = args[i];
        }

        var requires = new List<string>();
        foreach (var req in specs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, ctor, req.StubMethod, args);
            }
        }
        foreach (var ens in specs.Ensures)
        {
            if (ens.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, ctor, ens.StubMethod, args);
            }
        }

        foreach (var req in specs.Requires)
        {
            try
            {
                var reqTerm = LowerExpression(req.Condition, gamma, calleeEnv, emitObligations: false).Term;
                requires.Add(req.GuardCondition is null
                    ? reqTerm
                    : $"(=> {LowerExpression(req.GuardCondition, gamma, calleeEnv, emitObligations: false).Term} {reqTerm})");
            }
            catch (ContractLoweringException)
            {
                // Only the context of the vacuity check is weaker without it.
            }
        }

        AssumeConstructorEnsures(ctor, specs, calleeEnv, built, requires, gamma, loc, chained: false);
    }

    /// <summary>
    /// The fields of a type of another assembly right after its constructor runs (#114). The constructor's IL is not
    /// visible, so a field takes the value the library's exported construction projection gives it; a field without
    /// one is a fresh unknown value (each construction its own). The only exception is <c>new S()</c> on a struct
    /// with no parameterless constructor, which runs no code and zeroes every field.
    /// </summary>
    private void LowerForeignConstruction(
        IObjectCreationOperation objCreate,
        SmtCompositeInfo comp,
        SmtTypedTerm?[] ctorArgs,
        Dictionary<string, SmtTypedTerm> fields,
        string gamma,
        bool emitObligations,
        int inlineDepth)
    {
        var ctor = objCreate.Constructor!;
        if (ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 0 && objCreate.Type!.IsValueType)
        {
            return;
        }

        var projection = CrossAssemblyContractCache.GetConstructionProjection(_compilation, ctor);
        using var typeArguments = GenericMemberScope(ctor);
        foreach (var f in comp.Fields)
        {
            // A projection names a member only by its name: one that two slots share is not used (#249), and the field is unknown.
            if (!comp.IsSharedName(f.Name) && projection.TryGetValue(f.Name, out var entry) && ctorArgs.All(a => a is not null) &&
                entry.StubMethod.Parameters.Length == ctorArgs.Length && inlineDepth < 8)
            {
                var stubEnv = new BlockEnv();
                for (var i = 0; i < ctorArgs.Length; i++)
                {
                    stubEnv.Vars[entry.StubMethod.Parameters[i]] = _translator.ConvertTo(ctorArgs[i]!, entry.StubMethod.Parameters[i].Type);
                }

                try
                {
                    fields[f.AccessorName] = _translator.ConvertTo(LowerExpression(entry.Expression, gamma, stubEnv, emitObligations, inlineDepth + 1), f.Type);
                    continue;
                }
                catch (ContractLoweringException)
                {
                    // An exported value this compilation cannot model is unknown, like a missing one.
                }
            }

            fields[f.AccessorName] = BindSsaValue("new_" + SmtTypeSystem.SymbolPart(objCreate.Type!.Name) + "_" + SmtTypeSystem.SymbolPart(f.Name),
                new SmtTypedTerm(_types.GetDefaultTerm(f.Type), f.Type), isFreshFreeSymbol: true);
        }
    }

    private SmtTypedTerm LowerTuple(ITupleOperation tuple, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var tupleType = tuple.Type!;
        if (!_types.TryGetComposite(tupleType, out var comp) || comp!.Fields.Count == 0)
        {
            return new SmtTypedTerm(_types.GetDefaultTerm(tupleType), tupleType);
        }

        var elems = new List<string>(tuple.Elements.Length);
        for (var i = 0; i < tuple.Elements.Length && i < comp.Fields.Count; i++)
        {
            var e = LowerExpression(tuple.Elements[i], gamma, env, emitObligations, inlineDepth);
            elems.Add(_translator.ConvertTo(e, comp.Fields[i].Type).Term);
        }

        return BindSsaValue("tup", new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", elems)})", tupleType));
    }

    private SmtTypedTerm LowerCollectionExpression(ICollectionExpressionOperation colExpr, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var t = colExpr.Type!;
        // The collection is built by a member the expression does not name (#330): a [CollectionBuilder] method, or the
        // type's parameterless constructor before its Add calls. Of this program, that is code the empty-value model below
        // knows nothing of, so it is refused whether it was checked or not; of .NET, the model is the collection's own.
        if (colExpr.ConstructMethod is IMethodSymbol construct && !IsFrameworkMethod(construct))
        {
            throw new ContractLoweringException(
                $"Collection expression '{colExpr.Syntax}' builds '{t.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}' by calling " +
                $"'{construct.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}', code of this program that the prover does not model here. " +
                "Call it by name, or build a collection of .NET.");
        }

        if (_types.TryGetSequenceInfo(t, out var seqSort, out var seqId, out var elemType, out var isImmArr))
        {
            var cur = new SmtTypedTerm(_types.GetEmptySequenceTerm(t), t);
            // A collection expression builds a new list (#131: its identity is fresh, even when it has no items).
            var identity = isImmArr ? null : NewCollectionIdentity();
            if (identity is not null)
            {
                cur = new SmtTypedTerm(_types.BuildSequenceTerm(seqSort, $"(seq_elems_{seqId} {cur.Term})", "0", isImmArr, identity: identity), t);
            }
            var concrete = new List<SmtTypedTerm>(colExpr.Elements.Length);
            var i = 0;
            foreach (var elemOp in colExpr.Elements)
            {
                if (elemOp is ISpreadOperation)
                {
                    throw new ContractLoweringException($"Spread element in collection expression '{colExpr.Syntax}' is not supported.");
                }
                var ev = _translator.ConvertTo(LowerExpression(elemOp, gamma, env, emitObligations, inlineDepth), elemType!);
                concrete.Add(ev);
                cur = new SmtTypedTerm(
                    _types.BuildSequenceTerm(seqSort, $"(store (seq_elems_{seqId} {cur.Term}) {i} {ev.Term})", (i + 1).ToString(CultureInfo.InvariantCulture), isImmArr, isDefault: false, identity: identity),
                    t);
                i++;
            }
            var bound = BindSsaValue("seq", cur);
            _knownConcreteSequences[bound.Term] = concrete;
            return bound;
        }

        // A type that is not a modelled sequence (an ImmutableHashSet, say) has no model of its items. Lowering `[a, b]` to the type's
        // default value made it an empty set, so Count == 0 was provable (found by the collection translation validation, #131).
        // Only the empty expression is known.
        if (!colExpr.Elements.IsEmpty)
        {
            throw new ContractLoweringException($"Collection expression '{colExpr.Syntax}' of type '{t.Name}' is not modelled; only an empty one is.");
        }

        return new SmtTypedTerm(_types.GetDefaultTerm(t), t);
    }

    private SmtTypedTerm LowerInvocation(
        IInvocationOperation inv,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        var loc = inv.Syntax.GetLocation();

        if (TryLowerEnumeratorMoveNext(inv, env, out var moveNextResult))
        {
            return moveNextResult;
        }

        // 0. Spec.* intrinsics
        if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(containing), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
        {
            return LowerSpecIntrinsic(inv, gamma, env, emitObligations, inlineDepth);
        }

        // The compiler lowers `x with { ... }` on a record class to a call of the synthesized clone method followed by
        // the member assignments; the clone is a copy of every field, so model it as one (or refuse when it may not be).
        if (method.Name == "<Clone>$" && containing is { IsRecord: true, IsReferenceType: true } && inv.Instance is not null)
        {
            return LowerRecordClone(inv, containing, gamma, env, emitObligations, inlineDepth);
        }

        // A call the compiler may remove (#266): see ConditionalCallReason.
        if (ConditionalCallReason(inv) is { } conditionalReason)
        {
            throw new ContractLoweringException(conditionalReason);
        }

        if (TryLowerEarlyTextOrQueryInvocation(inv, gamma, env, emitObligations, inlineDepth, out var earlyTextResult))
        {
            return earlyTextResult;
        }

        if (TryLowerEarlyCollectionOrEqualityInvocation(inv, gamma, env, emitObligations, inlineDepth, out var earlyCollectionResult))
        {
            return earlyCollectionResult;
        }

        var recvTerm = inv.Instance is not null ? LowerExpression(inv.Instance, gamma, env, emitObligations, inlineDepth) : null;
        if (recvTerm is not null)
        {
            // Every call on a reference-typed receiver, including the collection branches below that return early: a null
            // receiver throws NullReferenceException. (A collection has no null case of its own: CheckReceiverNotNull
            // compares it with a null constant when its annotations say it may be null. An ImmutableArray is a struct;
            // its "null" is default, checked per operation by EmitImmutableArrayNonDefaultObligation.)
            CheckReceiverNotNull(recvTerm, inv.Instance, inv.Syntax, "Call", gamma, emitObligations);
        }
        if (recvTerm is not null) ThrowIfOpenSequence(recvTerm.Type, $"'{inv.Syntax}'");
        // A comparer of the caller's choosing decides which keys are equal; the model only knows the default (#152).
        if (Verifiable.Shared.CheckedCodeRules.FrameworkNamespace(containing) is "System.Collections.Immutable" or "System.Linq" &&
            method.Parameters.Any(p => p.Type.OriginalDefinition.ToDisplayString() is
                "System.Collections.Generic.IEqualityComparer<T>" or "System.Collections.Generic.IComparer<T>"))
        {
            throw new ContractLoweringException($"'{inv.Syntax}' takes a comparer, which is not modelled: only the key type's default comparer is.");
        }

        var argValues = LowerInvocationArguments(inv, gamma, env, emitObligations, inlineDepth);

        if (TryLowerConstrainedTypeMember(inv, recvTerm, argValues, gamma, emitObligations, inlineDepth, out var constrainedResult))
        {
            return constrainedResult;
        }

        if (TryLowerResultFactory(inv, argValues, out var resultFactoryResult))
        {
            return resultFactoryResult;
        }

        if (TryLowerGetValueOrDefaultExtension(inv, recvTerm, argValues, gamma, emitObligations, out var getValueResult))
        {
            return getValueResult;
        }

        // 3. Members of an immutable dictionary, list, array or hash set (Smt/CfgSsaLowerer.Bcl.Collections.cs); the null receiver was checked above
        if (recvTerm is not null && TryLowerBclCollectionInvocation(inv, recvTerm, argValues, gamma, loc, emitObligations, env, out var collectionResult))
        {
            return collectionResult;
        }

        argValues = ShareRepeatedNumericArguments(inv, argValues);

        // 7. Math, double, float and decimal members the manifest lists (Smt/CfgSsaLowerer.Bcl.cs), then calendar arithmetic
        if (TryLowerBclInvocation(inv, recvTerm, argValues, gamma, loc, env, inlineDepth, emitObligations, out var bclResult))
        {
            return bclResult;
        }

        if (TryLowerUnlistedNumericInvocation(inv, argValues, gamma, loc, emitObligations, out var unlistedResult))
        {
            return unlistedResult;
        }

        if (TryLowerEqualsCall(inv, recvTerm, argValues, gamma, emitObligations, out var equalsResult))
        {
            return equalsResult;
        }

        (method, recvTerm) = ResolveVirtualCallTarget(inv, method, recvTerm);

        return LowerHelperCallOnce(method, recvTerm, argValues, gamma, loc, emitObligations, inlineDepth);
    }

    /// <summary>A call of a Spec member: Result, Implies, ForAll, Exists and Sum have a value; the annotations have none.</summary>
    private SmtTypedTerm LowerSpecIntrinsic(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var method = inv.TargetMethod;
        if (SpecArgumentStateChange(OriginalOperation(inv)) is { } specEffect)
        {
            throw new ContractLoweringException(specEffect);
        }

        if (method.Name == "Result")
        {
            return LowerSpecResult(method, env);
        }

        if (method.Name == "Implies" && inv.Arguments.Length == 2)
        {
            return LowerSpecImplies(inv, gamma, env, emitObligations, inlineDepth);
        }

        if (method.Name is "ForAll" or "Exists" && inv.Arguments.Length == 3)
        {
            return LowerSpecQuantifier(inv, isForAll: method.Name == "ForAll", gamma, env, emitObligations, inlineDepth);
        }

        if (method.Name == "Sum" && inv.Arguments.Length == 3)
        {
            return LowerSpecSum(inv, gamma, env, emitObligations, inlineDepth);
        }

        // Requires / RequiresWhen / Ensures / EnsuresWhen / LoopInvariant / Decreases are compile-time annotations processed outside statement simulation
        return new SmtTypedTerm("0", _compilation.GetSpecialType(SpecialType.System_Int32));
    }

    /// <summary>Spec.Result&lt;TResult&gt;(): the method's result, which only a postcondition may name.</summary>
    private static SmtTypedTerm LowerSpecResult(IMethodSymbol method, BlockEnv env)
    {
        if (env.SpecResult is null)
        {
            throw new ContractLoweringException("Spec.Result<TResult>() can only be used inside Spec.Ensures(...) or Spec.EnsuresWhen(...).");
        }
        if (method.TypeArguments.Length == 1 &&
            !SymbolEqualityComparer.Default.Equals(method.TypeArguments[0], env.SpecResult.Type))
        {
            throw new ContractLoweringException($"Spec.Result<{method.TypeArguments[0].Name}>() does not match method return type '{env.SpecResult.Type.Name}'.");
        }
        return env.SpecResult;
    }

    /// <summary>Spec.Implies(antecedent, consequent).</summary>
    private SmtTypedTerm LowerSpecImplies(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var ant = LowerExpression(GetOrderedArgOp(inv, 0), gamma, env, emitObligations, inlineDepth);
        // In code (obligations emitted) C# evaluates both arguments, so the consequent runs under the caller's path
        // condition; only in a specification is Implies a logical connective guarding its consequent.
        var consGamma = emitObligations ? gamma : CombineAnd(gamma, ant.Term);
        var cons = LowerExpression(GetOrderedArgOp(inv, 1), consGamma, env, emitObligations, inlineDepth);
        return new SmtTypedTerm($"(=> {ant.Term} {cons.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
    }

    /// <summary>The framework models that must see the call before its receiver and arguments are lowered: Regex, LINQ, strings, parsing and formatting, tried in this order.</summary>
    private bool TryLowerEarlyTextOrQueryInvocation(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        // 0a. Regex.IsMatch (must intercept BEFORE eagerly lowering inv.Instance so [GeneratedRegex] factory isn't treated as a helper call)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.RegexIsMatch, out result))
        {
            return true;
        }

        // 0b. Pure LINQ over immutable sequences (must intercept BEFORE eagerly lowering lambda arguments)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.LinqQuery, out result))
        {
            return true;
        }

        // 0c. String intrinsics (intercept before eager arg lowering so string.Join params arrays/spans are handled cleanly)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.StringIntrinsic, out result))
        {
            return true;
        }

        // 0c'. TryParse with the invariant culture (#201, #227): only the text is lowered, the provider is checked by the gate
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.InvariantParse, out result))
        {
            return true;
        }

        // 0c''. Formatting with the invariant culture or constant format (#227): provider is checked by the gate
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.InvariantFormat, out result))
        {
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>The framework models that must see the call before its receiver and arguments are lowered: immutable collections and the default equality comparer, tried in this order.</summary>
    private bool TryLowerEarlyCollectionOrEqualityInvocation(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        // 0d. ImmutableList.Create / ImmutableArray.Create with the items written out
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableCreate, out result))
        {
            return true;
        }

        // 0e. The sequence operations of ImmutableList / ImmutableArray, which read a sequence argument under its conversion (#202)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableSequenceOperation, out result))
        {
            return true;
        }

        // 0f. The set algebra of ImmutableHashSet and the bulk updates of ImmutableDictionary, which read a collection argument (#202)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableSetAlgebra, out result))
        {
            return true;
        }

        // 0g. EqualityComparer<T>.Default.Equals(a, b), whose receiver is no value of the model (#228)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.DefaultEquality, out result))
        {
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>Lowers the arguments in the order C# evaluates them, and returns their values in the order of the parameters.</summary>
    private List<SmtTypedTerm> LowerInvocationArguments(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var evaluated = new List<(int Ordinal, SmtTypedTerm Value)>(inv.Arguments.Length);
        foreach (var arg in inv.Arguments)
        {
            var v = arg.Parameter?.RefKind == RefKind.Out
                ? LowerOutArgumentEntry(arg, inv, emitObligations)
                : LowerExpression(arg.Value, gamma, env, emitObligations, inlineDepth);
            evaluated.Add((arg.Parameter?.Ordinal ?? evaluated.Count, _translator.ConvertTo(v, arg.Parameter?.Type ?? v.Type)));
        }
        // Roslyn supplies implicit default arguments as bound operations. Evaluate in
        // C# order, but interpret the resulting values in formal parameter order.
        return evaluated.OrderBy(a => a.Ordinal).Select(a => a.Value).ToList();
    }

    /// <summary>The generated From of a constrained type: builds the value, and checks the preconditions and the type's rule.</summary>
    private SmtTypedTerm LowerGeneratedFrom(IInvocationOperation inv, ITypeSymbol underlying, SmtCompositeInfo refComp, SmtTypedTerm? recvTerm, SmtTypedTerm argValue, string gamma, bool emitObligations)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        var loc = inv.Syntax.GetLocation();

        var arg = _translator.ConvertTo(argValue, underlying);
        if (!_expandingCalls.Add(method.OriginalDefinition))
            throw new ContractLoweringException($"Recursive specification expansion of '{method.Name}' is not supported.");
        var made = new SmtTypedTerm($"({refComp.ConstructorName} {arg.Term})", containing);
        try
        {
            CheckMethodRequires(method, recvTerm, new[] { arg }, gamma, loc);
            // The generated From's `Spec.Requires(IsValid(value))` is not in the metadata (generators do not
            // see each other's output), so for a type of another assembly it is checked from the exported IsValid
            // (#104). A type whose IsValid was not exported is refused at the call (VER006).
            if (emitObligations && CrossAssemblyContractCache.IsForeign(_compilation, method))
            {
                var prevBoundary = _validityBoundary;
                _validityBoundary = $"argument 'value' of '{containing.Name}.From'";
                try
                {
                    EmitValueInvariantObligations(made, gamma, loc);
                }
                finally
                {
                    _validityBoundary = prevBoundary;
                }
            }
        }
        finally
        {
            _expandingCalls.Remove(method.OriginalDefinition);
        }
        return BindSsaValue("ref_" + SmtTypeSystem.SymbolPart(containing.Name), made);
    }

    /// <summary>From(value) and IsValid(value) of a [TypeAlias] or [Refined] type.</summary>
    private bool TryLowerConstrainedTypeMember(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // 1. Constrained [TypeAlias<T>] / [Refined<T>]: From(value) and IsValid(value)
        if (containing is not null && SmtTypeSystem.TryGetConstrainedUnderlying(containing, out var underlying))
        {
            // Only the generator's From(underlying) builds the value directly; a From the project wrote is lowered as the
            // code it is (#305).
            if (method.Name == "From" && argValues.Count == 1 && IsGeneratedFrom(method, containing, underlying!) &&
                _types.TryGetComposite(containing, out var refComp))
            {
                result = LowerGeneratedFrom(inv, underlying!, refComp!, recvTerm, argValues[0], gamma, emitObligations);
                return true;
            }
            if (method.Name == "IsValid" && argValues.Count == 1 && inlineDepth < 8 &&
                SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, method, out var isValidParam, out var isValidBody))
            {
                var valEnv = new BlockEnv();
                if (isValidParam is not null) valEnv.Vars[isValidParam] = _translator.ConvertTo(argValues[0], underlying!);
                result = LowerExpression(isValidBody!, gamma, valEnv, emitObligations: false, inlineDepth + 1);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>Result&lt;T, TError&gt;.Ok(value) and Fail(error).</summary>
    private bool TryLowerResultFactory(IInvocationOperation inv, List<SmtTypedTerm> argValues, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // 2. Result<T, TError>.Ok(v) / Fail(e)
        if (containing is not null && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(containing), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
            _types.TryGetComposite(containing, out var resComp))
        {
            var tArg = containing.TypeArguments[0];
            var eArg = containing.TypeArguments[1];
            if (method.Name == "Ok" && argValues.Count == 1)
            {
                var vTerm = _translator.ConvertTo(argValues[0], tArg);
                result = BindSsaValue("resOk", new SmtTypedTerm($"({resComp!.ConstructorName} true {vTerm.Term} {_types.GetDefaultTerm(eArg)})", containing));
                return true;
            }
            if (method.Name == "Fail" && argValues.Count == 1)
            {
                var eTerm = _translator.ConvertTo(argValues[0], eArg);
                result = BindSsaValue("resFail", new SmtTypedTerm($"({resComp!.ConstructorName} false {_types.GetDefaultTerm(tArg)} {eTerm.Term})", containing));
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>The extension method GetValueOrDefault(dictionary, key[, defaultValue]).</summary>
    private bool TryLowerGetValueOrDefaultExtension(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();

        // 3a. Extension method ImmutableDictionary/CollectionExtensions.GetValueOrDefault(dict, key[, defaultValue])
        if (recvTerm is null && method.Name == "GetValueOrDefault" && argValues.Count >= 2)
        {
            var dictArgOp = GetOrderedArgOp(inv, 0);
            while (dictArgOp is IConversionOperation dictConv) dictArgOp = dictConv.Operand;
            var dictType = dictArgOp.Type ?? argValues[0].Type;
            if (_types.TryGetDictionaryInfo(dictType, out _, out var extDictId, out var extKType, out var extVType))
            {
                CheckSourceNotNull(dictArgOp, argValues[0], gamma, $"'{inv.Syntax}'", emitObligations);
                ThrowIfKeyEqualityUnmodeled(extKType!, $"Looking up a key in '{inv.Syntax}'", collection: dictType);
                var dictRecv = argValues[0];
                var k = _translator.ConvertTo(argValues[1], extKType!);
                EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
                RequireDefaultComparers(new SmtTypedTerm(dictRecv.Term, dictType), $"'{inv.Syntax}'", loc, gamma, emitObligations);
                var def = argValues.Count == 3 ? _translator.ConvertTo(argValues[2], extVType!).Term : ZeroValue(extVType!, $"'{inv.Syntax}'").Term;
                EmitElementAssumptionsIfTrusted(dictRecv, $"(select (map_has_{extDictId} {dictRecv.Term}) {k.Term})",
                    new SmtTypedTerm($"(select (map_data_{extDictId} {dictRecv.Term}) {k.Term})", extVType!), loc);
                result = new SmtTypedTerm($"(ite (select (map_has_{extDictId} {dictRecv.Term}) {k.Term}) (select (map_data_{extDictId} {dictRecv.Term}) {k.Term}) {def})", extVType!);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>Names each argument of Abs, Max, Min, Clamp and Sign once, because their formulas use an argument more than once.</summary>
    private List<SmtTypedTerm> ShareRepeatedNumericArguments(IInvocationOperation inv, List<SmtTypedTerm> argValues)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // Abs, Max, Min, Clamp and Sign use each argument more than once (`Max(a, b)` is `(ite (>= a b) a b)`), so a nested
        // call such as Max(1, Max(2, Max(3, ...))) doubled the formula at every level: 60 levels ran out of memory. A long
        // argument is named once (a define-fun, which Z3 expands as it reads), and the formula stays linear.
        if (method.IsStatic && method.Name is "Abs" or "Max" or "Min" or "Clamp" or "Sign" &&
            (Verifiable.Shared.CheckedCodeRules.FrameworkName(containing) is "System.Math" or "System.MathF" || containing?.SpecialType is
                SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_UInt32 or SpecialType.System_UInt64 or
                SpecialType.System_Int16 or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_UInt16 or
                SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single))
        {
            argValues = argValues.Select(v => ShareTerm("arg", v)).ToList();
        }

        return argValues;
    }

    /// <summary>A call of an instance Equals: a hand-written one must be verified, and a compiler-made one is structural equality.</summary>
    private bool TryLowerEqualsCall(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();

        if (method.Name == "Equals" && !method.IsStatic && recvTerm is not null && argValues.Count == 1 && StructuralModel.IsUserEquals(method))
        {
            // A hand-written Equals is user code (#131): it is run when it is verified, and refused otherwise, with the
            // verdict's text, as on every other route to it (==, a field, a tuple element).
            var userVerdict = _structure.Classify(method.ContainingType).Equate;
            if (!userVerdict.Conditional || !VerifiableSymbolHelpers.IsTrustedPureMethod(method))
            {
                throw new ContractLoweringException(
                    $"Equality on '{method.ContainingType.Name}' cannot be modeled: {userVerdict.Reason ?? $"'{method.ContainingType.Name}.Equals' is not [Verifiable], so its body is not proved"}.");
            }
        }
        else if (method.Name == "Equals" && !method.IsStatic && recvTerm is not null && argValues.Count == 1 &&
            (method.IsImplicitlyDeclared || method.DeclaringSyntaxReferences.Length == 0))
        {
            result = LowerStructuralEquals(inv, method, recvTerm, argValues[0], gamma, loc, emitObligations);
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>The implementation a virtual call runs, when the receiver's exact type is known; refuses the call when it is not.</summary>
    private (IMethodSymbol Method, SmtTypedTerm? Receiver) ResolveVirtualCallTarget(IInvocationOperation inv, IMethodSymbol method, SmtTypedTerm? recvTerm)
    {
        if (inv.Instance is not null && !method.IsStatic && inv.IsVirtual)
        {
            // A virtual call runs the receiver's implementation. It is known only when the receiver's type is: a sealed
            // class or a struct, seen through any reference or boxing conversion. A type parameter is never known,
            // even with `where T : struct` (#150): any struct may implement the interface its own way.
            var exactType = ExactReceiverType(inv.Instance, out var exactSeen, out var throughUpcast);
            if (exactType is null)
            {
                var shown = inv.Instance.Type is ITypeParameterSymbol tp ? $"type parameter '{tp.Name}'" : $"unsealed type '{inv.Instance.Type?.Name ?? method.ContainingType?.Name}'";
                throw new ContractLoweringException(
                    $"Virtual call to '{method.ContainingType?.Name}.{method.Name}' on {shown} cannot be verified: a non-[Verifiable] subclass or implementation may override it. Seal the type or method.");
            }
            if (ExactImplementation(exactType, method) is { } impl && !SymbolEqualityComparer.Default.Equals(impl, method))
            {
                method = impl;
                if (recvTerm is not null && exactSeen)
                {
                    recvTerm = ReceiverAsExactType(method, recvTerm, exactType, throughUpcast);
                }
            }
        }

        return (method, recvTerm);
    }

    /// <summary>The receiver as a value of its exact type: an upcast to a base class is undone, so that the override runs on the object itself.</summary>
    private SmtTypedTerm ReceiverAsExactType(IMethodSymbol method, SmtTypedTerm recvTerm, ITypeSymbol exactType, bool throughUpcast)
    {
        // A conversion to object or an interface keeps the object's term. An upcast to a base class kept only the
        // base class's fields (#243), so it is undone: the override runs on the object itself.
        var exactTerm = recvTerm.Term;
        if (throughUpcast && !_types.TryUndoUpcast(recvTerm.Term, _types.GetSort(exactType), out exactTerm))
        {
            throw new ContractLoweringException(
                $"Virtual call to '{method.ContainingType?.Name}.{method.Name}' through a conversion of '{exactType.Name}' is not modelled here; call it on the '{exactType.Name}' itself.");
        }
        return new SmtTypedTerm(exactTerm, exactType);
    }

    /// <summary>True when the receiver is a C# string, even if it was converted to an interface such as IEquatable&lt;string&gt;.</summary>
    private static bool IsStringTyped(IOperation? instance, SmtTypedTerm recvTerm)
    {
        if (recvTerm.Type.SpecialType == SpecialType.System_String)
            return true;
        var cur = instance;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
            if (cur.Type?.SpecialType == SpecialType.System_String)
                return true;
        }
        return false;
    }

    /// <summary>
    /// A call to a helper: its contract, and the body of an expression-bodied <c>[Verifiable]</c> one. A member of generic
    /// code (a generic method, a member of a generic type) is expanded for the call's type arguments (#203): its contract
    /// and body take the sorts of the arguments, while what they do with a value of a type parameter stays what was
    /// proved for every type argument where the member is verified.
    /// </summary>
    private SmtTypedTerm LowerHelperCall(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args,
        string gamma, Location loc, bool implementationCall, int inlineDepth)
    {
        // A partial member of a constructed generic type (G<int>.F) has no implementing part of its own: the generic one's
        // code is lowered, under the type arguments of the member called.
        // A member of a generic type has the type arguments of the receiver's value, not of its static type (#347): its
        // contract, body and result are expanded with the parts the value has.
        var called = receiver is null ? method : _translator.MemberAsKnownOn(method, receiver.Type);
        method = PartialCallTarget(called);
        using var typeArguments = GenericMemberScope(called);
        var result = LowerHelperCallCore(method, receiver, args, gamma, loc, implementationCall, inlineDepth);
        return typeArguments is null ? result : new SmtTypedTerm(result.Term, _types.Resolve(result.Type));
    }

    /// <summary>
    /// Why a call to a <c>[Conditional]</c> method is not modelled, or null (#266). The compiler removes such a call, and the
    /// evaluation of its arguments with it, unless the condition symbol is defined where the call is compiled, which only
    /// the build knows: <c>Log(i++)</c> leaves <c>i</c> as it was when the symbol is not defined. A call is refused whether
    /// or not the symbol is defined. A <c>[Ghost]</c> lemma (<c>[Conditional("VERIFIABLE_SPEC")]</c>, removed from every
    /// build) changes nothing, so its call is modelled when its arguments change nothing either.
    /// </summary>
    private string? ConditionalCallReason(IInvocationOperation inv)
    {
        var method = inv.TargetMethod.ReducedFrom ?? inv.TargetMethod;
        if (!IsConditionalMethod(method))
        {
            return null;
        }

        var shown = $"'{method.ContainingType?.Name}.{method.Name}'";
        if (!VerifiableSymbolHelpers.IsGhostLemma(method, strippedAtRunTime: true))
        {
            return $"{shown} is [Conditional], so the compiler removes this call, and the evaluation of its arguments with it, unless its symbol " +
                   "is defined where the code is built, which the prover does not know. Remove [Conditional], or move the call out of verified code.";
        }

        // The arguments as written: in the control-flow graph `i ??= 1` is branches before the call, not part of it.
        foreach (var argument in OriginalOperation(inv).Arguments)
        {
            if (VerifiableSymbolHelpers.FirstStateChange(argument) is { } effect)
            {
                return $"{shown} is a [Ghost] lemma, so the compiler removes this call and the evaluation of its arguments with it, " +
                       $"and the argument '{argument.Syntax}' changes state ('{effect.Syntax}'). Do that before the call.";
            }
        }

        return null;
    }

    /// <summary>
    /// Why a <c>Spec.*</c> call is not modelled because an argument changes state, or null (#266). A contract is a fact the
    /// prover reads, not code it runs, and <c>Requires</c>, <c>Ensures</c>, <c>LoopInvariant</c> and the other annotations
    /// are <c>[Conditional]</c>, so the compiler removes them with their arguments: <c>Spec.Requires((x = 1) == 1)</c> leaves
    /// <c>x</c> as it was. Every argument of every <c>Spec</c> member must change nothing.
    /// </summary>
    private static string? SpecArgumentStateChange(IInvocationOperation inv)
    {
        foreach (var argument in inv.Arguments)
        {
            if (VerifiableSymbolHelpers.FirstStateChange(argument) is { } effect)
            {
                return $"'Spec.{inv.TargetMethod.Name}' has an argument that changes state ('{effect.Syntax}'), which a contract may not do: " +
                       "a specification is a fact the prover reads, not code it runs, and the compiler removes Requires, Ensures, LoopInvariant and Decreases " +
                       "with their arguments. Change the state before the contract.";
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="inv"/> as written in the source (#266). An invocation of the control-flow graph has its arguments
    /// rewritten: an assignment under a conditional (<c>i ??= 1</c>, <c>a ? b = 1 : 0</c>) is moved to blocks before it.
    /// </summary>
    private IInvocationOperation OriginalOperation(IInvocationOperation inv)
    {
        if (inv.Syntax.SyntaxTree is { } tree && _compilation.ContainsSyntaxTree(tree) &&
            _compilation.GetSemanticModel(tree).GetOperation(inv.Syntax) is IInvocationOperation original)
        {
            return original;
        }

        return inv;
    }

    /// <summary>
    /// True when the compiler treats a call to <paramref name="method"/> as conditional: it, or the method it overrides,
    /// is marked <c>[Conditional]</c>.
    /// </summary>
    private static bool IsConditionalMethod(IMethodSymbol method)
    {
        for (var cur = method.OriginalDefinition; cur is not null; cur = cur.OverriddenMethod?.OriginalDefinition)
        {
            // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
            if (cur.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.ConditionalAttribute", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The method a call of <paramref name="method"/> runs (#252). A call binds to a partial method's defining declaration,
    /// which has no body; the implementing declaration's body, contract (and its parameters, which the contract names)
    /// and recursion are what run, so the call is lowered as a call of it. A partial method with no implementation is
    /// refused: the compiler removes the call, the evaluation of its arguments included, which the model does not do.
    /// A generic partial method (one with type parameters of its own) is refused too: its implementing part cannot be
    /// instantiated here. A partial member of a constructed generic type runs the implementing part of the generic
    /// type, which the caller lowers under the constructed type's arguments.
    /// </summary>
    private static IMethodSymbol PartialCallTarget(IMethodSymbol method)
    {
        if (VerifiableSymbolHelpers.IsUnimplementedPartialMethod(method))
        {
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' is a partial method with no implementation, so the compiler removes this call and the evaluation of its arguments with it. Remove the call, or implement the method.");
        }

        if (VerifiableSymbolHelpers.PartialImplementation(method) is not { } impl)
        {
            return method;
        }

        if (method.IsGenericMethod)
        {
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' is a generic partial method, whose implementing declaration is not followed here. Make it an ordinary method.");
        }

        return impl;
    }

    /// <summary>
    /// Expands generic code of <paramref name="member"/> for its type arguments (#203), until disposed; null when it has
    /// none. For a member of another assembly, the stubs its contracts, body and construction projection were compiled to
    /// are generic over its type parameters, and are expanded for them too.
    /// </summary>
    private IDisposable? GenericMemberScope(ISymbol member)
    {
        var typeArguments = _types.PushTypeArguments(member);
        if (typeArguments is not null)
        {
            try
            {
                // Generic code that compares values of a type parameter was proved for type arguments whose equality the model holds (#228).
                CheckInstantiationEquality(member);
            }
            catch
            {
                typeArguments.Dispose();
                throw;
            }
        }
        if (typeArguments is null || !CrossAssemblyContractCache.IsForeign(_compilation, member))
        {
            return typeArguments;
        }

        var stubs = new List<IMethodSymbol>();
        if (member is IMethodSymbol method)
        {
            if (CrossAssemblyContractCache.TryGetMethodSpecs(_compilation, method, out var requires, out var ensures))
            {
                stubs.AddRange(requires.Concat(ensures).Select(e => e.StubMethod));
            }
            if (method.MethodKind == MethodKind.Constructor)
            {
                stubs.AddRange(CrossAssemblyContractCache.GetConstructionProjection(_compilation, method).Values.Select(e => e.StubMethod));
            }
        }
        if (CrossAssemblyContractCache.TryGetBodyOperation(_compilation, member, out _, out _, out var bodyStub) && bodyStub is not null)
        {
            stubs.Add(bodyStub);
        }
        var scopes = new List<IDisposable> { typeArguments };
        foreach (var stub in stubs.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
        {
            if (_types.PushStubTypeArguments(stub) is { } pushed) scopes.Add(pushed);
        }
        return new ScopeStack(scopes);
    }

    /// <summary>Disposes the scopes it holds, the last pushed first.</summary>
    private sealed class ScopeStack(List<IDisposable> scopes) : IDisposable
    {
        public void Dispose()
        {
            for (var i = scopes.Count - 1; i >= 0; i--) scopes[i].Dispose();
            scopes.Clear();
        }
    }

    private void RequireCheckedCodeOfImplementation(bool implementationCall, IMethodSymbol method)
    {
        if (implementationCall) RequireCheckedCode(method);
    }

    private SmtTypedTerm LowerHelperCallCore(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args,
        string gamma, Location loc, bool implementationCall, int inlineDepth)
    {
        // Code of another assembly is relied on only when that assembly recorded it as checked (#250). A call in a
        // contract does not run (contracts are compiled out): its meaning is the callee's body, lowered below, or none.
        RequireCheckedCodeOfImplementation(implementationCall, method);

        (args, receiver) = ShareLargeCallOperands(args, receiver);

        RefuseUnmodelledImplementationCall(method, implementationCall);

        if (implementationCall)
        {
            CheckRecursiveCall(method, receiver, args, gamma, loc);
        }

        var specs = ExtractMethodSpecs(_compilation, method, default);
        _errors.AddRange(specs.Errors);
        var calleeEnv = BindCalleeParameters(method, specs, receiver, args, gamma, loc);

        EmitArgumentValidityObligations(method, args, gamma, loc);
        // A call inside a contract or an expanded helper body runs in that code, which is checked where it is verified.
        if (implementationCall) EmitReceiverValidityObligations(method, receiver, gamma, loc);

        var calleeRequires = CheckMethodRequires(method, specs, calleeEnv, gamma, loc);

        var definition = TryLowerHelperDefinition(method, args, calleeEnv, gamma, implementationCall, inlineDepth);

        if (!implementationCall)
            return definition ?? throw new ContractLoweringException($"Unsupported method call '{method.ContainingType?.Name}.{method.Name}' inside specification.");

        if (method.MethodKind == MethodKind.Constructor && receiver is not null)
        {
            // `: this(...)` or `: base(...)`: what the called constructor guarantees about the object holds afterwards.
            AssumeConstructorEnsures(method, specs, calleeEnv, receiver, calleeRequires, gamma, loc, chained: true);
        }

        if (method.ReturnsVoid)
        {
            var none = new SmtTypedTerm("0", _compilation.GetSpecialType(SpecialType.System_Int32));
            // A [Ghost] lemma changes nothing, and its postconditions were proved where it is declared (#203).
            if (VerifiableSymbolHelpers.IsGhostLemma(method, strippedAtRunTime: false))
            {
                AssumeCalleeEnsures(method, specs, calleeEnv, null, calleeRequires, gamma, loc);
            }
            return none;
        }

        var retTerm = BindSsaValue("call_" + SmtTypeSystem.SymbolPart(method.Name),
            new SmtTypedTerm(_types.GetDefaultTerm(method.ReturnType), method.ReturnType),
            isFreshFreeSymbol: true);

        if (definition is not null)
            AddAssertion($"(=> {gamma} (= {retTerm.Term} {definition.Term}))", "HelperBody", method.Name, loc);
        AssumeHelperResultFacts(method, retTerm, gamma, loc);
        AssumeCalleeEnsures(method, specs, calleeEnv, retTerm, calleeRequires, gamma, loc);
        return retTerm;
    }

    /// <summary>Names a long argument and the receiver once, so that a callee that reads them many times stays linear in size.</summary>
    private (IReadOnlyList<SmtTypedTerm> Args, SmtTypedTerm? Receiver) ShareLargeCallOperands(IReadOnlyList<SmtTypedTerm> args, SmtTypedTerm? receiver)
    {
        // The contract and body read each argument as often as they name the parameter: a large argument is named once,
        // so nested expression-bodied helpers (`H2(a, b) => H1(H1(b, a), H1(a, b))`) grow linearly, not exponentially
        // (#218). The name is a define-fun, which the solver reads as the term itself.
        if (_inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0 && args.Any(a => a.Term.Length > 48))
        {
            args = args.Select(a => ShareTerm("arg", a)).ToList();
        }
        if (receiver is not null && _inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0)
        {
            receiver = ShareTerm("recv", receiver);
        }

        return (args, receiver);
    }

    /// <summary>Refuses a call that runs code the prover cannot see: a delegate, or a framework member with no model.</summary>
    private static void RefuseUnmodelledImplementationCall(IMethodSymbol method, bool implementationCall)
    {
        if (implementationCall && method.MethodKind == MethodKind.DelegateInvoke)
        {
            // The gatekeeper refuses delegate types (VER006); the prover cannot see the code a delegate runs either (#131).
            throw new ContractLoweringException(
                $"Calling the delegate '{method.ContainingType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' runs code the prover cannot see: it may throw, or return anything.");
        }

        if (implementationCall && VerifiableSymbolHelpers.IsUnmodelledFrameworkMember(method))
        {
            // A framework member that reaches here has no model of its own: its result would be a fresh value with no
            // check that the call does not throw (`char.IsDigit(s, i)` with a bad index, `Math.Round(x, 16)`) (#131).
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' ({method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}) is a framework member the prover does not model: " +
                "it may throw, or return a value the prover cannot see.");
        }
    }

    /// <summary>Binds each argument to its parameter in a new environment for the callee, and checks the arguments of closed enum and [NonDefault] parameters.</summary>
    private BlockEnv BindCalleeParameters(IMethodSymbol method, MethodSpecs specs, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc)
    {
        var calleeEnv = new BlockEnv { ThisOverride = receiver };
        for (var i = 0; i < method.Parameters.Length && i < args.Count; i++)
        {
            calleeEnv.Vars[method.Parameters[i]] = args[i];
            // The callee's contract and body are written against the declaration's parameters, which differ from the
            // parameters of a constructed generic instantiation.
            if (method.OriginalDefinition.Parameters.Length == method.Parameters.Length)
                calleeEnv.Vars[method.OriginalDefinition.Parameters[i]] = args[i];
            if (IsClosedEnum(method.Parameters[i].Type, out var paramEnum, out var paramEnumVals))
            {
                EmitSafetyObligation("Precondition",
                    $"Closed enum argument '{method.Parameters[i].Name}' for '{method.ContainingType?.Name}.{method.Name}'",
                    loc, gamma, BuildClosedEnumFormula(args[i].Term, paramEnumVals),
                    $"Argument passed to closed enum parameter '{paramEnum!.Name}' must be a declared member.");
            }
            if (VerifiableSymbolHelpers.IsNonDefaultParameter(method.Parameters[i], _nonDefaultImmutableArrays) &&
                _types.TryGetSequenceInfo(args[i].Type, out _, out var argSeqId, out _, out var argIsImmArr) &&
                argIsImmArr)
            {
                EmitSafetyObligation("Precondition",
                    $"[NonDefault] argument '{method.Parameters[i].Name}' for '{method.ContainingType?.Name}.{method.Name}'",
                    loc, gamma, $"(not (seq_is_default_{argSeqId} {args[i].Term}))",
                    $"Parameter '{method.Parameters[i].Name}' is marked [NonDefault] and cannot receive default(ImmutableArray).");
            }
        }

        foreach (var req in specs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, req.StubMethod, args);
            }
        }

        foreach (var ens in specs.Ensures)
        {
            if (ens.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, ens.StubMethod, args);
            }
        }

        return calleeEnv;
    }

    /// <summary>The callee's body as a term, when the body is one that may stand for the call; otherwise null.</summary>
    private SmtTypedTerm? TryLowerHelperDefinition(IMethodSymbol method, IReadOnlyList<SmtTypedTerm> args, BlockEnv calleeEnv, string gamma, bool implementationCall, int inlineDepth)
    {
        var definitional = VerifiableSymbolHelpers.IsProved(method) &&
            !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.GhostAttr);
        SmtTypedTerm? definition = null;
        if ((!implementationCall || definitional) && !method.ReturnsVoid &&
            !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) &&
            UsesBitVectors(method) == _types.UseBitVec && RequiresNoOverflow(method) == _requireNoOverflow &&
            method.ContainingType is not null &&
            (!method.IsVirtual && !method.IsOverride || method.IsSealed || method.ContainingType.IsSealed) &&
            !method.ReturnsByRef && !method.ReturnsByRefReadonly && method.Parameters.All(p => p.RefKind == RefKind.None) &&
            inlineDepth < 8 && SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, method, out _, out var body, out var bodyStubMethod, allowLeadingContracts: true) &&
            CanUseHelperBody(body!))
        {
            if (bodyStubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, bodyStubMethod, args);
            }

            try
            {
                // The helper's own check refuses this, and a method that is not checked is an error there (#250).
                if (FindRuntimeTypeDependence(body!, _compilation) is { } runtimeTypeReason) throw new ContractLoweringException(runtimeTypeReason);
                definition = _translator.ConvertTo(LowerExpression(body!, gamma, calleeEnv, emitObligations: false, inlineDepth + 1), method.ReturnType);
            }
            catch (ContractLoweringException) when (implementationCall)
            {
                // Non-definitional calls retain their usual modular interpretation: no definition of the result.
                definition = null;
            }
        }

        return definition;
    }

    /// <summary>Assumes what is known of a call's result from its type: the type's rules, a non-null type parameter, a [NonDefault] return.</summary>
    private void AssumeHelperResultFacts(IMethodSymbol method, SmtTypedTerm retTerm, string gamma, Location loc)
    {
        // A generic method's return was checked against its type parameter, which has no rules, so the rules of the type
        // argument are not assumed of it: `default(T)` or `new T()` may have made it (#145).
        var resultFromTypeParameter = MentionsTypeParameter((method.ReducedFrom ?? method).OriginalDefinition.ReturnType);
        if (resultFromTypeParameter) _withoutTypeRules++;
        try
        {
            EmitTypeAssumptions(retTerm, loc);
            AssumeStringReadInFits(retTerm, gamma, loc);
        }
        finally
        {
            if (resultFromTypeParameter) _withoutTypeRules--;
        }

        AssumeNonNullTypeParameterReturn(method, retTerm);

        if (!_nonDefaultImmutableArrays &&
            VerifiableSymbolHelpers.IsNonDefaultReturn(method, globalNonDefault: false) &&
            _types.TryGetSequenceInfo(retTerm.Type, out _, out var retSeqId, out _, out var retIsImmArr) &&
            retIsImmArr)
        {
            AddAssertion(
                $"(=> {gamma} (not (seq_is_default_{retSeqId} {retTerm.Term})))",
                "NonDefault",
                $"[NonDefault] return of '{method.ContainingType?.Name}.{method.Name}'",
                loc);
        }
    }

    /// <summary>Assumes the postconditions of a call (proved where the callee is declared), about its result <paramref name="retTerm"/>.</summary>
    private void AssumeCalleeEnsures(IMethodSymbol method, MethodSpecs specs, BlockEnv calleeEnv, SmtTypedTerm? retTerm,
        IReadOnlyList<string> calleeRequires, string gamma, Location loc)
    {
        if (specs.Ensures.Count > 0)
        {
            calleeEnv.SpecResult = retTerm;
            foreach (var ens in specs.Ensures)
            {
                if (ens.LambdaParam is not null && retTerm is not null)
                {
                    calleeEnv.Vars[ens.LambdaParam] = retTerm;
                }

                try
                {
                    var effectiveGamma = gamma;
                    if (ens.GuardCondition is not null)
                    {
                        var guardTerm = LowerExpression(ens.GuardCondition, gamma, calleeEnv, emitObligations: false);
                        effectiveGamma = CombineAnd(gamma, guardTerm.Term);
                    }
                    var ensTerm = LowerExpression(ens.BodyExpr, effectiveGamma, calleeEnv, emitObligations: false);
                    var ensLoc = ens.Location != Location.None ? ens.Location : loc;
                    _calleeGuarantees.Add(new CalleeGuarantee(
                        $"{method.ContainingType?.Name}.{method.Name}: {ens.DisplayText}",
                        ens.Because,
                        loc,
                        ensLoc,
                        calleeRequires.Aggregate(effectiveGamma, CombineAnd),
                        ensTerm.Term,
                        _assertions.Count,
                        _obligations.Count));
                    AddAssertion(
                        $"(=> {effectiveGamma} {ensTerm.Term})",
                        "CalleeEnsures",
                        $"{method.ContainingType?.Name}.{method.Name}: {ens.DisplayText}",
                        ensLoc,
                        ens.Because,
                        ens.Clause);
                }
                catch (ContractLoweringException ex)
                {
                    _errors.Add((ens.DisplayText, loc, ex.Message));
                }
            }
        }
    }

    /// <summary>
    /// Assumes a constructor's postconditions about the object it built, <paramref name="built"/>, as a method call
    /// assumes its callee's (#116). They were proved where the constructor's body ends (or, for one of another
    /// assembly, are what its metadata exports). For a <c>: base(...)</c> call, a postcondition that reads a virtual
    /// member is not assumed: the derived type may override it.
    /// </summary>
    private void AssumeConstructorEnsures(
        IMethodSymbol ctor,
        MethodSpecs specs,
        BlockEnv calleeEnv,
        SmtTypedTerm built,
        IReadOnlyList<string> calleeRequires,
        string gamma,
        Location loc,
        bool chained)
    {
        if (specs.Ensures.Count == 0) return;

        var ensEnv = calleeEnv.Clone();
        ensEnv.ThisOverride = built;
        ensEnv.SpecResult = built;
        var sameType = SymbolEqualityComparer.Default.Equals(ctor.ContainingType, built.Type);
        foreach (var ens in specs.Ensures)
        {
            if (chained && !sameType && ReadsOverridableMember(ens)) continue;
            if (ens.LambdaParam is not null)
            {
                ensEnv.Vars[ens.LambdaParam] = built;
            }

            try
            {
                var effectiveGamma = gamma;
                if (ens.GuardCondition is not null)
                {
                    var guardTerm = LowerExpression(ens.GuardCondition, gamma, ensEnv, emitObligations: false);
                    effectiveGamma = CombineAnd(gamma, guardTerm.Term);
                }

                var ensTerm = LowerExpression(ens.BodyExpr, effectiveGamma, ensEnv, emitObligations: false);
                var ensLoc = ens.Location != Location.None ? ens.Location : loc;
                var label = $"{ctor.ContainingType?.Name}.{ctor.ContainingType?.Name}: {ens.DisplayText}";
                _calleeGuarantees.Add(new CalleeGuarantee(
                    label,
                    ens.Because,
                    loc,
                    ensLoc,
                    calleeRequires.Aggregate(effectiveGamma, CombineAnd),
                    ensTerm.Term,
                    _assertions.Count,
                    _obligations.Count));
                AddAssertion($"(=> {effectiveGamma} {ensTerm.Term})", "CalleeEnsures", label, ensLoc, ens.Because, ens.Clause);
            }
            catch (ContractLoweringException)
            {
                // A postcondition that cannot be lowered here is not assumed, which only weakens what is known.
            }
        }
    }

    private static bool ReadsOverridableMember(EnsuresSpec ens) =>
        new[] { ens.BodyExpr, ens.GuardCondition }.Where(o => o is not null).SelectMany(o => o!.DescendantsAndSelf()).Any(o =>
            o is IMemberReferenceOperation { Member: { } m } && (m.IsVirtual || m.IsAbstract || m.IsOverride) ||
            o is IInvocationOperation { TargetMethod: { } t } && (t.IsVirtual || t.IsAbstract || t.IsOverride));

    private bool CanUseHelperBody(IOperation body) =>
        !body.DescendantsAndSelf().Any(op =>
            (op is IAssignmentOperation assign && !IsObjectOrWithInitializerAssignment(assign)) ||
            op is IIncrementOrDecrementOperation ||
            op is ILocalReferenceOperation ||
            (op is IAnonymousFunctionOperation anon && !IsLinqCallbackAnonymousFunction(anon)) ||
            op is IConversionOperation { OperatorMethod: not null } ||
            op is IBinaryOperation { OperatorMethod: { } binary } && !IsBuiltInValueOperator(binary) ||
            op is IUnaryOperation { OperatorMethod: { } unary } && !IsBuiltInValueOperator(unary) ||
            op is IObjectCreationOperation obj &&
                CalendarArithmetic.Classify(obj.Type) == CalendarTypeKind.None &&
                !_structure.IsProjection(obj));

    private static bool IsObjectOrWithInitializerAssignment(IAssignmentOperation assign) =>
        assign is ISimpleAssignmentOperation && assign.Parent is IObjectOrCollectionInitializerOperation;

    private static bool IsLinqCallbackAnonymousFunction(IAnonymousFunctionOperation anon)
    {
        for (var cur = anon.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IArgumentOperation arg && arg.Parent is IInvocationOperation inv)
            {
                var orig = Verifiable.Shared.CheckedCodeRules.FrameworkName(inv.TargetMethod.ContainingType);
                if (orig is "System.Linq.Enumerable" or "System.Linq.ImmutableArrayExtensions")
                {
                    return true;
                }
                return string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal) && inv.TargetMethod.Name is "ForAll" or "Exists" or "Sum";
            }
            if (cur is not (IDelegateCreationOperation or IConversionOperation))
            {
                return false;
            }
        }
        return false;
    }

    private static bool IsBuiltInValueOperator(IMethodSymbol method) =>
        method.ContainingType.SpecialType is SpecialType.System_Decimal or SpecialType.System_String ||
        CalendarArithmetic.Classify(method.ContainingType) != CalendarTypeKind.None ||
        method.IsImplicitlyDeclared && method.ContainingType.IsRecord;

    private void CheckMethodRequires(
        IMethodSymbol callee,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> args,
        string gamma,
        Location callLoc)
    {
        var calleeSpecs = ExtractMethodSpecs(_compilation, callee, default);
        _errors.AddRange(calleeSpecs.Errors);

        if (calleeSpecs.Requires.Count == 0) return;

        using var typeArguments = GenericMemberScope(callee);
        var calleeEnv = new BlockEnv { ThisOverride = recvTerm };
        for (var i = 0; i < callee.Parameters.Length && i < args.Count; i++)
        {
            calleeEnv.Vars[callee.Parameters[i]] = args[i];
        }

        foreach (var req in calleeSpecs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, callee, req.StubMethod, args);
            }
        }

        CheckMethodRequires(callee, calleeSpecs, calleeEnv, gamma, callLoc);
    }

    /// <summary>Emits a goal for each callee precondition and returns them as formulas, guards included.</summary>
    private List<string> CheckMethodRequires(IMethodSymbol callee, MethodSpecs calleeSpecs, BlockEnv calleeEnv, string gamma, Location callLoc)
    {
        var lowered = new List<string>();
        foreach (var req in calleeSpecs.Requires)
        {
            try
            {
                var effectiveGamma = gamma;
                string? guard = null;
                if (req.GuardCondition is not null)
                {
                    guard = LowerSpecGoal(req.GuardCondition, gamma, calleeEnv).Term;
                    effectiveGamma = CombineAnd(gamma, guard);
                }

                var reqTerm = LowerSpecGoal(req.Condition, effectiveGamma, calleeEnv);
                lowered.Add(guard is null ? reqTerm.Term : $"(=> {guard} {reqTerm.Term})");
                var clauses = ExtractGoalClauses(req.Condition, effectiveGamma, calleeEnv);
                AddObligation(
                    "Precondition",
                    $"{req.DisplayText} on {callee.ContainingType?.Name}.{callee.Name}",
                    callLoc,
                    effectiveGamma,
                    reqTerm.Term,
                    req.Because,
                    contractLocation: req.Location,
                    contractLocationLabel: $"The callee precondition on `{callee.ContainingType?.Name}.{callee.Name}` is declared here:",
                    goalClauses: clauses);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((req.DisplayText, callLoc, ex.Message));
            }
        }

        return lowered;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compilation, object> RegexUseCache = new();

    /// <summary>True when the program mentions <c>Regex</c> at all, so that regex-related string assumptions are worth their cost.</summary>
    private bool CompilationUsesRegex() =>
        (bool)RegexUseCache.GetValue(_compilation, c =>
            c.SyntaxTrees.Any(t => t.GetText().ToString().IndexOf("Regex", StringComparison.Ordinal) >= 0));

    /// <summary>
    /// A verified method declared, with annotations, to return a non-nullable type parameter proved its return is not null
    /// where that type parameter's type argument is not nullable (VerifyNonNullReturn, #268).
    /// </summary>
    private void AssumeNonNullTypeParameterReturn(IMethodSymbol method, SmtTypedTerm retTerm)
    {
        if ((method.ReducedFrom ?? method).OriginalDefinition.ReturnType is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated } &&
            VerifiableSymbolHelpers.IsProved(method))
        {
            AssumeTypeParameterValueNotNull("true", retTerm);
        }
    }

    private readonly HashSet<ITypeSymbol> _assumptionsInProgress = new(SymbolEqualityComparer.Default);
    private int _assumptionDepth;
    private const int MaxAssumptionDepth = 16;

    /// <summary>
    /// The rules of a parameter's type, assumed of it on entry. An <c>[AllowNull]</c> parameter may be null whatever its type
    /// says (its callers need not prove it is not), so that is not assumed of it (ng45).
    /// </summary>
    private void EmitParameterAssumptions(IParameterSymbol parameter, SmtTypedTerm value, Location loc)
    {
        var allowsNull = AllowsNull(parameter);
        if (allowsNull) _withoutNonNullAnnotations++;
        try
        {
            EmitTypeAssumptions(value, loc);
        }
        finally
        {
            if (allowsNull) _withoutNonNullAnnotations--;
        }
    }

    private void EmitTypeAssumptions(SmtTypedTerm value, Location loc)
    {
        // Cycle guard: a type that reaches itself through its fields (a delegate's Target, a recursive record) is
        // unfolded once per path and to a bounded depth, so the walk always ends.
        if (_assumptionDepth >= MaxAssumptionDepth || !_assumptionsInProgress.Add(value.Type))
        {
            return;
        }

        _assumptionDepth++;
        try
        {
            EmitTypeAssumptionsCore(value, loc);
        }
        finally
        {
            _assumptionDepth--;
            _assumptionsInProgress.Remove(value.Type);
        }
    }

    /// <summary>
    /// While positive, <see cref="EmitTypeAssumptions"/> asserts only the shape of a value (integer ranges, collection
    /// counts), not the rules someone wrote (<c>IsValid</c>, <c>[Invariant]</c>): for the object a constructor is building.
    /// </summary>
    private int _withoutTypeRules;

    /// <summary>While positive, <see cref="EmitTypeAssumptions"/> does not assume non-nullable references are non-null.</summary>
    private int _withoutNonNullAnnotations;

    /// <summary>
    /// The term of a variable a loop carries round while its type's rules are assumed at the loop's head: it may be null
    /// whatever its type says, but its parts and fields are not null where their types say so (#347).
    /// </summary>
    private string? _mayBeNullTerm;

    /// <summary>Whether <paramref name="value"/> may be null whatever its type says (<see cref="_withoutNonNullAnnotations"/>, <see cref="_mayBeNullTerm"/>).</summary>
    private bool MayBeNullWhateverItsType(SmtTypedTerm value) =>
        _withoutNonNullAnnotations > 0 || string.Equals(value.Term, _mayBeNullTerm, StringComparison.Ordinal);

    /// <summary>Can a derived type or an implementation replace this member? (Interface members are virtual or abstract.)</summary>
    internal static bool IsOverridable(ISymbol member) =>
        !member.IsStatic && !member.IsSealed &&
        (member.IsVirtual || member.IsAbstract || member.IsOverride || member.ContainingType?.TypeKind == TypeKind.Interface);

    internal static bool IsExactType(ITypeSymbol? type) =>
        type is not null and not ITypeParameterSymbol && type.TypeKind != TypeKind.Interface && (type.IsSealed || type.IsValueType);

    /// <summary>
    /// The receiver's type when no other implementation can run: a sealed class or a struct, looked for through reference
    /// and boxing conversions (which keep the operand's term, or for an upcast to a base class its fields: see
    /// <see cref="SmtTypeSystem.TryUndoUpcast"/>). <paramref name="throughConversion"/> is true when it was
    /// found under a conversion, and <paramref name="throughUpcast"/> when one of them was an upcast to a base class.
    /// Null when the type that runs is not known.
    /// </summary>
    private ITypeSymbol? ExactReceiverType(IOperation instance, out bool throughConversion, out bool throughUpcast)
    {
        throughConversion = false;
        throughUpcast = false;
        var op = instance;
        while (true)
        {
            if (IsExactType(op.Type)) return op.Type;
            if (op is IConversionOperation { Conversion.IsUserDefined: false, Type.IsReferenceType: true } conv &&
                conv.Operand.Type is { } operandType && _types.GetSort(operandType) != _types.GetSort(conv.Type!))
            {
                throughConversion = true;
                throughUpcast |= _types.IsProperBaseClass(operandType, conv.Type!);
                op = conv.Operand;
                continue;
            }
            if (op is IParenthesizedOperation paren)
            {
                op = paren.Operand;
                continue;
            }
            return null;
        }
    }

    /// <summary>The member of <paramref name="exactType"/> that runs for <paramref name="member"/>: its implementation or most-derived override.</summary>
    internal static T? ExactImplementation<T>(ITypeSymbol exactType, T member) where T : class, ISymbol
    {
        if (member.ContainingType?.TypeKind == TypeKind.Interface)
            return exactType.FindImplementationForInterfaceMember(member) as T;
        for (var t = exactType; t is not null; t = t.BaseType)
        {
            foreach (var candidate in t.GetMembers(member.Name).OfType<T>())
            {
                for (ISymbol? m = candidate; m is not null; m = m switch { IMethodSymbol ms => ms.OverriddenMethod, IPropertySymbol ps => ps.OverriddenProperty, _ => null })
                {
                    if (SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, member.OriginalDefinition)) return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="op"/> reads an element of a list whose elements the model knows keep their type's not-null
    /// rule: one that came in with its type's rules (<see cref="TrustContainer"/>) or that a query made of items known not
    /// to be null (<see cref="KnowElements"/>), where the element type the list's type gives at that position says so. The
    /// fact is the one assumed where the element is read (<see cref="EmitElementAssumptionsIfTrusted"/>); a read inside a
    /// quantifier has no such fact of its own. C#'s analysis says nothing here (#268).
    /// </summary>
    private bool IsKnownNonNullElementRead(IOperation? op)
    {
        while (op is IConversionOperation { IsImplicit: true } or IParenthesizedOperation)
            op = op is IConversionOperation conv ? conv.Operand : ((IParenthesizedOperation)op).Operand;
        if (_withoutTypeRules > 0 || op is not IPropertyReferenceOperation { Property.IsIndexer: true, Instance: { } instance } ||
            !_loweredValues.TryGetValue(instance, out var container) ||
            !_types.TryGetSequenceInfo(container.Type, out _, out _, out var elemType, out _))
        {
            return false;
        }

        var known = _trustedContainers.Contains(container.Term) ? elemType
            : _knownElementContainers.TryGetValue(container.Term, out var proved) ? proved : null;
        return known is not null && IsAnnotatedNonNullReference(known);
    }

    /// <summary>A class or record type (modelled with a null case) that the nullable annotations say is not null.</summary>
    private bool IsAnnotatedNonNullReference(ITypeSymbol type)
    {
        if (!type.IsReferenceType || type.NullableAnnotation != NullableAnnotation.NotAnnotated || !_types.TryGetNullTerm(type, out _))
        {
            return false;
        }

        // A type parameter's values are not null only where its type argument is not nullable (#268).
        return type is not ITypeParameterSymbol typeParameter || TypeParameterIsNonNullable(typeParameter);
    }

    /// <summary>
    /// A static field or auto-property is known only to have its type (#145), but a non-nullable class type says it is
    /// not null, as for parameters and fields (#150); its other rules are not assumed.
    /// </summary>
    private void AssumeAnnotatedNotNull(SmtTypedTerm value, Location loc)
    {
        if (IsAnnotatedNonNullReference(value.Type)) AssumeNotNull(value, loc);
    }

    private void AssumeNotNull(SmtTypedTerm value, Location loc)
    {
        if (_types.TryGetNullTerm(value.Type, out var nullTerm))
        {
            AddAssertion($"(not (= {value.Term} {nullTerm}))", "NonNullReference", $"{value.Type.Name} is not null", loc);
            _knownNonNullTerms.Add(value.Term);
        }
    }

    private void EmitTypeAssumptionsCore(SmtTypedTerm value, Location loc)
    {
        if (AssumeIntegralRange(value, loc)) return;

        // A value that comes in from outside (a parameter, a field of one, a call's result) with a non-nullable reference
        // type is taken to be non-null, as the nullable annotations say (#150). A constructor's own object is excluded:
        // its fields are still null until it stores them.
        if (IsAnnotatedNonNullReference(value.Type) && _withoutTypeRules == 0 && !MayBeNullWhateverItsType(value))
        {
            AssumeNotNull(value, loc);
        }

        if (TryAssumeTextOrIndexFacts(value, loc)) return;

        if (TryAssumeEnumCalendarOrNullableFacts(value, loc)) return;

        AssumeCollectionFacts(value, loc);

        if (value.Type is INamedTypeSymbol resNamed &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(resNamed), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
            _types.TryGetComposite(resNamed, out var resComp))
        {
            var isSuccess = $"({resComp!.Fields.First(f => f.Name == "IsSuccess").AccessorName} {value.Term})";
            var valField = resComp.Fields.First(f => f.Name == "Value");
            EmitOnDemandElementAssumptions(isSuccess, new SmtTypedTerm($"({valField.AccessorName} {value.Term})", valField.Type), loc);
            return;
        }

        if (SmtTypeSystem.TryGetIsValidMethod(value.Type, out var isValidMethod) &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, isValidMethod!, out var paramSym, out var isValidBody))
        {
            if (_withoutTypeRules > 0) return;
            AssumeIsValidRule(value, isValidMethod, paramSym, isValidBody, loc);
            return;
        }

        AssumeInvariantMembers(value, loc);

        AssumeFieldFacts(value, loc);
    }

    /// <summary>The facts of a char span, an Index, a Range or a string. False for any other type.</summary>
    private bool TryAssumeTextOrIndexFacts(SmtTypedTerm value, Location loc)
    {
        if (SmtTypeSystem.IsCharSpanOrMemory(value.Type))
        {
            // A span or memory of chars is a string that is never null (the span of a null string is empty), of at most Array.MaxLength
            // chars (#203); its characters are UTF-16 code units as a string's are.
            AddAssertion($"(not (= {value.Term} str-null))", "SpanAxiom", $"{value.Type.Name} is never null", loc);
            AddAssertion($"(<= (str.len (str-text {value.Term})) 2147483591)", "SpanAxiom", $"{value.Type.Name}.Length is at most Array.MaxLength", loc);
            if (CompilationUsesRegex())
            {
                AddAssertion(RegexModel.BmpStringAssumption(value.Term), "StringAxiom", "string characters are UTF-16 code units", loc);
            }
            return true;
        }

        if (SmtTypeSystem.IsIndexType(value.Type))
        {
            AddAssertion($"(and (<= (- 2147483648) {value.Term}) (<= {value.Term} 2147483647))", "IndexRange", "System.Index holds an int", loc);
            return true;
        }

        if (SmtTypeSystem.IsRangeType(value.Type))
        {
            AddAssertion($"(and (<= (- 2147483648) (rng_start {value.Term})) (<= (rng_start {value.Term}) 2147483647) (<= (- 2147483648) (rng_end {value.Term})) (<= (rng_end {value.Term}) 2147483647))",
                "IndexRange", "System.Range holds two ints", loc);
            return true;
        }

        if (value.Type.SpecialType == SpecialType.System_String)
        {
            // A .NET string is a sequence of UTF-16 code units, but Z3's characters reach U+2FFFF; without this a
            // regex over a full-BMP class could be "refuted" by a character no string can hold.
            if (CompilationUsesRegex())
            {
                AddAssertion(RegexModel.BmpStringAssumption(value.Term), "StringAxiom", "string characters are UTF-16 code units", loc);
            }
            return true;
        }

        return false;
    }

    /// <summary>The facts of an enum, a calendar value or a nullable value. False for any other type.</summary>
    private bool TryAssumeEnumCalendarOrNullableFacts(SmtTypedTerm value, Location loc)
    {
        if (value.Type.TypeKind == TypeKind.Enum &&
            TryGetIntegralBounds(value.Type, out var eMin, out var eMax, out _, out _))
        {
            AddAssertion(
                $"(and (>= {value.Term} {CalendarArithmetic.FormatBigInt(eMin)}) (<= {value.Term} {CalendarArithmetic.FormatBigInt(eMax)}))",
                "EnumRange", $"{value.Type.Name} underlying range", loc);

            if (_withoutTypeRules == 0 && IsClosedEnum(value.Type, out _, out var closedVals))
            {
                AddAssertion(BuildClosedEnumFormula(value.Term, closedVals),
                    "ClosedEnum", $"{value.Type.Name} declared members", loc);
            }
            return true;
        }

        var calKind = CalendarArithmetic.Classify(value.Type);
        if (calKind != CalendarTypeKind.None)
        {
            EmitCalendarAssumptions(value.Term, calKind, guardCond: null, loc);
            return true;
        }

        if (_types.TryGetNullableInfo(value.Type, out _, out var optId, out var optInner))
        {
            EmitOnDemandElementAssumptions(
                $"(not (= {value.Term} opt-none-{optId}))",
                new SmtTypedTerm($"(opt-val-{optId} {value.Term})", optInner!),
                loc);
            return true;
        }

        return false;
    }

    /// <summary>The facts of a dictionary, a sequence, a stack or queue, or a set: its count, and what its elements are known to be.</summary>
    private void AssumeCollectionFacts(SmtTypedTerm value, Location loc)
    {
        // A collection's facts hold when it is not null; one whose type does not say it is not null may be (#268).
        var collectionGuard = AssumeCollectionNonNullOrGuard(value, loc);
        if (_types.TryGetDictionaryInfo(value.Type, out _, out var dictId, out var kType, out var vType))
        {
            TrustContainer(value);
            var kSort = _types.GetSort(kType!);
            EmitDictionaryValueAssumptions(value, dictId, kType!, vType!, guardCond: collectionGuard, loc);
            AddAssertion(Guarded(collectionGuard, $"(>= (map_count_{dictId} {value.Term}) 0)"), "CollectionAxiom", $"{value.Type.Name}.Count >= 0", loc);
            AddAssertion(Guarded(collectionGuard, $"(<= (map_count_{dictId} {value.Term}) 2147483647)"), "CollectionAxiom", $"{value.Type.Name}.Count fits an int", loc);
            AddAssertion(Guarded(collectionGuard, $"(= (= (map_count_{dictId} {value.Term}) 0) (= (map_has_{dictId} {value.Term}) ((as const (Array {kSort} Bool)) false)))"), "CollectionAxiom", $"{value.Type.Name} empty consistency", loc);
        }
        else if (_types.TryGetSequenceInfo(value.Type, out _, out var seqId, out var seqElemType, out var isImmArr))
        {
            TrustContainer(value);
            AddAssertion(Guarded(collectionGuard, $"(>= (seq_count_{seqId} {value.Term}) 0)"), "CollectionAxiom", $"{value.Type.Name}.Count >= 0", loc);
            // An ImmutableArray holds an array, and no .NET array is longer than Array.MaxLength (0x7FFFFFC7), so its
            // Length + 1 never overflows an int (#184). A list's Count is only known to fit an int.
            if (isImmArr)
                AddAssertion($"(<= (seq_count_{seqId} {value.Term}) 2147483591)", "CollectionAxiom", $"{value.Type.Name}.Length is at most Array.MaxLength", loc);
            else
                AddAssertion(Guarded(collectionGuard, $"(<= (seq_count_{seqId} {value.Term}) 2147483647)"), "CollectionAxiom", $"{value.Type.Name}.Count fits an int", loc);
            EmitSequenceElementAssumptions(value, seqId, seqElemType!, guardCond: collectionGuard, loc);
            if (isImmArr)
            {
                AddAssertion($"(=> (seq_is_default_{seqId} {value.Term}) (= (seq_count_{seqId} {value.Term}) 0))",
                    "CollectionAxiom", $"{value.Type.Name} default array has zero length", loc);
                if (_nonDefaultImmutableArrays)
                {
                    AddAssertion($"(not (seq_is_default_{seqId} {value.Term}))",
                        "NonDefault", $"{value.Type.Name} is non-default", loc);
                }
            }
        }
        else if (_types.TryGetStackQueueInfo(value.Type, out _, out var sqId, out _, out _))
        {
            AddAssertion(Guarded(collectionGuard, $"(>= (sq_count_{sqId} {value.Term}) 0)"), "CollectionAxiom", $"{value.Type.Name} size >= 0", loc);
        }
        else if (_types.TryGetSetInfo(value.Type, out _, out var setId, out var setElem))
        {
            var eSort = _types.GetSort(setElem!);
            AddAssertion(Guarded(collectionGuard, $"(>= (set_count_{setId} {value.Term}) 0)"), "CollectionAxiom", $"{value.Type.Name}.Count >= 0", loc);
            AddAssertion(Guarded(collectionGuard, $"(<= (set_count_{setId} {value.Term}) 2147483647)"), "CollectionAxiom", $"{value.Type.Name}.Count fits an int", loc);
            AddAssertion(Guarded(collectionGuard, $"(= (= (set_count_{setId} {value.Term}) 0) (= (set_has_{setId} {value.Term}) ((as const (Array {eSort} Bool)) false)))"), "CollectionAxiom", $"{value.Type.Name} empty consistency", loc);
        }
    }

    /// <summary>The IsValid rule of a constrained type holds of the value.</summary>
    private void AssumeIsValidRule(SmtTypedTerm value, IMethodSymbol? isValidMethod, IParameterSymbol? paramSym, IOperation? isValidBody, Location loc)
    {
        try
        {
            SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _, out var typeDesc);
            var unwrapped = _translator.UnwrapRefinedIfApplicable(value);
            var valEnv = new BlockEnv();
            if (paramSym is not null) valEnv.Vars[paramSym] = unwrapped;
            var invTerm = LowerAssumedTypeRule(isValidBody!, valEnv);
            var declLoc = isValidMethod!.Locations.FirstOrDefault() ?? loc;
            AddAssertion(invTerm.Term, "TypeAlias", $"{value.Type.Name}.IsValid", declLoc, typeDesc, TypeRuleClause(value.Type));
            // The rule holds wherever the value is read: what it says of a decimal's size and places too (#228).
            if (_assertionBinders.Count == 0 && _inQuantifierDepth == 0) RecordDecimalShapesFromPremise(invTerm.Term);
        }
        catch (ContractLoweringException ex)
        {
            _errors.Add(($"{value.Type.Name}.IsValid", loc, ex.Message));
        }
    }

    /// <summary>Each [Invariant] of the value's type holds of the value.</summary>
    private void AssumeInvariantMembers(SmtTypedTerm value, Location loc)
    {
        foreach (var invMember in _withoutTypeRules > 0 ? Enumerable.Empty<ISymbol>() : SmtTypeSystem.GetInvariantMembers(value.Type))
        {
            if (!SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, invMember, out _, out var invBody))
            {
                // An [Invariant] of another assembly that is not in its contract metadata (#104): constructing the type
                // here is refused (VER006), so values here come from that assembly and keep it; it is just not used.
                if (CrossAssemblyContractCache.IsForeign(_compilation, invMember)) continue;
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc,
                    $"[Invariant] member '{invMember.Name}' must be a single-expression method or property."));
                continue;
            }

            using var invariantTypeArguments = _types.PushTypeArguments(invMember);
            try
            {
                var invDesc = SmtTypeSystem.GetInvariantDescription(invMember);
                var invEnv = new BlockEnv { ThisOverride = value };
                var invTerm = LowerAssumedTypeRule(invBody!, invEnv);
                var invLoc = invMember.Locations.FirstOrDefault() ?? loc;
                AddAssertion(invTerm.Term, "TypeInvariant", $"[Invariant] {value.Type.Name}.{invMember.Name}", invLoc, invDesc, TypeRuleClause(invMember));
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc, ex.Message));
            }
        }
    }

    /// <summary>The facts of each stored field of the value.</summary>
    private void AssumeFieldFacts(SmtTypedTerm value, Location loc)
    {
        if (_types.TryGetComposite(value.Type, out var comp) &&
            !SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _))
        {
            foreach (var f in comp!.Fields)
            {
                var fieldTerm = new SmtTypedTerm($"({f.AccessorName} {value.Term})", f.Type);
                EmitTypeAssumptions(fieldTerm, loc);
                AssumeTypeParameterValueNotNull("true", fieldTerm);
                AssumeStringReadInFits(fieldTerm, "true", loc);
                if (f.IsNonDefault && !_nonDefaultImmutableArrays &&
                    _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                    fIsImmArr)
                {
                    AddAssertion($"(not (seq_is_default_{fSeqId} {fieldTerm.Term}))",
                        "NonDefault", $"[NonDefault] field '{value.Type.Name}.{f.Name}'", loc);
                }
            }
        }
    }

    private void EmitCalendarAssumptions(string term, CalendarTypeKind kind, string? guardCond, Location loc)
    {
        void Emit(string formula, string label)
        {
            var f = guardCond is null ? formula : $"(=> {guardCond} {formula})";
            AddAssertion(f, "CalendarAxiom", label, loc);
        }

        switch (kind)
        {
            case CalendarTypeKind.DateOnly:
                Emit($"(and (>= {term} {CalendarArithmetic.DateOnlyMinDayNumber}) (<= {term} {CalendarArithmetic.DateOnlyMaxDayNumber}))",
                    "DateOnly valid range");
                break;
            case CalendarTypeKind.DateTime:
                Emit($"(and (>= {term} {CalendarArithmetic.DateTimeMinTicks}) (<= {term} {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTime valid tick range");
                break;
            case CalendarTypeKind.TimeSpan:
                Emit($"(and (>= {term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}) (<= {term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks)}))",
                    "TimeSpan valid tick range");
                break;
            case CalendarTypeKind.TimeOnly:
                Emit($"(and (>= {term} 0) (<= {term} {CalendarArithmetic.TimeOnlyMaxTicks}))", "TimeOnly valid tick range");
                break;
            case CalendarTypeKind.DateTimeOffset:
                var utc = $"(dto_utc_ticks {term})";
                var off = $"(dto_offset_ticks {term})";
                Emit($"(and (>= {utc} {CalendarArithmetic.DateTimeMinTicks}) (<= {utc} {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTimeOffset UTC tick range");
                Emit($"(and (>= {off} {CalendarArithmetic.FormatLongInt(-CalendarArithmetic.MaxOffsetTicks)}) (<= {off} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.MaxOffsetTicks)}) (= (mod {off} {CalendarArithmetic.TicksPerMinute}) 0))",
                    "DateTimeOffset offset bounds");
                Emit($"(and (>= (+ {utc} {off}) {CalendarArithmetic.DateTimeMinTicks}) (<= (+ {utc} {off}) {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTimeOffset local tick range");
                break;
        }
    }

    private void EmitOnDemandElementAssumptions(string guardCond, SmtTypedTerm element, Location loc)
    {
        // Only the shape of a value is assumed while its type's rules are not (see _withoutTypeRules).
        if (_withoutTypeRules > 0) return;
        // A collection inside a value whose rules are assumed keeps its elements' rules too.
        TrustContainer(element);
        // Inside Spec.ForAll / Spec.Exists the element term mentions the bound index variable; a global assertion
        // about it would leave that variable unbound (Z3: unknown constant). Skipping it only drops an assumption, so it is sound.
        // A read in the term of a Spec.Sum is kept, so the sum can assume it at the indices it unfolds (#124).
        if (_inSpecQuantifierDepth > 0)
        {
            if (_sumElementReads.Count > 0) _sumElementReads.Peek().Add((guardCond, element));
            return;
        }
        // Cycle guard: bounded depth, so a self-referential element type cannot unfold forever.
        if (_typeWalkDepth >= MaxAssumptionDepth) return;
        _typeWalkDepth++;
        _entryAssumptionDepth++;
        try
        {
            EmitOnDemandElementAssumptionsCore(guardCond, element, loc);
        }
        finally
        {
            _entryAssumptionDepth--;
            _typeWalkDepth--;
        }
    }

    private void EmitOnDemandElementAssumptionsCore(string guardCond, SmtTypedTerm element, Location loc)
    {
        var key = guardCond + "|" + element.Term;
        if (!_emittedOnDemandKeys.Add(key)) return;

        if (TryAssumeGuardedEnumOrCalendarFacts(guardCond, element, loc)) return;

        if (TryEmitNullableOnDemandAssumptions(guardCond, element, loc)) return;

        // An element or field of a non-nullable class or record type is not null, as its annotation says (#150).
        if (IsAnnotatedNonNullReference(element.Type) && _types.TryGetNullTerm(element.Type, out var elementNull))
        {
            AddAssertion($"(=> {guardCond} (not (= {element.Term} {elementNull})))", "NonNullReference", $"{element.Type.Name} is not null", loc);
        }

        AssumeTypeParameterValueNotNull(guardCond, element);

        EmitCollectionElementAssumptions(guardCond, element, loc);
        if (_types.TryGetSequenceInfo(element.Type, out _, out var elSeqId, out var elElemType, out var elIsImmArr))
        {
            EmitSequenceElementAssumptions(element, elSeqId, elElemType!, guardCond, loc);
        }

        AssumeGuardedImmutableArrayFacts(guardCond, element, loc);

        if (SmtTypeSystem.TryGetIsValidMethod(element.Type, out var isValidMethod) &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, isValidMethod!, out var paramSym, out var isValidBody))
        {
            AssumeGuardedIsValidRule(guardCond, element, isValidMethod, paramSym, isValidBody, loc);
            return;
        }

        AssumeGuardedInvariantMembers(guardCond, element, loc);

        AssumeGuardedFieldFacts(guardCond, element, loc);
    }

    /// <summary>The facts of an enum or a calendar value, under a guard. False for any other type.</summary>
    private bool TryAssumeGuardedEnumOrCalendarFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (element.Type.TypeKind == TypeKind.Enum &&
            TryGetIntegralBounds(element.Type, out var eMin, out var eMax, out _, out _))
        {
            AddAssertion(
                $"(=> {guardCond} (and (>= {element.Term} {CalendarArithmetic.FormatBigInt(eMin)}) (<= {element.Term} {CalendarArithmetic.FormatBigInt(eMax)})))",
                "EnumRange", $"{element.Type.Name} underlying range", loc);

            if (IsClosedEnum(element.Type, out _, out var closedVals))
            {
                AddAssertion($"(=> {guardCond} {BuildClosedEnumFormula(element.Term, closedVals)})",
                    "ClosedEnum", $"{element.Type.Name} declared members", loc);
            }
            return true;
        }

        var calKind = CalendarArithmetic.Classify(element.Type);
        if (calKind != CalendarTypeKind.None)
        {
            EmitCalendarAssumptions(element.Term, calKind, guardCond, loc);
            return true;
        }

        return false;
    }

    /// <summary>An ImmutableArray element: its length is not negative, and the default array is empty.</summary>
    private void AssumeGuardedImmutableArrayFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (_types.TryGetSequenceInfo(element.Type, out _, out var elSeqId, out _, out var elIsImmArr) && elIsImmArr)
        {
            AddAssertion($"(=> {guardCond} (>= (seq_count_{elSeqId} {element.Term}) 0))",
                "CollectionAxiom", $"{element.Type.Name}.Count >= 0", loc);
            AddAssertion($"(=> {guardCond} (=> (seq_is_default_{elSeqId} {element.Term}) (= (seq_count_{elSeqId} {element.Term}) 0)))",
                "CollectionAxiom", $"{element.Type.Name} default array has zero length", loc);
            if (_nonDefaultImmutableArrays)
            {
                AddAssertion($"(=> {guardCond} (not (seq_is_default_{elSeqId} {element.Term})))",
                    "NonDefault", $"{element.Type.Name} is non-default", loc);
            }
        }
    }

    /// <summary>The IsValid rule of a constrained type holds of the element, under a guard.</summary>
    private void AssumeGuardedIsValidRule(string guardCond, SmtTypedTerm element, IMethodSymbol? isValidMethod, IParameterSymbol? paramSym, IOperation? isValidBody, Location loc)
    {
        try
        {
            SmtTypeSystem.TryGetConstrainedUnderlying(element.Type, out _, out var typeDesc);
            var unwrapped = _translator.UnwrapRefinedIfApplicable(element);
            var valEnv = new BlockEnv();
            if (paramSym is not null) valEnv.Vars[paramSym] = unwrapped;
            var invTerm = LowerAssumedTypeRule(isValidBody!, valEnv);
            var declLoc = isValidMethod!.Locations.FirstOrDefault() ?? loc;
            AddAssertion($"(=> {guardCond} {invTerm.Term})", "TypeAlias", $"{element.Type.Name}.IsValid", declLoc, typeDesc, TypeRuleClause(element.Type));
        }
        catch (ContractLoweringException ex)
        {
            _errors.Add(($"{element.Type.Name}.IsValid", loc, ex.Message));
        }
    }

    /// <summary>Each [Invariant] of the element's type holds of the element, under a guard.</summary>
    private void AssumeGuardedInvariantMembers(string guardCond, SmtTypedTerm element, Location loc)
    {
        foreach (var invMember in SmtTypeSystem.GetInvariantMembers(element.Type))
        {
            if (!SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, invMember, out _, out var invBody))
            {
                // An [Invariant] of another assembly that is not in its contract metadata (#104): constructing the type
                // here is refused (VER006), so values here come from that assembly and keep it; it is just not used.
                if (CrossAssemblyContractCache.IsForeign(_compilation, invMember)) continue;
                _errors.Add(($"{element.Type.Name}.{invMember.Name}", loc,
                    $"[Invariant] member '{invMember.Name}' must be a single-expression method or property."));
                continue;
            }

            using var invariantTypeArguments = _types.PushTypeArguments(invMember);
            try
            {
                var invDesc = SmtTypeSystem.GetInvariantDescription(invMember);
                var invEnv = new BlockEnv { ThisOverride = element };
                var invTerm = LowerAssumedTypeRule(invBody!, invEnv);
                var invLoc = invMember.Locations.FirstOrDefault() ?? loc;
                AddAssertion($"(=> {guardCond} {invTerm.Term})", "TypeInvariant", $"[Invariant] {element.Type.Name}.{invMember.Name}", invLoc, invDesc, TypeRuleClause(invMember));
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{element.Type.Name}.{invMember.Name}", loc, ex.Message));
            }
        }
    }

    /// <summary>The facts of each stored field of the element, under a guard.</summary>
    private void AssumeGuardedFieldFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (_types.TryGetComposite(element.Type, out var comp) &&
            !SmtTypeSystem.TryGetConstrainedUnderlying(element.Type, out _))
        {
            foreach (var f in comp!.Fields)
            {
                var fieldTerm = new SmtTypedTerm($"({f.AccessorName} {element.Term})", f.Type);
                EmitOnDemandElementAssumptions(guardCond, fieldTerm, loc);
                if (f.IsNonDefault && !_nonDefaultImmutableArrays &&
                    _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                    fIsImmArr)
                {
                    AddAssertion($"(=> {guardCond} (not (seq_is_default_{fSeqId} {fieldTerm.Term})))",
                        "NonDefault", $"[NonDefault] field '{element.Type.Name}.{f.Name}'", loc);
                }
            }
        }
    }

    private (string Gamma, BlockEnv Env) MergeIncomingEdges(List<IncomingEdge> edges)
    {
        if (edges.Count == 1)
        {
            return (edges[0].ReachCond, edges[0].Env.Clone());
        }

        var gamma = edges.Any(e => e.ReachCond == "true")
            ? "true"
            : "(or " + string.Join(" ", edges.Select(e => e.ReachCond)) + ")";

        // Each edge's condition holds its block's condition, so after a chain of diamonds (`a ?? b ?? c`, or any run of
        // if/else) the textual condition would double at every join. A name for it keeps the formula linear.
        if (gamma != "true")
        {
            gamma = ShareTerm("reach", new SmtTypedTerm(gamma, _compilation.GetSpecialType(SpecialType.System_Boolean))).Term;
        }

        var mergedEnv = new BlockEnv
        {
            ThisOverride = MergeThis(edges),
            SpecResult = edges[0].Env.SpecResult,
            BuildsThis = edges.Exists(e => e.Env.BuildsThis),
        };
        MergeCaptureAliases(edges, mergedEnv);
        MergeVariables(edges, mergedEnv);
        MergeCaptures(edges, mergedEnv);

        return (gamma, mergedEnv);
    }

    /// <summary>Gives each variable its value after the join: the one value when every edge agrees, otherwise a choice by the edge taken.</summary>
    private void MergeVariables(List<IncomingEdge> edges, BlockEnv mergedEnv)
    {
        var allSyms = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var e in edges)
        {
            foreach (var k in e.Env.Vars.Keys) allSyms.Add(k);
        }

        foreach (var sym in allSyms)
        {
            var values = edges
                .Where(e => e.Env.Vars.ContainsKey(sym))
                .Select(e => (e.ReachCond, Val: e.Env.Vars[sym]))
                .ToList();

            if (values.Count == 0) continue;
            if (values.All(v => v.Val.Term == values[0].Val.Term))
            {
                mergedEnv.Vars[sym] = WithPartsKnownOfAll(values[0].Val, values.Select(v => v.Val).ToList());
                continue;
            }
            if (MergeOfDifferentSequenceKinds(values.Select(v => v.Val).ToList(), GetSymbolType(sym)) is { } opaqueVar)
            {
                mergedEnv.Vars[sym] = opaqueVar;
                continue;
            }

            // A part of the merged value is not null by its type only where it is so on every edge (#342).
            var type = _translator.PartsKnownOfAll(values.Select(v => v.Val.Type).ToList());
            var iteExpr = values[values.Count - 1].Val.Term;
            for (var i = values.Count - 2; i >= 0; i--)
            {
                iteExpr = $"(ite {values[i].ReachCond} {values[i].Val.Term} {iteExpr})";
            }
            if (values.All(v => _trustedContainers.Contains(v.Val.Term))) _trustedContainers.Add(iteExpr);

            mergedEnv.Vars[sym] = BindSsaValue("phi_" + SmtTypeSystem.SymbolPart(sym.Name), new SmtTypedTerm(iteExpr, type));
        }
    }

    /// <summary>Gives each captured value its value after the join, as MergeVariables does for variables.</summary>
    private void MergeCaptures(List<IncomingEdge> edges, BlockEnv mergedEnv)
    {
        var allCaptures = new HashSet<CaptureId>();
        foreach (var e in edges)
        {
            foreach (var k in e.Env.Captures.Keys) allCaptures.Add(k);
        }

        foreach (var cap in allCaptures)
        {
            var values = edges
                .Where(e => e.Env.Captures.ContainsKey(cap))
                .Select(e => (e.ReachCond, Val: e.Env.Captures[cap]))
                .ToList();

            if (values.Count == 0) continue;
            if (values.All(v => v.Val.Term == values[0].Val.Term))
            {
                mergedEnv.Captures[cap] = WithPartsKnownOfAll(values[0].Val, values.Select(v => v.Val).ToList());
                continue;
            }
            if (values.Select(v => v.Val.Type).FirstOrDefault(IsOpenSequenceInterface) is { } openType &&
                MergeOfDifferentSequenceKinds(values.Select(v => v.Val).ToList(), openType) is { } opaqueCap)
            {
                mergedEnv.Captures[cap] = opaqueCap;
                continue;
            }

            var type = _translator.PartsKnownOfAll(values.Select(v => v.Val.Type).ToList());
            var iteExpr = values[values.Count - 1].Val.Term;
            for (var i = values.Count - 2; i >= 0; i--)
            {
                iteExpr = $"(ite {values[i].ReachCond} {values[i].Val.Term} {iteExpr})";
            }
            if (values.All(v => _trustedContainers.Contains(v.Val.Term))) _trustedContainers.Add(iteExpr);

            mergedEnv.Captures[cap] = BindSsaValue("phi_cap", new SmtTypedTerm(iteExpr, type));
        }
    }

    /// <summary>
    /// <paramref name="value"/>, the one term every edge in <paramref name="values"/> gives a variable, with a type that
    /// says a part is not null only where each edge's does (<see cref="ContractExpressionTranslator.PartsKnownOfAll"/>).
    /// </summary>
    private SmtTypedTerm WithPartsKnownOfAll(SmtTypedTerm value, IReadOnlyList<SmtTypedTerm> values)
    {
        if (values.All(v => SymbolEqualityComparer.IncludeNullability.Equals(v.Type, value.Type)))
        {
            return value;
        }

        return value with { Type = _translator.PartsKnownOfAll(values.Select(v => v.Type).ToList()) };
    }

    /// <summary>
    /// The receiver where branches meet. Only a constructor changes it, by storing the fields of the object it builds,
    /// so the branches can disagree only there (#116).
    /// </summary>
    private SmtTypedTerm? MergeThis(List<IncomingEdge> edges)
    {
        var first = edges[0].Env.ThisOverride;
        if (first is null || edges.All(e => e.Env.ThisOverride is { } t && t.Term == first.Term))
        {
            return first;
        }

        var withThis = edges.Where(e => e.Env.ThisOverride is not null).ToList();
        if (withThis.Count != edges.Count)
        {
            return FreshConstructedThis();
        }

        var iteExpr = withThis[withThis.Count - 1].Env.ThisOverride!.Term;
        for (var i = withThis.Count - 2; i >= 0; i--)
        {
            iteExpr = $"(ite {withThis[i].ReachCond} {withThis[i].Env.ThisOverride!.Term} {iteExpr})";
        }

        return BindSsaValue("phi_this", new SmtTypedTerm(iteExpr, first.Type));
    }

    /// <summary>
    /// A field of the object a constructor builds passed as <c>ref</c> or <c>out</c> can be changed by the callee in
    /// any way, so nothing is known about the object afterwards (#116).
    /// </summary>
    private void HavocThisIfPassedByReference(ImmutableArray<IArgumentOperation> arguments, BlockEnv env)
    {
        if (BuildsThis && arguments.Any(WritesThis))
        {
            env.ThisOverride = FreshConstructedThis();
        }
    }

    /// <summary>
    /// What a loop's head assumes of a variable the loop assigns. A local the loop assigns may hold null whatever its
    /// declared type says (`x = y!`), so non-null is not assumed of it here. A non-nullable class or record local is
    /// non-null at the header when it is on entry and after each iteration: an implicit loop invariant, checked like one
    /// (#150). Its parts are not null where the head's type says so: the type takes them from the value on entry, and
    /// each pass is checked to keep them (CheckLoopCarriedParts, #342), so they are assumed like a parameter's (#347).
    /// In a constructor, nothing of the object being built may be held in a variable (RefuseEscapeOfObjectBeingBuilt),
    /// but no part of a loop variable is assumed there either, as before #347. A local declared in the body is
    /// assigned before it is read, so no rule is assumed of it.
    /// </summary>
    private void AssumeLoopHeadValue(SmtTypedTerm smtVar, bool carried, Location headerLoc)
    {
        var outerMayBeNull = _mayBeNullTerm;
        var withoutAnnotations = BuildsThis ? 1 : 0;
        var withoutRules = carried ? 0 : 1;
        _mayBeNullTerm = smtVar.Term;
        _withoutNonNullAnnotations += withoutAnnotations;
        _withoutTypeRules += withoutRules;
        try
        {
            EmitTypeAssumptions(smtVar, headerLoc);
            AssumeStringReadInFits(smtVar, "true", headerLoc);
        }
        finally
        {
            _mayBeNullTerm = outerMayBeNull;
            _withoutNonNullAnnotations -= withoutAnnotations;
            _withoutTypeRules -= withoutRules;
        }
    }

    /// <summary>True while lowering a constructor: the only member whose body stores the fields of <c>this</c>.</summary>
    private bool BuildsThis => _method.MethodKind == MethodKind.Constructor && !_method.IsStatic;

    /// <summary>
    /// In a constructor, <c>this</c> is an object that is not finished: a field it has not stored yet holds null whatever
    /// its type says, its rules need not hold, and a field it stores later changes what every copy of the reference sees,
    /// while the model's value of a copy keeps what was stored when it was made. Code given the object (a call's argument
    /// or receiver, a variable or tuple that holds it, a loop that carries it, a copy made by <c>with</c>) takes its
    /// type's rules on trust (#347), so the constructor's own code may only read and store its stored fields, and call
    /// another constructor on it (<c>: this(...)</c>, <c>: base(...)</c>). Anything else is refused. Outside the
    /// constructor's own code (<see cref="BlockEnv.BuildsThis"/>) nothing is.
    /// </summary>
    private void RefuseEscapeOfObjectBeingBuilt(IInstanceReferenceOperation inst, BlockEnv env)
    {
        if (!env.BuildsThis) return;
        var allowed = inst.Parent switch
        {
            IMemberReferenceOperation { Member: IFieldSymbol or IPropertySymbol { IsIndexer: false } } member when ReferenceEquals(member.Instance, inst) =>
                IsStoredMemberOf(env.ThisOverride ?? _entryThis, member.Member),
            IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } chained => ReferenceEquals(chained.Instance, inst),
            // The receiver of `: base(...)` or `: this(...)`, which the graph captures before arguments that branch.
            IFlowCaptureOperation => inst.IsImplicit && inst.Syntax is ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax,
            _ => false,
        };
        if (!allowed)
        {
            IOperation shown = inst;
            while (shown.Parent is { } around && around.Syntax.Span == inst.Syntax.Span)
            {
                shown = around;
            }

            throw new ContractLoweringException(
                $"The constructor of '{_method.ContainingType?.Name}' uses 'this' as a value in '{(shown.Parent ?? shown).Syntax}' while it builds the object: " +
                "a field it has not stored yet is null whatever its type says, and one it stores later changes what every copy of the reference sees, " +
                "while the code given the object relies on its type's rules. Fix: Read and store the object's fields directly here, and use the object once the constructor has returned.");
        }
    }

    /// <summary>Whether <paramref name="member"/> is a field <paramref name="self"/>'s type stores, whose read is the stored value.</summary>
    private bool IsStoredMemberOf(SmtTypedTerm? self, ISymbol member) =>
        self is not null && _types.TryGetComposite(self.Type, out var comp) && comp!.SlotOf(member) is not null;

    /// <summary>
    /// The object a constructor builds after a store the model does not follow: any value of its type's shape, with
    /// none of its rules assumed (#116).
    /// </summary>
    private SmtTypedTerm FreshConstructedThis()
    {
        var type = _method.ContainingType;
        var fresh = BindSsaValue("this_unknown", new SmtTypedTerm(_types.GetDefaultTerm(type), type), isFreshFreeSymbol: true);
        AssumeNotNull(fresh, _method.Locations.FirstOrDefault() ?? Location.None);
        _withoutTypeRules++;
        try
        {
            EmitTypeAssumptions(fresh, _method.Locations.FirstOrDefault() ?? Location.None);
        }
        finally
        {
            _withoutTypeRules--;
        }

        return fresh;
    }

    private void AssignTarget(IOperation target, SmtTypedTerm value, BlockEnv env, bool updateCaptureAlias = true)
    {
        switch (target)
        {
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } when BuildsThis:
                // `this = ...` in a struct constructor, or a field store below: the object being built changes (#116).
                env.ThisOverride = value;
                break;
            case IMemberReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } } thisMember
                when BuildsThis:
            {
                RefuseAccessorPrecondition(thisMember);
                var self = env.ThisOverride ?? _entryThis;
                // The slot of the member the compiler bound, never one named like it (#249): for a virtual property, the
                // slot of the setter that runs, which for `base.X = v` is the base type's, not the override's (#251 review).
                if (self is null || !_types.TryGetComposite(self.Type, out var selfComp) || selfComp!.Fields.Count == 0 ||
                    InitializerProjection.AssignedSlot(selfComp, self.Type, thisMember.Member, out _, BaseAccessType(thisMember.Instance)) is not { } selfSlot)
                {
                    // A member that is not a stored field runs accessor code the model does not follow, so nothing is
                    // known about the object afterwards.
                    env.ThisOverride = FreshConstructedThis();
                    break;
                }

                var selfFields = selfComp.Fields.Select(f => ReferenceEquals(f, selfSlot)
                    ? _translator.ConvertTo(value, f.Type).Term
                    : $"({f.AccessorName} {self.Term})");
                env.ThisOverride = BindSsaValue("upd_" + SmtTypeSystem.SymbolPart(thisMember.Member.Name),
                    new SmtTypedTerm($"({selfComp.ConstructorName} {string.Join(" ", selfFields)})", self.Type));
                break;
            }
            case ILocalReferenceOperation lr:
                env.Vars[lr.Local] = _translator.ConvertTo(value, lr.Local.Type);
                break;
            case IParameterReferenceOperation pr:
                env.Vars[pr.Parameter] = _translator.ConvertTo(value, pr.Parameter.Type);
                break;
            case IFlowCaptureReferenceOperation cr:
                env.Captures[cr.Id] = value;
                if (updateCaptureAlias && env.CaptureAliasChoices.TryGetValue(cr.Id, out var aliasChoices))
                {
                    WriteThroughAliasChoices(aliasChoices, value, env, cr);
                }
                else if (updateCaptureAlias && env.CaptureAliases.TryGetValue(cr.Id, out var aliasedSym))
                {
                    env.Vars[aliasedSym] = _translator.ConvertTo(value, GetSymbolType(aliasedSym));
                }
                break;
            case IMemberReferenceOperation mr when mr.Instance is not null:
                RefuseAccessorPrecondition(mr);
                var recv = GetReceiverTerm(mr.Instance, env);
                if (recv is not null && _types.TryGetComposite(recv.Type, out var comp) && comp!.Fields.Count > 0)
                {
                    // A property that is not a stored field runs accessor code the model does not follow, so dropping
                    // the assignment would leave the object as it was (#104 found this for an `init` with a body).
                    if (StructuralModel.NotStoredFieldAssignmentReason(mr.Member, comp, recv.Type) is { } notStored)
                    {
                        throw new ContractLoweringException(notStored);
                    }
                    // A stored property with a hand-written `set` or `init` body (`init => field = ...`) does not store the
                    // value as written (#131), so the assignment is not a plain store either.
                    ThrowIfHandWrittenAccessor(mr.Member, comp, recv.Type);

                    // The slot of the member the compiler bound, never every slot named like it (#249).
                    var assignedSlot = InitializerProjection.AssignedSlot(comp, recv.Type, mr.Member, out _);
                    var fieldTerms = new List<string>(comp.Fields.Count);
                    foreach (var f in comp.Fields)
                    {
                        if (ReferenceEquals(f, assignedSlot))
                        {
                            fieldTerms.Add(_translator.ConvertTo(value, f.Type).Term);
                        }
                        else
                        {
                            fieldTerms.Add($"({f.AccessorName} {recv.Term})");
                        }
                    }
                    var updated = BindSsaValue("upd_" + SmtTypeSystem.SymbolPart(mr.Member.Name),
                        new SmtTypedTerm($"({comp.ConstructorName} {string.Join(" ", fieldTerms)})", recv.Type));
                    AssignTarget(mr.Instance, updated, env, updateCaptureAlias: false);
                }
                break;
        }
    }

    private SmtTypedTerm? GetReceiverTerm(IOperation instance, BlockEnv env) => instance switch
    {
        ILocalReferenceOperation lr => env.Vars.TryGetValue(lr.Local, out var v) ? v : null,
        IParameterReferenceOperation pr =>
            env.Vars.TryGetValue(pr.Parameter, out var v) ? v :
            pr.Parameter.Name == CrossAssemblyContractCache.ThisPlaceholder && env.ThisOverride is not null ? env.ThisOverride :
            EntryParameter(pr.Parameter),
        IFlowCaptureReferenceOperation cr => env.Captures.TryGetValue(cr.Id, out var v) ? v : null,
        _ => null
    };

    /// <summary>The <c>Deconstruct</c> method (and those of nested parts) a deconstruction calls, as the compiler bound it.</summary>
    private DeconstructionInfo DeconstructionInfoOf(IDeconstructionAssignmentOperation da)
    {
        var model = da.SemanticModel ??
            (_compilation.ContainsSyntaxTree(da.Syntax.SyntaxTree) ? _compilation.GetSemanticModel(da.Syntax.SyntaxTree) : null);
        return (model, da.Syntax) switch
        {
            ({ } m, AssignmentExpressionSyntax assignment) => m.GetDeconstructionInfo(assignment),
            ({ } m, ForEachVariableStatementSyntax forEach) => m.GetDeconstructionInfo(forEach),
            _ => throw new ContractLoweringException($"Deconstruction '{da.Syntax}' is not supported.")
        };
    }

    /// <summary>Where a deconstruction is written, and how its parts are lowered.</summary>
    private readonly record struct DeconstructionSite(SyntaxNode Syntax, string Gamma, bool EmitObligations, int InlineDepth);

    /// <summary>
    /// <c>(a, b) = value</c>: each target gets the part the <c>Deconstruct</c> the compiler chose gives it (#131). Only two
    /// are modelled: a tuple's items, and a record's own (compiler-written) <c>Deconstruct</c>, which reads the member named
    /// like each primary-constructor parameter, in the parameter order (a derived record's fields are stored base first,
    /// so their order is not the parameters'). Any other <c>Deconstruct</c> (hand-written, an extension, a framework one
    /// such as <c>DateOnly.Deconstruct</c>) is code the model does not follow, so it is refused.
    /// </summary>
    private void AssignDeconstruction(IOperation target, SmtTypedTerm rhs, BlockEnv env, DeconstructionInfo info, IOperation? valueOp, DeconstructionSite site)
    {
        var syntax = site.Syntax;
        // `var (a, b) = ...` wraps the tuple of targets in a declaration expression.
        while (target is IDeclarationExpressionOperation { Expression: ITupleOperation inner })
            target = inner;
        if (target is not ITupleOperation tupleTarget)
        {
            throw new ContractLoweringException($"Deconstruction '{syntax}' is not supported.");
        }

        var parts = new SmtTypedTerm[tupleTarget.Elements.Length];
        var deconstructible = rhs.Type as INamedTypeSymbol;
        if (info.Method is not { } deconstruct)
        {
            FillTupleParts(parts, rhs, deconstructible, syntax);
        }
        else
        {
            FillRecordParts(parts, rhs, deconstructible, deconstruct, valueOp, site);
        }

        for (var i = 0; i < parts.Length; i++)
        {
            var elemTarget = tupleTarget.Elements[i];
            if (elemTarget is IDeclarationExpressionOperation de)
            {
                elemTarget = de.Expression;
            }
            if (elemTarget is ITupleOperation)
            {
                // `var ((a, b), c) = ...`: the part is deconstructed in turn.
                var nested = i < info.Nested.Length ? info.Nested[i] : default;
                AssignDeconstruction(elemTarget, parts[i], env, nested, null, site);
            }
            else
            {
                AssignDeconstructedPart(elemTarget, parts, i, env, info, valueOp, site);
            }
        }
    }

    /// <summary>The parts of a tuple: its items, in order.</summary>
    private void FillTupleParts(SmtTypedTerm[] parts, SmtTypedTerm rhs, INamedTypeSymbol? deconstructible, SyntaxNode syntax)
    {
        // A tuple: its items, in order.
        if (deconstructible is null || !_structure.Classify(deconstructible).Deconstruct.IsModelled ||
            !rhs.Type.IsTupleType || !_types.TryGetComposite(rhs.Type, out var tupleComp) || tupleComp!.Fields.Count != parts.Length)
        {
            throw new ContractLoweringException($"Deconstruction '{syntax}' of '{rhs.Type.ToDisplayString()}' is not supported.");
        }
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = new SmtTypedTerm($"({tupleComp.Fields[i].AccessorName} {rhs.Term})", tupleComp.Fields[i].Type);
        }
    }

    /// <summary>The parts of a record: what its compiler-written Deconstruct gives each out parameter.</summary>
    private void FillRecordParts(SmtTypedTerm[] parts, SmtTypedTerm rhs, INamedTypeSymbol? deconstructible, IMethodSymbol deconstruct, IOperation? valueOp, DeconstructionSite site)
    {
        var syntax = site.Syntax;
        var gamma = site.Gamma;
        var emitObligations = site.EmitObligations;
        // The call site's part: the Deconstruct the compiler chose must be the compiler-written one of a record, with
        // one out parameter per target. The type's part is the verdict.
        if (deconstructible is null ||
            !_structure.IsCompilerDeconstruct(deconstruct) ||
            deconstruct.Parameters.Length != parts.Length || !deconstruct.Parameters.All(p => p.RefKind == RefKind.Out))
        {
            throw new ContractLoweringException($"Deconstruction '{syntax}' {StructuralModel.NotModelledDeconstruct(deconstruct.ContainingType)}");
        }
        if (_structure.Classify(deconstructible).Deconstruct.Reason is { } verdictReason)
        {
            throw new ContractLoweringException($"Deconstruction '{syntax}' {verdictReason}");
        }

        // The compiler's Deconstruct reads `this`: a null record throws NullReferenceException.
        var recordComp = _types.TryGetComposite(rhs.Type, out var rc) ? rc! : throw new ContractLoweringException(
            $"Deconstruction '{syntax}' {StructuralModel.NotModelledDeconstruct(deconstruct.ContainingType)}");
        CheckReceiverNotNull(rhs, valueOp, syntax, "Deconstruction", gamma, emitObligations);
        for (var i = 0; i < parts.Length; i++)
        {
            // Each out parameter is the positional member the compiler's Deconstruct reads, found by symbol (#249),
            // never the field at the same position or a slot named like it.
            var field = StructuralModel.DeconstructedSlot(_compilation, recordComp, deconstruct, deconstruct.Parameters[i], rhs.Type, out var why) ??
                throw new ContractLoweringException($"Deconstruction '{syntax}' {why}");
            parts[i] = new SmtTypedTerm($"({field.AccessorName} {rhs.Term})", field.Type);
        }
    }

    /// <summary>Stores one part in its target, after the implicit conversion to the target's type.</summary>
    private void AssignDeconstructedPart(IOperation elemTarget, SmtTypedTerm[] parts, int i, BlockEnv env, DeconstructionInfo info, IOperation? valueOp, DeconstructionSite site)
    {
        var syntax = site.Syntax;
        var gamma = site.Gamma;
        var emitObligations = site.EmitObligations;
        var inlineDepth = site.InlineDepth;
        // The part is converted to the type of its target, which may run a user-defined conversion (#349). A
        // deconstruction converts implicitly only, and no implicit conversion has a checked form.
        if (i < info.Nested.Length && info.Nested[i].Conversion is { IsIdentity: false } partConversion && elemTarget.Type is { } partType)
        {
            parts[i] = ConvertPart(parts[i], partType, partConversion, new ElementConversionSite(syntax, IsChecked: false), gamma, emitObligations, inlineDepth);
        }
        CheckDeconstructedStore(elemTarget, parts[i], (valueOp as ITupleOperation)?.Elements.ElementAtOrDefault(i), gamma, emitObligations);
        AssignTarget(elemTarget, parts[i], env);
    }

    /// <summary>
    /// Names a term that the caller is about to use more than once, unless it is already small. The name is a
    /// <c>define-fun</c>, a macro Z3 expands when it reads the script, so the solver sees exactly the term it would have
    /// seen without the name: there is no new constant or equality to reason about (an equality per join made the kernel's
    /// string proofs time out). Inside a quantifier body no name can be made, and the term itself is returned.
    /// </summary>
    private SmtTypedTerm ShareTerm(string prefix, SmtTypedTerm value)
    {
        if (value.Term.Length <= 48 || _inQuantifierDepth > 0)
            return value;

        var sort = _types.GetSort(value.Type);
        var name = $"ssa_{++_ssaCounter}_{SmtTypeSystem.SymbolPart(prefix)}";
        _defines.Add($"(define-fun {name} () {sort} {value.Term})");
        PropagateBitVecOrigin(value.Term, name);
        if (sort == "Real")
            PropagateDecimalShape(value.Term, name);
        else if (SmtFloat.IsFloatSort(sort))
            PropagateExactFloatOfInteger(value.Term, name);
        else
            PropagateDecimalFieldShapes(value.Term, value.Type, name);
        if (_knownNonNullTerms.Contains(value.Term)) _knownNonNullTerms.Add(name);
        if (_trustedContainers.Contains(value.Term)) _trustedContainers.Add(name);
        if (_knownConcreteSequences.TryGetValue(value.Term, out var items)) _knownConcreteSequences[name] = items;
        return new SmtTypedTerm(name, value.Type);
    }

    private SmtTypedTerm BindSsaValue(string prefix, SmtTypedTerm value, bool isFreshFreeSymbol = false)
    {
        if (_inQuantifierDepth > 0)
        {
            if (isFreshFreeSymbol)
            {
                throw new ContractLoweringException($"Unsupported non-pure expression '{prefix}' inside a quantified LINQ predicate.");
            }
            return value;
        }

        var sort = _types.GetSort(value.Type);
        var name = $"ssa_{++_ssaCounter}_{SmtTypeSystem.SymbolPart(prefix)}";
        _decls.Add($"(declare-const {name} {sort})");
        if (!isFreshFreeSymbol)
        {
            AddAssertion($"(= {name} {value.Term})", "SsaBinding", name, Location.None);
            PropagateBitVecOrigin(value.Term, name);
            if (sort == "Real")
                PropagateDecimalShape(value.Term, name);
            else if (SmtFloat.IsFloatSort(sort))
                PropagateExactFloatOfInteger(value.Term, name);
            else
                PropagateDecimalFieldShapes(value.Term, value.Type, name);
            if (_knownNonNullTerms.Contains(value.Term) || IsBuiltCollection(value)) _knownNonNullTerms.Add(name);
            // A name for a collection whose elements keep their rules names the same collection.
            if (_trustedContainers.Contains(value.Term)) _trustedContainers.Add(name);
        }
        return new SmtTypedTerm(name, value.Type);
    }

    /// <summary>
    /// A fresh identity for an <c>ImmutableList</c>, <c>ImmutableDictionary</c> or <c>ImmutableHashSet</c> an operation
    /// builds (#131). <c>==</c> and a record's <c>Equals</c> compare these collections by reference, and the identity is
    /// part of the value, so two collections built apart are not known to be equal even with the same items. It is
    /// unconstrained, not new: .NET returns the receiver itself from some operations that change nothing.
    /// </summary>
    private string NewCollectionIdentity()
    {
        if (_inQuantifierDepth > 0)
        {
            throw new ContractLoweringException("Building an immutable list, dictionary or set inside a quantified LINQ predicate is not supported.");
        }

        var name = $"ssa_{++_ssaCounter}_cid";
        _decls.Add($"(declare-const {name} Int)");
        return name;
    }

    private string GetOrDeclareNullRefTerm(ITypeSymbol type)
    {
        // A modelled reference type has a null case of its own, distinct from every object (#150).
        if (_types.TryGetNullTerm(type, out var nullTerm))
        {
            return nullTerm;
        }

        // Other reference types (arrays, type parameters) have an unbounded Int sort, so a constant cannot be forced
        // onto a value that something else needs.
        var sort = _types.GetSort(type);
        var name = $"null_ref_{SmtTypeSystem.SymbolPart(sort)}";
        if (_declaredNullRefs.Add(name))
        {
            _decls.Add($"(declare-const {name} {sort})");
            DeclareCollectionNull(type, name);
        }
        return name;
    }

    private void EmitSafetyObligation(string kind, string description, Location location, string gamma, string goalTerm, string? reason = null)
    {
        description = NativeWidthNote(description);
        if (IsRepeatedNonNullGoal(kind, gamma, goalTerm))
        {
            return;
        }

        if (_inQuantifierDepth > 0 && _quantifierObligations is not null)
        {
            _quantifierObligations.Add(gamma == "true" ? goalTerm : $"(=> {gamma} {goalTerm})");
            return;
        }

        AddObligation(kind, description, location, gamma, goalTerm, reason);
    }

    internal static bool IsConversionChecked(IConversionOperation conv, Compilation compilation)
    {
        if (conv.IsChecked) return true;
        for (var node = conv.Syntax; node is not null; node = node.Parent)
        {
            if (node is CheckedExpressionSyntax ce)
            {
                return ce.IsKind(SyntaxKind.CheckedExpression);
            }
            if (node is CheckedStatementSyntax cs)
            {
                return cs.IsKind(SyntaxKind.CheckedStatement);
            }
            if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax)
            {
                break;
            }
        }
        return compilation.Options.CheckOverflow;
    }

    private bool TryLowerIntegralOrEnumConversion(
        SmtTypedTerm inner,
        ITypeSymbol target,
        bool isChecked,
        string gamma,
        Location loc,
        out SmtTypedTerm converted)
    {
        converted = default!;
        // A real to an enum converts to the enum's underlying type, with the same checks (#149).
        if (TryLowerRealToIntegral(inner, target, isChecked, gamma, loc, out converted))
        {
            return true;
        }

        // Never treat Real (decimal/double/float) as an integral-width destination (preserves enum-to-decimal!).
        if (!TryGetIntegralBounds(inner.Type, out var srcMin, out var srcMax, out _, out _) ||
            !TryGetIntegralBounds(target, out var dstMin, out var dstMax, out var dstBits, out var dstSigned))
        {
            return false;
        }

        var involvesEnum = inner.Type.TypeKind == TypeKind.Enum || target.TypeKind == TypeKind.Enum;
        var canOverflow = srcMin < dstMin || srcMax > dstMax;
        if (!involvesEnum && !isChecked && !canOverflow)
        {
            return false;
        }

        if (!isChecked && canOverflow && !involvesEnum && TryNarrowBitVector(inner, target, dstBits, dstSigned, out converted))
        {
            return true;
        }

        var srcInt = _translator.IntTermForIndex(inner);

        if (isChecked && canOverflow)
        {
            var rangeGoal = $"(and (>= {srcInt} {CalendarArithmetic.FormatBigInt(dstMin)}) (<= {srcInt} {CalendarArithmetic.FormatBigInt(dstMax)}))";
            EmitSafetyObligation("Overflow", $"Checked cast to '{target.Name}' must stay within target range", loc, gamma, rangeGoal);
        }

        string resultInt;
        if ((!isChecked || _types.UseBitVec) && canOverflow)
        {
            // Exact two's-complement wrap modulo 2^dstBits
            // A value already in range is left alone, so proofs that never wrap stay cheap.
            resultInt = WrapIntegerTerm(srcInt, dstMin, dstMax, dstBits);
        }
        else
        {
            resultInt = srcInt;
        }

        var dstSort = _types.GetSort(target);
        var finalTerm = dstSort switch
        {
            "(_ BitVec 32)" => ToBitVec(resultInt, 32, dstMin, dstMax),
            "(_ BitVec 64)" => ToBitVec(resultInt, 64, dstMin, dstMax),
            _ => resultInt
        };
        converted = new SmtTypedTerm(finalTerm, target);
        return true;
    }

    /// <summary>Whether <paramref name="type"/> is a closed enum of the cage entry contract (<see cref="CageEntryContract.ClosedEnumValues"/>), and its declared values.</summary>
    private bool IsClosedEnum(ITypeSymbol type, out INamedTypeSymbol? enumType, out IReadOnlyList<BigInteger> distinctValues)
    {
        enumType = null;
        distinctValues = Array.Empty<BigInteger>();
        if (CageEntryContract.ClosedEnumValues(type, _closedEnums) is not { } values)
        {
            return false;
        }

        enumType = (INamedTypeSymbol)type;
        distinctValues = values;
        return true;
    }

    private static string BuildClosedEnumFormula(string term, IReadOnlyList<BigInteger> values)
    {
        if (values.Count == 1)
        {
            return $"(= {term} {CalendarArithmetic.FormatBigInt(values[0])})";
        }
        return "(or " + string.Join(" ", values.Select(v => $"(= {term} {CalendarArithmetic.FormatBigInt(v)})")) + ")";
    }

    /// <summary>
    /// The bounds of an integer type (an enum by its underlying type). For <c>nint</c> and <c>nuint</c> they are those of
    /// the width of the operation being lowered (#194, <see cref="AtEachNativeWidth"/>).
    /// </summary>
    private bool TryGetIntegralBounds(
        ITypeSymbol type,
        out BigInteger min,
        out BigInteger max,
        out int bitWidth,
        out bool isSigned)
    {
        var effective = type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } u } ? u : type;
        if (IsNativeInteger(effective))
        {
            return TryGetNativeBounds(effective, out min, out max, out bitWidth, out isSigned);
        }

        return TryGetFixedIntegralBounds(effective, out min, out max, out bitWidth, out isSigned);
    }

    /// <summary>The bounds of an integer type whose width does not depend on the process (not <c>nint</c> or <c>nuint</c>).</summary>
    private static bool TryGetFixedIntegralBounds(
        ITypeSymbol type,
        out BigInteger min,
        out BigInteger max,
        out int bitWidth,
        out bool isSigned)
    {
        var effective = type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } u } ? u : type;
        if (WideIntegers.Is(effective, out var wideSigned))
        {
            (min, max) = WideIntegers.Bounds(wideSigned);
            bitWidth = 128;
            isSigned = wideSigned;
            return true;
        }

        switch (effective.SpecialType)
        {
            case SpecialType.System_SByte:
                min = sbyte.MinValue; max = sbyte.MaxValue; bitWidth = 8; isSigned = true; return true;
            case SpecialType.System_Byte:
                min = byte.MinValue; max = byte.MaxValue; bitWidth = 8; isSigned = false; return true;
            case SpecialType.System_Int16:
                min = short.MinValue; max = short.MaxValue; bitWidth = 16; isSigned = true; return true;
            case SpecialType.System_UInt16:
                min = ushort.MinValue; max = ushort.MaxValue; bitWidth = 16; isSigned = false; return true;
            case SpecialType.System_Char:
                min = char.MinValue; max = char.MaxValue; bitWidth = 16; isSigned = false; return true;
            case SpecialType.System_Int32:
                min = int.MinValue; max = int.MaxValue; bitWidth = 32; isSigned = true; return true;
            case SpecialType.System_UInt32:
                min = uint.MinValue; max = uint.MaxValue; bitWidth = 32; isSigned = false; return true;
            case SpecialType.System_Int64:
                min = long.MinValue; max = long.MaxValue; bitWidth = 64; isSigned = true; return true;
            case SpecialType.System_UInt64:
                min = ulong.MinValue; max = ulong.MaxValue; bitWidth = 64; isSigned = false; return true;
            default:
                min = 0; max = 0; bitWidth = 0; isSigned = false; return false;
        }
    }

    internal static BigInteger ConvertToBigInteger(object value) => value switch
    {
        sbyte v => new BigInteger(v),
        byte v => new BigInteger(v),
        short v => new BigInteger(v),
        ushort v => new BigInteger(v),
        char v => new BigInteger(v),
        int v => new BigInteger(v),
        uint v => new BigInteger(v),
        long v => new BigInteger(v),
        ulong v => new BigInteger(v),
        IntPtr v => new BigInteger((long)v),
        UIntPtr v => new BigInteger((ulong)v),
        _ => new BigInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture))
    };

    private bool TryLowerRegexIsMatch(
        IInvocationOperation inv,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (!string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(method.ContainingType?.OriginalDefinition), "System.Text.RegularExpressions.Regex", StringComparison.Ordinal) ||
            !string.Equals(method.Name, "IsMatch", StringComparison.Ordinal))
        {
            return false;
        }

        var loc = inv.Syntax.GetLocation();
        string pattern;
        int options = RegexModel.OptNone;
        IOperation inputOp;

        if (method.IsStatic)
        {
            if (inv.Arguments.Length is < 2 or > 3)
            {
                throw new ContractLoweringException($"Unsupported Regex.IsMatch overload '{inv.Syntax}'.");
            }
            inputOp = GetOrderedArgOp(inv, 0);
            var patStr = ExtractConstantStringArg(GetOrderedArgOp(inv, 1));
            if (patStr is null)
            {
                throw new ContractLoweringException($"Regex.IsMatch pattern must be a compile-time constant string in '{inv.Syntax}'.");
            }
            pattern = patStr;
            if (inv.Arguments.Length == 3)
            {
                if (!TryGetConstantInt(GetOrderedArgOp(inv, 2), out options))
                {
                    throw new ContractLoweringException($"Regex.IsMatch options must be a compile-time constant in '{inv.Syntax}'.");
                }
            }
        }
        else
        {
            if (inv.Instance is null || inv.Arguments.Length != 1)
            {
                throw new ContractLoweringException($"Unsupported Regex.IsMatch overload '{inv.Syntax}'.");
            }
            inputOp = GetOrderedArgOp(inv, 0);
            if (!TryExtractRegexSpecFromInstance(inv.Instance, out pattern, out options, out var instErr))
            {
                throw new ContractLoweringException(instErr ?? $"Unsupported Regex receiver in '{inv.Syntax}'.");
            }
        }

        if (!RegexModel.TryTranslate(pattern, options, out var smtRe, out var reErr))
        {
            throw new ContractLoweringException(reErr!);
        }

        var inputTerm = _translator.UnwrapRefinedIfApplicable(LowerExpression(inputOp, gamma, env, emitObligations, inlineDepth));
        // Always emit path-guarded non-null check in all modes (implementation, spec, query, helper).
        EmitStringNonNullObligation(inputTerm, $"Input must be non-null for Regex.IsMatch in '{inv.Syntax}'", loc, gamma);

        // Anchored literal alternatives (^a|b$) are decided directly as prefix/suffix/equality tests, which Z3 handles far better than str.in_re.
        var textTerm = $"(str-text {inputTerm.Term})";
        var matchTerm = RegexModel.TryTranslateAnchoredLiterals(pattern, options, textTerm, out var directTerm)
            ? directTerm
            : $"(str.in_re {textTerm} {smtRe})";
        result = new SmtTypedTerm(
            matchTerm,
            _compilation.GetSpecialType(SpecialType.System_Boolean));
        return true;
    }

    /// <summary>A [GeneratedRegex] with a finite match timeout can throw RegexMatchTimeoutException, which the model does not represent.</summary>
    private static bool CheckGeneratedRegexTimeout(ISymbol member, out string? error)
    {
        error = null;
        if (VerifiableSymbolHelpers.HasFiniteGeneratedRegexTimeout(member, out var ms))
        {
            error = $"[GeneratedRegex] '{member.Name}' has a match timeout of {ms} ms, so IsMatch can throw RegexMatchTimeoutException, which is not modeled; remove the timeout (or pass Timeout.Infinite).";
            return false;
        }

        return true;
    }

    private bool TryExtractRegexSpecFromInstance(IOperation instance, out string pattern, out int options, out string? error)
    {
        pattern = string.Empty;
        options = RegexModel.OptNone;
        error = null;

        if (RegexSourceReason(instance, out var cur) is { } sourceReason)
        {
            error = sourceReason;
            return false;
        }

        if (cur is IInvocationOperation factoryInv &&
            VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(factoryInv.TargetMethod, out pattern, out options))
        {
            return CheckGeneratedRegexTimeout(factoryInv.TargetMethod, out error);
        }

        if (cur is IPropertyReferenceOperation propRef &&
            VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(propRef.Property, out pattern, out options))
        {
            return CheckGeneratedRegexTimeout(propRef.Property, out error);
        }

        if (cur is IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true } field })
        {
            // A static constructor (or another static initializer) can replace the Regex the field was initialized with.
            if (StaticFieldMayBeReassigned(field))
            {
                error = $"Static Regex field '{field.Name}' is assigned (or passed by reference) in a static constructor or initializer, so its initializer's pattern is not necessarily the one used.";
                return false;
            }

            foreach (var synRef in field.DeclaringSyntaxReferences)
            {
                var syn = synRef.GetSyntax();
                if (!_compilation.SyntaxTrees.Contains(syn.SyntaxTree)) continue;
                var model = _compilation.GetSemanticModel(syn.SyntaxTree);
                if (syn is VariableDeclaratorSyntax { Initializer.Value: { } initExpr } &&
                    model.GetOperation(initExpr) is IObjectCreationOperation obj &&
                    string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(obj.Type?.OriginalDefinition), "System.Text.RegularExpressions.Regex", StringComparison.Ordinal) &&
                    obj.Arguments.Length is 1 or 2)
                {
                    var pat = ExtractConstantStringArg(ArgumentFor(obj.Arguments, 0).Value);
                    if (pat is null)
                    {
                        error = $"Static Regex field '{field.Name}' pattern must be a compile-time constant string.";
                        return false;
                    }
                    pattern = pat;
                    if (obj.Arguments.Length == 2 && !TryGetConstantInt(ArgumentFor(obj.Arguments, 1).Value, out options))
                    {
                        error = $"Static Regex field '{field.Name}' options must be a compile-time constant.";
                        return false;
                    }
                    return true;
                }
            }
        }

        error = "Instance Regex.IsMatch requires a [GeneratedRegex] method/property or a static readonly Regex field initialized with a constant pattern.";
        return false;
    }

    /// <summary>
    /// Why the Regex that <paramref name="instance"/> reads cannot be taken from its declaration, or null when it can, with
    /// the <paramref name="source"/> it reads. A conversion the language makes keeps the object; a user-defined one runs
    /// code that may return another, so it is not stepped over. The receiver is not lowered, so what reading it runs is
    /// required here: a static member runs the static initialization of its type first, which must be checked like any
    /// other read of it (#350); an instance member is read only through <see langword="this"/>, which is never null.
    /// </summary>
    private string? RegexSourceReason(IOperation instance, out IOperation source)
    {
        source = instance;
        while (source is IConversionOperation { Conversion.IsUserDefined: false } conversion)
        {
            source = conversion.Operand;
        }

        var (member, receiver) = source switch
        {
            IInvocationOperation invocation => ((ISymbol?)invocation.TargetMethod, invocation.Instance),
            IMemberReferenceOperation reference => (reference.Member, reference.Instance),
            _ => (null, null),
        };
        if (member is { IsStatic: true })
        {
            RequireCheckedStaticInitialization(member.ContainingType);
            return null;
        }

        return receiver is null or IInstanceReferenceOperation
            ? null
            : $"The Regex of '{source.Syntax}' is read through '{receiver.Syntax}', which is not checked here; make the member static or read it on 'this'.";
    }

    /// <summary>
    /// True when anything other than the field's own initializer might store a different value into the static
    /// readonly <paramref name="field"/>: any use of it in a static constructor of its type, or a write (assignment,
    /// <c>ref</c>/<c>out</c> argument, address-taking) in another static initializer. A field declared in metadata,
    /// whose code is not visible, counts as reassignable.
    /// </summary>
    private bool StaticFieldMayBeReassigned(IFieldSymbol field)
    {
        var type = field.ContainingType;
        if (type is null || !field.DeclaringSyntaxReferences.Any())
        {
            return true;
        }

        foreach (var syntaxRef in type.DeclaringSyntaxReferences)
        {
            var typeSyntax = syntaxRef.GetSyntax();
            if (!_compilation.SyntaxTrees.Contains(typeSyntax.SyntaxTree))
            {
                return true;
            }

            if (typeSyntax is not TypeDeclarationSyntax typeDecl)
            {
                return true;
            }

            var model = _compilation.GetSemanticModel(typeSyntax.SyntaxTree);
            foreach (var member in typeDecl.Members)
            {
                if (MemberMayReassign(member, model, field))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>True when a static constructor uses the field, or a static initializer does more than read it.</summary>
    private static bool MemberMayReassign(MemberDeclarationSyntax member, SemanticModel model, IFieldSymbol field)
    {
        // Methods cannot assign a readonly field; only the static constructor and initializers can.
        var isStaticCtor = member is ConstructorDeclarationSyntax ctor && ctor.Modifiers.Any(SyntaxKind.StaticKeyword);
        if (!isStaticCtor && member is not (FieldDeclarationSyntax or PropertyDeclarationSyntax))
        {
            return false;
        }

        foreach (var node in member.DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (node is not (IdentifierNameSyntax or MemberAccessExpressionSyntax) ||
                !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(node).Symbol, field))
            {
                continue;
            }

            // The name inside "Type.Field" binds to the same symbol; only the outermost expression counts.
            if (node.Parent is MemberAccessExpressionSyntax parentAccess && parentAccess.Name == node)
            {
                continue;
            }

            if (isStaticCtor || model.GetOperation(node) is not { } op || !IsPlainRead(op))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsPlainRead(IOperation op) => op.Parent switch
    {
        IInvocationOperation inv => ReferenceEquals(inv.Instance, op) || inv.Arguments.Any(a => ReferenceEquals(a.Value, op) && a.Parameter?.RefKind == RefKind.None),
        IPropertyReferenceOperation prop => ReferenceEquals(prop.Instance, op),
        IFieldReferenceOperation fld => ReferenceEquals(fld.Instance, op),
        IArgumentOperation arg => arg.Parameter?.RefKind == RefKind.None,
        _ => false
    };

    private static bool TryExtractImmutableCreateElements(IInvocationOperation inv, out List<IOperation> elements)
    {
        elements = new List<IOperation>();
        if (inv.Arguments.Length == 1 && inv.Arguments[0].Parameter?.IsParams == true)
        {
            return TryExtractBoundedJoinElements(inv.Arguments[0].Value, out elements, out _);
        }

        // Fixed-arity overloads: ImmutableArray.Create(a), Create(a, b), Create(a, b, c), Create(a, b, c, d). Each
        // parameter is an item; Create(array, start, length) and the like are other overloads (#152).
        var itemType = inv.TargetMethod.TypeArguments.Length == 1 ? inv.TargetMethod.TypeArguments[0] : null;
        if (itemType is null || inv.TargetMethod.Parameters.Any(p => p.IsParams || !SymbolEqualityComparer.Default.Equals(p.Type, itemType)))
        {
            return false;
        }
        foreach (var arg in ArgumentsByParameter(inv.Arguments))
        {
            elements.Add(arg.Value);
        }
        return true;
    }

    /// <summary>The clause ID on a <c>[TypeAlias]</c>, <c>[Refined]</c> or <c>[Invariant]</c> attribute of <paramref name="symbol"/>, if any.</summary>
    private static string? TypeRuleClause(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (ClauseCatalog.FromAttribute(attr, symbol) is { Clause: { } clause }) return clause;
        }

        return null;
    }

    private void AddAssertion(string smtFormula, string kind, string label, Location loc, string? reason = null, string? clause = null)
    {
        FlushRoundingLinks();
        if (kind is "Requires" or "TypeAlias" or "TypeInvariant") _userRuleCount++;

        if (_assertionBinders.Count > 0)
        {
            smtFormula = $"(forall ({string.Join(" ", _assertionBinders.Select(b => $"({b} {(_binderSorts.TryGetValue(b, out var bs) ? bs : "Int")})"))}) (! {smtFormula} :pattern ({_assertionPatterns[_assertionPatterns.Count - 1]})))";
        }

        _assertionKinds.Add(kind);
        if (_entryAssumptionDepth > 0)
        {
            RecordEntryAssumption(kind, loc);
        }

        if (!_trackProofPremises)
        {
            _assertions.Add($"(assert {smtFormula})");
            return;
        }

        var id = $"p_{++_premiseCounter}_{kind}";
        var (filePath, line) = ExtractFileAndLine(loc);
        _premises.Add(new NamedPremise(id, kind, label, reason, filePath, line, smtFormula, clause));
        _assertions.Add($"(assert (! {smtFormula} :named {id}))");
    }

    /// <summary>
    /// Records the kind of an entry assumption. One the cage entry contract does not list is refused (<c>VER101</c>): the
    /// prover may assume of a value that comes in only what <c>VER008</c> enforces for callers that are not proved (#333).
    /// </summary>
    private void RecordEntryAssumption(string kind, Location loc)
    {
        _entryAssumptionKinds.Add(kind);
        if (!CageEntryContract.AssumptionKinds.ContainsKey(kind))
        {
            _errors.Add((kind, loc,
                $"The prover would assume a fact of kind '{kind}' of a value that comes into '{_method.Name}', and the cage entry contract (CageEntryContract.AssumptionKinds) does not list it, so VER008 would not enforce it for callers that are not proved. This is a bug in Verifiable.NET; please report it."));
        }
    }

    private static (string? FilePath, int Line) ExtractFileAndLine(Location loc)
    {
        if (loc == Location.None || !loc.IsInSource)
        {
            return (null, 0);
        }

        var span = loc.GetMappedLineSpan();
        var rawPath = span.Path ?? loc.SourceTree?.FilePath;
        var file = string.IsNullOrEmpty(rawPath) ? null : rawPath;
        return (file, span.StartLinePosition.Line + 1);
    }

    private static IReadOnlyList<string> FlattenConjuncts(string term)
    {
        var list = new List<string>();
        Collect(term);
        return list;

        void Collect(string t)
        {
            var s = t.Trim();
            if (string.IsNullOrEmpty(s) || s == "true") return;
            if (!s.StartsWith("(and ", StringComparison.Ordinal) || !s.EndsWith(")", StringComparison.Ordinal))
            {
                list.Add(s);
                return;
            }

            var children = SplitTopLevelTerms(s);

            foreach (var c in children) Collect(c);
        }
    }

    /// <summary>The arguments of an "(and ...)" term: each is one balanced term or one atom.</summary>
    private static List<string> SplitTopLevelTerms(string s)
    {
        var i = 5;
        var limit = s.Length - 1;
        var children = new List<string>();
        while (i < limit)
        {
            while (i < limit && char.IsWhiteSpace(s[i])) i++;
            if (i >= limit) break;
            if (s[i] == '(')
            {
                var start = i;
                i = SkipBalancedTerm(s, i, limit);
                children.Add(s.Substring(start, i - start));
            }
            else
            {
                var start = i;
                while (i < limit && !char.IsWhiteSpace(s[i])) i++;
                children.Add(s.Substring(start, i - start));
            }
        }
        return children;
    }

    /// <summary>The index just after the balanced term that starts at i; a parenthesis inside a string literal does not count.</summary>
    private static int SkipBalancedTerm(string s, int i, int limit)
    {
        var depth = 0;
        var inStr = false;
        while (i < limit)
        {
            var ch = s[i];
            if (inStr)
            {
                i = StepInsideString(s, i, limit, ref inStr);
                continue;
            }

            if (ch == '"') inStr = true;
            else if (ch == '(') depth++;
            else if (ch == ')')
            {
                depth--;
                if (depth == 0) { i++; break; }
            }
            i++;
        }
        return i;
    }

    /// <summary>One step inside a string literal: a doubled quote is one escaped character, a single quote ends the literal.</summary>
    private static int StepInsideString(string s, int i, int limit, ref bool inStr)
    {
        if (s[i] == '"')
        {
            if (i + 1 < limit && s[i + 1] == '"') return i + 2;
            inStr = false;
        }
        return i + 1;
    }

    private void AddObligation(
        string kind,
        string description,
        Location location,
        string gamma,
        string goalTerm,
        string? reason = null,
        Location? contractLocation = null,
        string? contractLocationLabel = null,
        string? resultSmtTerm = null,
        IReadOnlyList<GoalClauseInfo>? goalClauses = null)
    {
        // A body inlined from another assembly's stub is not part of this compilation; report at the method being verified.
        if (location.IsInSource && !_compilation.ContainsSyntaxTree(location.SourceTree!))
            location = _method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;

        var preamble = string.Join("\n", _types.Declarations.Concat(_decls).Concat(_defines).Concat(_assertions));
        goalTerm = WithSumFrameLemmas(goalTerm, gamma, preamble);
        _obligations.Add(new ProofObligation(
            kind,
            description,
            location,
            gamma,
            goalTerm,
            preamble,
            _trackedParams.ToList(),
            reason,
            contractLocation,
            contractLocationLabel,
            resultSmtTerm,
            goalClauses));
    }

    private IReadOnlyList<GoalClauseInfo>? ExtractGoalClauses(IOperation expr, string gamma, BlockEnv env)
    {
        var conjuncts = new List<IOperation>();
        CollectBooleanConjuncts(expr, conjuncts, maxClauses: 8);
        if (conjuncts.Count == 0)
        {
            return null;
        }

        var result = new List<GoalClauseInfo>(conjuncts.Count);
        foreach (var conj in conjuncts)
        {
            try
            {
                var clauseTerm = LowerExpression(conj, gamma, env, emitObligations: false);
                var clauseText = NormalizeWhitespace(conj.Syntax.ToString());
                string? opStr = null;
                string? leftText = null;
                string? leftTerm = null;
                string? rightText = null;
                string? rightTerm = null;

                var unwrapped = UnwrapParens(conj);
                if (unwrapped is IBinaryOperation bin && TryGetComparisonOperator(bin.OperatorKind, out var op))
                {
                    opStr = op;
                    leftText = NormalizeWhitespace(bin.LeftOperand.Syntax.ToString());
                    rightText = NormalizeWhitespace(bin.RightOperand.Syntax.ToString());
                    try
                    {
                        var l = LowerExpression(bin.LeftOperand, gamma, env, emitObligations: false);
                        var r = LowerExpression(bin.RightOperand, gamma, env, emitObligations: false);
                        leftTerm = l.Term;
                        rightTerm = r.Term;
                    }
                    catch
                    {
                        // Side-value evaluation is best-effort; keep the clause term itself.
                    }
                }

                result.Add(new GoalClauseInfo(clauseText, clauseTerm.Term, opStr, leftText, leftTerm, rightText, rightTerm));
            }
            catch
            {
                // Best-effort clause extraction; never fail lowering because of diagnostic enrichment.
            }
        }

        return result.Count > 0 ? result : null;
    }

    private static void CollectBooleanConjuncts(IOperation op, List<IOperation> output, int maxClauses)
    {
        if (output.Count >= maxClauses) return;
        op = UnwrapParens(op);

        if (op is IBinaryOperation bin &&
            bin.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.And &&
            bin.Type?.SpecialType == SpecialType.System_Boolean)
        {
            CollectBooleanConjuncts(bin.LeftOperand, output, maxClauses);
            CollectBooleanConjuncts(bin.RightOperand, output, maxClauses);
            return;
        }

        output.Add(op);
    }

    private static IOperation UnwrapParens(IOperation op)
    {
        while (op is IParenthesizedOperation paren)
        {
            op = paren.Operand;
        }
        return op;
    }

    private static bool TryGetComparisonOperator(BinaryOperatorKind kind, out string op)
    {
        op = kind switch
        {
            BinaryOperatorKind.Equals => "==",
            BinaryOperatorKind.NotEquals => "!=",
            BinaryOperatorKind.LessThan => "<",
            BinaryOperatorKind.LessThanOrEqual => "<=",
            BinaryOperatorKind.GreaterThan => ">",
            BinaryOperatorKind.GreaterThanOrEqual => ">=",
            _ => string.Empty
        };
        return op.Length > 0;
    }

    private static string NormalizeWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        var prevSpace = false;
        foreach (var ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string? ExtractConstantStringArg(IOperation argOp)
    {
        var cur = argOp;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
        }
        return cur.ConstantValue.HasValue ? cur.ConstantValue.Value as string : null;
    }

    private static string CombineAnd(string a, string b)
    {
        if (a == "true") return b;
        if (b == "true") return a;
        return $"(and {a} {b})";
    }

    /// <summary>
    /// Whether <c>int</c>/<c>long</c> arithmetic in <paramref name="method"/> must be proved never to overflow. The
    /// nearest <c>[CheckedArithmetic]</c> or <c>[UncheckedArithmetic]</c> (method, enclosing types, assembly) decides;
    /// with neither, overflow must not happen, so that code that wraps around is never "proved" by accident.
    /// </summary>
    internal static bool RequiresNoOverflow(ISymbol method)
    {
        // A local function or lambda is in the scope of the member that contains it, so the walk goes through it.
        for (ISymbol? cur = method; cur is not null and not INamespaceSymbol; cur = cur.ContainingSymbol)
        {
            if (VerifiableSymbolHelpers.HasAttribute(cur, VerifiableSymbolHelpers.CheckedArithmeticAttr)) return true;
            if (VerifiableSymbolHelpers.HasAttribute(cur, VerifiableSymbolHelpers.UncheckedArithmeticAttr)) return false;
        }

        if (method.ContainingAssembly is { } assembly)
        {
            if (VerifiableSymbolHelpers.HasAttribute(assembly, VerifiableSymbolHelpers.CheckedArithmeticAttr)) return true;
            if (VerifiableSymbolHelpers.HasAttribute(assembly, VerifiableSymbolHelpers.UncheckedArithmeticAttr)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether one arithmetic operation must be proved not to overflow. In a C# <c>checked</c> context it always must,
    /// because it throws. Inside an explicit <c>unchecked</c> expression or block it may wrap. Otherwise the rule
    /// (<see cref="RequiresNoOverflow"/>) of the code the operation is written in applies: a callee's contract or
    /// inlined body is read in the callee's mode, not the caller's (#149).
    /// </summary>
    private bool MustNotOverflow(SyntaxNode syntax, bool isCheckedContext)
    {
        if (isCheckedContext) return true;
        foreach (var ancestor in syntax.AncestorsAndSelf())
        {
            switch (ancestor)
            {
                case CheckedExpressionSyntax e:
                    return e.IsKind(SyntaxKind.CheckedExpression);
                case CheckedStatementSyntax st:
                    return st.IsKind(SyntaxKind.CheckedStatement);
                case MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax:
                    return OwnerRequiresNoOverflow(ancestor);
            }
        }

        return _requireNoOverflow;
    }

    private readonly Dictionary<SyntaxNode, bool> _ownerModes = new();

    /// <summary>
    /// The arithmetic rule of the member, local function or lambda <paramref name="node"/> declares. A contract stub
    /// read from another assembly's metadata says its own mode (<see cref="CrossAssemblyContractCache.TryGetStubMode"/>).
    /// </summary>
    private bool OwnerRequiresNoOverflow(SyntaxNode node)
    {
        if (_ownerModes.TryGetValue(node, out var known)) return known;
        bool mode;
        if (CrossAssemblyContractCache.TryGetStubMode(node, out var stubNoOverflow))
        {
            mode = stubNoOverflow;
        }
        else if (_compilation.ContainsSyntaxTree(node.SyntaxTree))
        {
            var model = _compilation.GetSemanticModel(node.SyntaxTree);
            var symbol = node is AnonymousFunctionExpressionSyntax ? model.GetSymbolInfo(node).Symbol : model.GetDeclaredSymbol(node);
            symbol ??= model.GetEnclosingSymbol(node.SpanStart);
            mode = symbol is null ? _requireNoOverflow : RequiresNoOverflow(symbol);
        }
        else
        {
            mode = _requireNoOverflow;
        }

        _ownerModes[node] = mode;
        return mode;
    }

    private readonly HashSet<string> _rangeAssumed = new(StringComparer.Ordinal);

    private static bool IsNumeralTerm(string term) =>
        System.Text.RegularExpressions.Regex.IsMatch(term, @"^(\d+|\(- \d+\))$");

    /// <summary>
    /// Assumes that an input of a C# integer type (a parameter, a loop variable, a field or property read, a call
    /// result) holds a value of that type. Real values always do; without this, Z3 would pick values no C# integer
    /// can have, and every overflow check would fail. (A string's <c>Length</c> is a property read, so it is covered too.)
    /// Returns true when nothing else needs assuming about <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The integer term whose range is assumed.</param>
    /// <param name="loc">Where the value is read, for diagnostics.</param>
    /// <param name="gamma">
    /// The path condition where the value is read. A read value is real only there: a term computed from other values
    /// (an inlined body, a field of an object built on that path) can be outside the range on other paths, so the
    /// range is assumed only under it (#149). Inputs (parameters, fresh call results) are assumed with "true".
    /// </param>
    private bool AssumeIntegralRange(SmtTypedTerm value, Location loc, string gamma = "true")
    {
        // Inside a quantifier the term can mention the bound variable, which a top-level assertion cannot.
        if (_inQuantifierDepth > 0) return false;

        if (IsNativeInteger(value.Type))
        {
            // nint and nuint: the range of the width the process has (#194).
            if (!_rangeAssumed.Contains(value.Term) && _rangeAssumed.Add(gamma == "true" ? value.Term : $"{gamma}\u0001{value.Term}"))
            {
                _termBounds[value.Term] = NativeHullBounds(value.Type);
                var nativeRange = NativeRangeFormula(value.Type, value.Term);
                AddAssertion(gamma == "true" ? nativeRange : $"(=> {gamma} {nativeRange})", "TypeRange", $"{value.Type.Name} range", loc);
            }
            return true;
        }

        if (value.Type.TypeKind == TypeKind.Enum || _types.GetSort(value.Type) != "Int" ||
            !TryGetIntegralBounds(value.Type, out var min, out var max, out _, out _))
        {
            return false;
        }

        if (!_rangeAssumed.Contains(value.Term) && _rangeAssumed.Add(gamma == "true" ? value.Term : $"{gamma}\u0001{value.Term}"))
        {
            // The interval is a shortcut for checks that already assume their operands are real values of their type.
            _termBounds[value.Term] = (min, max);
            var range = $"(and (>= {value.Term} {CalendarArithmetic.FormatBigInt(min)}) (<= {value.Term} {CalendarArithmetic.FormatBigInt(max)}))";
            AddAssertion(gamma == "true" ? range : $"(=> {gamma} {range})", "TypeRange", $"{value.Type.Name} range", loc);
        }
        return true;
    }

    /// <summary>Whether the scope asks for bit-precise arithmetic: the nearest arithmetic attribute is <c>[CheckedArithmetic]</c>.</summary>
    private static bool UsesBitVectors(IMethodSymbol method)
    {
        for (ISymbol? cur = method; cur is not null; cur = cur.ContainingType)
        {
            if (VerifiableSymbolHelpers.HasAttribute(cur, VerifiableSymbolHelpers.CheckedArithmeticAttr)) return true;
            if (VerifiableSymbolHelpers.HasAttribute(cur, VerifiableSymbolHelpers.UncheckedArithmeticAttr)) return false;
        }

        return method.ContainingAssembly is { } assembly &&
            VerifiableSymbolHelpers.HasAttribute(assembly, VerifiableSymbolHelpers.CheckedArithmeticAttr) &&
            !VerifiableSymbolHelpers.HasAttribute(assembly, VerifiableSymbolHelpers.UncheckedArithmeticAttr);
    }

    /// <summary>The value range of a C# integer type whose arithmetic can overflow (<c>int</c>, <c>uint</c>, <c>long</c>, <c>ulong</c>, <c>Int128</c>, <c>UInt128</c>).</summary>
    internal readonly record struct IntegralRange(string Min, string Max, string Modulus);

    /// <summary>As <see cref="TryGetFixedIntegralRange"/>, and for <c>nint</c> and <c>nuint</c> at the width of the operation being lowered (#194).</summary>
    private bool TryGetIntegralRange(ITypeSymbol? type, out IntegralRange range)
    {
        if (IsNativeInteger(type) && TryGetNativeBounds(type!, out var min, out var max, out var bits, out _))
        {
            range = new IntegralRange(CalendarArithmetic.FormatBigInt(min), CalendarArithmetic.FormatBigInt(max),
                CalendarArithmetic.FormatBigInt(BigInteger.One << bits));
            return true;
        }

        return TryGetFixedIntegralRange(type, out range);
    }

    internal static bool TryGetFixedIntegralRange(ITypeSymbol? type, out IntegralRange range)
    {
        range = type?.SpecialType switch
        {
            SpecialType.System_Int32 => new IntegralRange("(- 2147483648)", "2147483647", "4294967296"),
            SpecialType.System_UInt32 => new IntegralRange("0", "4294967295", "4294967296"),
            SpecialType.System_Int64 => new IntegralRange("(- 9223372036854775808)", "9223372036854775807", "18446744073709551616"),
            SpecialType.System_UInt64 => new IntegralRange("0", "18446744073709551615", "18446744073709551616"),
            _ when WideIntegers.Is(type, out var signed) && signed =>
                new IntegralRange("(- 170141183460469231731687303715884105728)", "170141183460469231731687303715884105727", "340282366920938463463374607431768211456"),
            _ when WideIntegers.Is(type) => new IntegralRange("0", "340282366920938463463374607431768211455", "340282366920938463463374607431768211456"),
            _ => default,
        };
        return range.Modulus is not null;
    }

    private static string InRange(string term, IntegralRange range) => $"(and (<= {range.Min} {term}) (<= {term} {range.Max}))";

    /// <summary>The C# value of <paramref name="exact"/> when it wraps around: reduced modulo 2^n into the type's range.</summary>
    private static string WrapIntoRange(string exact, IntegralRange range) =>
        $"(ite {InRange(exact, range)} {exact} (+ (mod (- {exact} {range.Min}) {range.Modulus}) {range.Min}))";

    /// <summary>
    /// The result of <paramref name="exact"/> must fit the type. Real operands always fit their type, so the check
    /// may assume they do; that keeps it local and still rules out every overflow a real run could meet.
    /// </summary>
    private void EmitIntOverflowObligation(string what, string exact, IntegralRange range, string gamma, Location loc, params string[] operands)
    {
        // Terms with a known interval (a string length, a literal, a sum of such) need no solver call.
        if (TryParseNumeral(range.Min, out var rangeMin) && TryParseNumeral(range.Max, out var rangeMax) && TermFitsRange(exact, rangeMin, rangeMax))
            return;

        var operandsInRange = string.Join(" ", operands.Select(o => InRange(o, range)));
        var premise = operands.Length == 1 ? operandsInRange : $"(and {operandsInRange})";
        EmitSafetyObligation("Overflow", $"Arithmetic overflow check ({what})", loc, gamma, $"(=> {premise} {InRange(exact, range)})");
    }

    private static HashSet<(BasicBlock Src, BasicBlock Dst)> FindBackEdges(ControlFlowGraph cfg)
    {
        var backEdges = new HashSet<(BasicBlock, BasicBlock)>();
        var visited = new HashSet<BasicBlock>();
        var onStack = new HashSet<BasicBlock>();

        void Dfs(BasicBlock u)
        {
            visited.Add(u);
            onStack.Add(u);
            foreach (var v in SuccessorsOf(u))
            {
                if (onStack.Contains(v))
                {
                    backEdges.Add((u, v));
                }
                else if (!visited.Contains(v))
                {
                    Dfs(v);
                }
            }
            onStack.Remove(u);
        }

        Dfs(cfg.Blocks[0]);
        return backEdges;
    }

    private static HashSet<BasicBlock> CollectNaturalLoopBlocks(BasicBlock header, List<BasicBlock> tailNodes, ControlFlowGraph cfg)
    {
        var body = new HashSet<BasicBlock> { header };
        var stack = new Stack<BasicBlock>();
        foreach (var t in tailNodes)
        {
            if (body.Add(t)) stack.Push(t);
        }

        var preds = new Dictionary<BasicBlock, List<BasicBlock>>();
        foreach (var b in cfg.Blocks) preds[b] = new List<BasicBlock>();
        foreach (var b in cfg.Blocks)
        {
            foreach (var s in SuccessorsOf(b))
            {
                preds[s].Add(b);
            }
        }

        while (stack.Count > 0)
        {
            var m = stack.Pop();
            foreach (var p in preds[m])
            {
                if (body.Add(p)) stack.Push(p);
            }
        }

        return body;
    }

    private static List<BasicBlock> ComputeRpoIgnoringBackEdges(ControlFlowGraph cfg, HashSet<(BasicBlock Src, BasicBlock Dst)> backEdges)
    {
        var visited = new HashSet<BasicBlock>();
        var postOrder = new List<BasicBlock>();

        void Dfs(BasicBlock u)
        {
            visited.Add(u);
            foreach (var v in SuccessorsOf(u))
            {
                if (!backEdges.Contains((u, v)) && !visited.Contains(v))
                {
                    Dfs(v);
                }
            }
            postOrder.Add(u);
        }

        Dfs(cfg.Blocks[0]);
        postOrder.Reverse();
        return postOrder;
    }

    private static List<BasicBlock> ComputeSubgraphRpo(BasicBlock header, HashSet<BasicBlock> nodes, HashSet<(BasicBlock Src, BasicBlock Dst)> backEdges)
    {
        var visited = new HashSet<BasicBlock>();
        var postOrder = new List<BasicBlock>();

        void Dfs(BasicBlock u)
        {
            visited.Add(u);
            foreach (var v in SuccessorsOf(u))
            {
                if (nodes.Contains(v) && !backEdges.Contains((u, v)) && !visited.Contains(v))
                {
                    Dfs(v);
                }
            }
            postOrder.Add(u);
        }

        Dfs(header);
        postOrder.Reverse();
        return postOrder;
    }

    private static IEnumerable<BasicBlock> SuccessorsOf(BasicBlock b)
    {
        if (b.ConditionalSuccessor?.Destination is { } c) yield return c;
        if (b.FallThroughSuccessor?.Destination is { } f && b.FallThroughSuccessor.Semantics == ControlFlowBranchSemantics.Regular) yield return f;
    }

    private static HashSet<ISymbol> CollectModifiedSymbols(HashSet<BasicBlock> loopBlocks)
    {
        // A capture may refer to several variables (a `ref` conditional assigns it on two paths, #151): a write
        // through it may change any of them.
        var captureAliases = new Dictionary<CaptureId, HashSet<ISymbol>>();
        var captureLinks = new List<(CaptureId Outer, CaptureId Inner)>();
        foreach (var b in loopBlocks)
        {
            foreach (var op in LoopBlockOperations(b))
            {
                foreach (var cap in op.DescendantsAndSelf().OfType<IFlowCaptureOperation>())
                {
                    RecordCapture(cap, captureAliases, captureLinks);
                }
            }
        }
        CloseCaptureAliases(captureAliases, captureLinks);

        var set = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var b in loopBlocks)
        {
            foreach (var op in LoopBlockOperations(b))
            {
                foreach (var desc in op.DescendantsAndSelf())
                {
                    AddModifiedSymbols(desc, captureAliases, set);
                }
            }
        }
        return set;
    }

    /// <summary>Notes which variable a capture refers to, or which other capture it copies.</summary>
    private static void RecordCapture(IFlowCaptureOperation cap, Dictionary<CaptureId, HashSet<ISymbol>> captureAliases, List<(CaptureId Outer, CaptureId Inner)> captureLinks)
    {
        if (!captureAliases.TryGetValue(cap.Id, out var aliases))
        {
            aliases = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            captureAliases[cap.Id] = aliases;
        }
        if (cap.Value is ILocalReferenceOperation lr) aliases.Add(lr.Local);
        else if (cap.Value is IParameterReferenceOperation pr) aliases.Add(pr.Parameter);
        else if (cap.Value is IFlowCaptureReferenceOperation inner) captureLinks.Add((cap.Id, inner.Id));
    }

    /// <summary>Gives each capture the variables of the captures it copies, until nothing changes.</summary>
    private static void CloseCaptureAliases(Dictionary<CaptureId, HashSet<ISymbol>> captureAliases, List<(CaptureId Outer, CaptureId Inner)> captureLinks)
    {
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (outer, inner) in captureLinks)
            {
                if (captureAliases.TryGetValue(inner, out var innerAliases))
                {
                    foreach (var sym in innerAliases) changed |= captureAliases[outer].Add(sym);
                }
            }
        }
    }

    /// <summary>Adds the variables one operation declares or writes.</summary>
    private static void AddModifiedSymbols(IOperation desc, Dictionary<CaptureId, HashSet<ISymbol>> captureAliases, HashSet<ISymbol> set)
    {
        switch (desc)
        {
            case IVariableDeclaratorOperation vd:
                set.Add(vd.Symbol);
                break;
            case ISimpleAssignmentOperation sa:
                AddAssignedSym(sa.Target, captureAliases, set);
                break;
            case IDeconstructionAssignmentOperation da:
                AddAssignedSym(da.Target, captureAliases, set);
                break;
            case ICompoundAssignmentOperation ca:
                AddAssignedSym(ca.Target, captureAliases, set);
                break;
            case IIncrementOrDecrementOperation inc:
                AddAssignedSym(inc.Target, captureAliases, set);
                break;
            case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } arg:
                AddAssignedSym(arg.Value, captureAliases, set);
                break;
            case IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declared }:
                set.Add(declared);
                break;
            case IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol recursiveDeclared }:
                set.Add(recursiveDeclared);
                break;
            case IListPatternOperation { DeclaredSymbol: ILocalSymbol listDeclared }:
                set.Add(listDeclared);
                break;
        }
    }

    /// <summary>A store into the object a constructor builds: an assignment to <c>this</c> or to one of its members.</summary>
    private static bool WritesThis(IOperation op)
    {
        var target = op switch
        {
            ISimpleAssignmentOperation sa => sa.Target,
            ICompoundAssignmentOperation ca => ca.Target,
            ICoalesceAssignmentOperation co => co.Target,
            IIncrementOrDecrementOperation inc => inc.Target,
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } arg => arg.Value,
            IDeconstructionAssignmentOperation da => da.Target,
            _ => null
        };
        return target is not null && target.DescendantsAndSelf().Any(t =>
            t is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } &&
            (t.Parent is IMemberReferenceOperation || ReferenceEquals(t, target)));
    }

    private static void AddAssignedSym(IOperation target, Dictionary<CaptureId, HashSet<ISymbol>> captureAliases, HashSet<ISymbol> set)
    {
        if (target is ILocalReferenceOperation lr) set.Add(lr.Local);
        else if (target is IParameterReferenceOperation pr) set.Add(pr.Parameter);
        else if (target is IFlowCaptureReferenceOperation cr && captureAliases.TryGetValue(cr.Id, out var syms)) set.UnionWith(syms);
        else if (target is ITupleOperation tuple)
        {
            foreach (var element in tuple.Elements) AddAssignedSym(element, captureAliases, set);
        }
        else if (target is IDeclarationExpressionOperation decl) AddAssignedSym(decl.Expression, captureAliases, set);
        else if (target is IConversionOperation conv) AddAssignedSym(conv.Operand, captureAliases, set);
    }

    private static ITypeSymbol GetSymbolType(ISymbol sym) => sym switch
    {
        ILocalSymbol l => l.Type,
        IParameterSymbol p => p.Type,
        _ => throw new InvalidOperationException($"Unexpected symbol kind {sym.Kind}")
    };
}
