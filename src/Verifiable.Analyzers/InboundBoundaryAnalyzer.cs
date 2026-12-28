using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// Boundary enforcement analyzer. In every build, <c>VER008</c> on each <see langword="default"/> of an alias struct in checked
/// code (<see cref="AliasDefaults"/>, #366), and on each write of an alias's <c>Value</c> in any code
/// (<see cref="AliasValueWrites"/>). Opt-in (<c>VerifiableEnforceInboundBoundary=true</c>): <c>VER008</c> wherever code
/// that is not proved (<see cref="VerifiableSymbolHelpers.IsProved"/>; generated boundary code aside) could break a fact the
/// prover assumes where a value enters <c>[Verifiable]</c> code, the cage entry contract (<see cref="CageEntryContract"/>, #333):
/// a call of an <c>[InboundPort]</c> method, or of a member with <c>Spec.Requires</c>; a value passed into proved code that
/// may break a fact the member assumes of it; a delegate made from such a member; a <see langword="new"/>, <see langword="with"/> or member write
/// of an <c>[Invariant]</c> type; a <see langword="default"/> value, array or field of a type whose default may break a fact;
/// and a null made into a place that says it is not null (<see cref="NullSources"/>). A
/// crossing is any call the code makes, written or not (<see cref="ExecutedCalls"/>): methods, constructors, accessors,
/// indexers, operators and conversions, and the calls the compiler adds.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InboundBoundaryAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The operations <see cref="ExecutedCalls.Of"/> lists calls for, and event accessors.</summary>
    private static readonly ImmutableArray<OperationKind> CrossingKinds =
    [
        OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.With, OperationKind.PropertyReference,
        OperationKind.CollectionExpression, OperationKind.Using, OperationKind.UsingDeclaration, OperationKind.Loop,
        OperationKind.DeconstructionAssignment, OperationKind.RecursivePattern, OperationKind.ListPattern, OperationKind.SlicePattern,
        OperationKind.ImplicitIndexerReference, OperationKind.Interpolation, OperationKind.Binary, OperationKind.Unary,
        OperationKind.Conversion, OperationKind.CompoundAssignment, OperationKind.Increment, OperationKind.Decrement,
        OperationKind.Coalesce, OperationKind.EventAssignment,
    ];

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.UncheckedBoundaryCall];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startCtx =>
        {
            // In checked code, no opt-in (#366): every `default` of an alias struct is refused.
            AliasDefaults.Register(startCtx);
            // Nor to the writes that get past an alias's rule: every one is refused, proved code or not.
            AliasValueWrites.Register(startCtx);
            var enforced = startCtx.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(
                    "build_property.VerifiableEnforceInboundBoundary",
                    out var enforceVal) &&
                SmtBuildOptions.IsTrue(enforceVal);
            // A library's type that leaves members unset is refused in checked code too (#366).
            LibraryUnsetMembers.Register(startCtx, enforced);
            if (!enforced)
            {
                return;
            }

            var boundary = new Boundary(startCtx.Compilation, startCtx.Options);
            startCtx.RegisterOperationAction(boundary.AnalyzeCrossing, CrossingKinds);
            startCtx.RegisterOperationAction(boundary.AnalyzeMethodReference, OperationKind.MethodReference);
            startCtx.RegisterOperationAction(boundary.AnalyzeDefaultValue, OperationKind.DefaultValue);
            startCtx.RegisterOperationAction(boundary.AnalyzeArrayCreation, OperationKind.ArrayCreation);
            startCtx.RegisterOperationAction(boundary.AnalyzeFieldWrite, OperationKind.FieldReference);
            startCtx.RegisterSyntaxNodeAction(boundary.AnalyzeStackAlloc, SyntaxKind.StackAllocArrayCreationExpression);
            startCtx.RegisterSymbolAction(boundary.AnalyzeStorage, SymbolKind.Field, SymbolKind.Property);
            NullSources.Register(startCtx, boundary.ReportsCrossing);
        });
    }

    /// <summary>
    /// Whether code owned by <paramref name="owner"/> is held to the boundary: its body is not proved (#334, #340: a
    /// <c>[VerifiableCandidate]</c> or <c>[Ghost]</c> member is held to it like any other unless it is proved, and a
    /// <c>[PureAxiom]</c> body is assumed, never proved, wherever it is), and it is not generated boundary code (a port, a
    /// gate, a constrained type's template), which checks its inputs.
    /// </summary>
    internal static bool IsUncheckedCaller(ISymbol? owner)
    {
        // An entry guard (#323) reads the values its member is given, to check them: it is the check, not a crossing.
        if (owner is null || VerifiableSymbolHelpers.IsExemptGeneratedCode(owner) || VerifiableSymbolHelpers.IsEntryGuardCode(owner))
        {
            return false;
        }

        if (!VerifiableSymbolHelpers.IsProved(owner))
        {
            return true;
        }

        // A lambda or local function is proved with the member it is written in, and so is not proved inside a [PureAxiom].
        for (var cur = owner; cur is not null and not INamedTypeSymbol; cur = cur.ContainingSymbol)
        {
            if (VerifiableSymbolHelpers.HasAttribute(cur, VerifiableSymbolHelpers.PureAxiomAttr) || cur is IMethodSymbol { IsExtern: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The per-compilation state: the settings by file and the proved implementations of overridable members.</summary>
    private sealed class Boundary(Compilation compilation, AnalyzerOptions options)
    {
        private readonly ConcurrentDictionary<SyntaxTree, CageEntrySettings> _settings = new();
        private readonly Lazy<Dictionary<IMethodSymbol, List<IMethodSymbol>>> _provedImplementations =
            new(() => ProvedImplementations(compilation), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>The settings that apply to the member <paramref name="target"/> (those of the file that declares it).</summary>
        private CageEntrySettings SettingsOf(IMethodSymbol target)
        {
            var tree = target.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree;
            return tree is null || !compilation.ContainsSyntaxTree(tree) ? default : SettingsOf(tree);
        }

        private CageEntrySettings SettingsOf(SyntaxTree tree) =>
            _settings.GetOrAdd(tree, t => CageEntryContract.SettingsFor(options, t));

        /// <summary>Whether the crossing rules already report a null passed for <paramref name="parameter"/> of <paramref name="method"/>.</summary>
        public bool ReportsCrossing(IMethodSymbol method, IParameterSymbol parameter) =>
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.InboundPortAttr) ||
            CageEntryContract.HasRequires(compilation, method) ||
            (CageEntryContract.ProofReliesOnEntry(method) && CageEntryContract.IsNonNull(parameter.Type, parameter.OriginalDefinition.Type));

        public void AnalyzeCrossing(OperationAnalysisContext ctx)
        {
            if (!IsUncheckedCaller(ctx.ContainingSymbol))
            {
                return;
            }

            if (ctx.Operation is IEventAssignmentOperation { EventReference: IEventReferenceOperation { Event: { } evt } } eventAssignment &&
                (eventAssignment.Adds ? evt.AddMethod : evt.RemoveMethod) is { } accessor)
            {
                CheckCall(ctx, accessor, ctx.Operation, [eventAssignment.HandlerValue], exactly: false);
            }

            foreach (var call in ExecutedCalls.Of(ctx.Operation))
            {
                if (call.Method is { } method)
                {
                    CheckCall(ctx, method, call.Site, ArgumentsOf(call), call.KnownExactly || IsNonVirtualCall(call));
                }
            }

            switch (ctx.Operation)
            {
                case IObjectCreationOperation creation when creation.Type is INamedTypeSymbol createdType:
                    AnalyzeInvariantMutation(ctx, createdType, creation.Syntax.GetLocation());
                    AnalyzeImplicitStructConstruction(ctx, creation);
                    AnalyzeUnsetMembers(ctx, creation);
                    AnalyzeConstructedTypeArguments(ctx, createdType, creation.Syntax.GetLocation());
                    break;

                case IInvocationOperation invocation:
                    AnalyzeConstructedTypeArguments(ctx, invocation.TargetMethod, invocation.Syntax.GetLocation());
                    break;

                case IWithOperation withOp when withOp.Type is INamedTypeSymbol withType:
                    AnalyzeInvariantMutation(ctx, withType, withOp.Syntax.GetLocation());
                    break;

                case IPropertyReferenceOperation propRef when ExecutedCalls.AccessOf(propRef).Writes && IsMemberWriteOfAnotherValue(ctx, propRef.Instance):
                    AnalyzeInvariantMutation(ctx, propRef.Property.ContainingType, propRef.Syntax.GetLocation());
                    break;
            }
        }

        /// <summary>A delegate or function pointer made from a member: whoever calls it can pass any values.</summary>
        public void AnalyzeMethodReference(OperationAnalysisContext ctx)
        {
            var reference = (IMethodReferenceOperation)ctx.Operation;
            if (!IsUncheckedCaller(ctx.ContainingSymbol) || IsInNameOf(reference))
            {
                return;
            }

            var method = reference.Method;
            AnalyzeConstructedTypeArguments(ctx, method, reference.Syntax.GetLocation());
            foreach (var target in Targets(method, exactly: !reference.IsVirtual || !CfgSsaLowerer.IsOverridable(method), reference.Instance?.Type))
            {
                if ((DelegateReason(target, method) ?? (CageEntryContract.ProofReliesOnEntry(target) ? DelegateParts(method, reference) : null)) is { } why)
                {
                    Report(ctx, reference.Syntax.GetLocation(), "VER008_Delegate", target, why);
                    return;
                }
            }
        }

        /// <summary>Why a delegate to <paramref name="target"/> (as <paramref name="method"/>) crosses into checked code, or null.</summary>
        private string? DelegateReason(IMethodSymbol target, IMethodSymbol method)
        {
            if (VerifiableSymbolHelpers.HasAttribute(target, VerifiableSymbolHelpers.InboundPortAttr))
            {
                return "is an `[InboundPort]` method, whose generated port checks its inputs";
            }

            if (CageEntryContract.HasRequires(compilation, target))
            {
                return "declares `Spec.Requires`";
            }

            if (!CageEntryContract.ProofReliesOnEntry(target))
            {
                return null;
            }

            var facts = UncertainFacts(target, method, ImmutableArray<IOperation?>.Empty);
            return facts.Count > 0 ? "assumes on entry that " + JoinFacts(facts) : null;
        }

        public void AnalyzeDefaultValue(OperationAnalysisContext ctx)
        {
            var op = (IDefaultValueOperation)ctx.Operation;
            if (!IsUncheckedCaller(ctx.ContainingSymbol) || op.Type is not { } type || IsComparedOnly(op) ||
                !CageEntryContract.IsNonDefaultable(type, SettingsOf(op.Syntax.SyntaxTree)))
            {
                return;
            }

            ctx.ReportDiagnostic(DefaultDiagnostic(ctx.Compilation, op.Syntax.GetLocation(), type, "a `default` value"));
        }

        public void AnalyzeArrayCreation(OperationAnalysisContext ctx)
        {
            var op = (IArrayCreationOperation)ctx.Operation;
            if (!IsUncheckedCaller(ctx.ContainingSymbol) || op.Initializer is not null || op.Type is not IArrayTypeSymbol { ElementType: var element })
            {
                return;
            }

            if (op.DimensionSizes.All(d => d.ConstantValue is { HasValue: true, Value: 0 }) ||
                !CageEntryContract.IsNonDefaultable(element, SettingsOf(op.Syntax.SyntaxTree)))
            {
                return;
            }

            ctx.ReportDiagnostic(DefaultDiagnostic(ctx.Compilation, op.Syntax.GetLocation(), element, "an array whose elements start as `default`"));
        }

        public void AnalyzeStackAlloc(SyntaxNodeAnalysisContext ctx)
        {
            var node = (StackAllocArrayCreationExpressionSyntax)ctx.Node;
            if (node.Initializer is not null || !IsUncheckedCaller(ctx.ContainingSymbol) || node.Type is not ArrayTypeSyntax { ElementType: var elementSyntax })
            {
                return;
            }

            if (ctx.SemanticModel.GetTypeInfo(elementSyntax, ctx.CancellationToken).Type is not { } element ||
                !CageEntryContract.IsNonDefaultable(element, SettingsOf(node.SyntaxTree)))
            {
                return;
            }

            ctx.ReportDiagnostic(DefaultDiagnostic(ctx.Compilation, node.GetLocation(), element, "a `stackalloc` buffer whose elements start as `default`"));
        }

        /// <summary>A write to a field of an <c>[Invariant]</c> type, outside the initializer or constructor of the value being made.</summary>
        public void AnalyzeFieldWrite(OperationAnalysisContext ctx)
        {
            var fieldRef = (IFieldReferenceOperation)ctx.Operation;
            if (!IsUncheckedCaller(ctx.ContainingSymbol) || fieldRef.Field.IsStatic || !IsWritten(fieldRef) ||
                !IsMemberWriteOfAnotherValue(ctx, fieldRef.Instance))
            {
                return;
            }

            AnalyzeInvariantMutation(ctx, fieldRef.Field.ContainingType, fieldRef.Syntax.GetLocation());
        }

        /// <summary>A field or auto-property of a type whose default may break a fact, which code that is not proved may leave at its default.</summary>
        public void AnalyzeStorage(SymbolAnalysisContext ctx)
        {
            if (!IsUncheckedCaller(ctx.Symbol) || ctx.Symbol.IsImplicitlyDeclared || StorageAnalysis.StoredType(ctx.Symbol) is not { } type)
            {
                return;
            }

            if (ctx.Symbol.Locations.FirstOrDefault(l => l.IsInSource) is not { SourceTree: { } tree } location ||
                !CageEntryContract.IsNonDefaultable(type, SettingsOf(tree)) ||
                StorageAnalysis.IsAlwaysSet(ctx.Symbol, ctx.Compilation, ctx.CancellationToken))
            {
                return;
            }

            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                location,
                isCandidate: false,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_DefaultStorage"),
                relatedLocation: null,
                relatedHeading: null,
                $"{ctx.Symbol.ContainingType?.Name}.{ctx.Symbol.Name}",
                type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }

        private void CheckCall(OperationAnalysisContext ctx, IMethodSymbol method, IOperation site, ImmutableArray<IOperation?> arguments, bool exactly)
        {
            if (VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.InboundPortAttr))
            {
                ReportInboundPort(ctx, method, site);
                return;
            }

            foreach (var target in Targets(method, exactly, InstanceOf(site)?.Type))
            {
                // A precondition counts whoever relies on it: a proved member, a [PureAxiom] or a generated template member
                // (ReadUnchecked's bounds, #322) alike. Nothing is exempt for being an intrinsic.
                if (CageEntryContract.HasRequires(compilation, target))
                {
                    ReportRequires(ctx, target, site);
                    return;
                }

                if (CageEntryContract.ProofReliesOnEntry(target) && UncertainFacts(target, method, arguments, InstanceOf(site)) is { Count: > 0 } facts)
                {
                    Report(ctx, site.Syntax.GetLocation(), "VER008_EntryFacts", target, JoinFacts(facts));
                    return;
                }
            }
        }

        /// <summary>
        /// The members a call of <paramref name="method"/> may run whose entry contract counts: the member itself, and when
        /// another implementation may run, every proved override or implementation in this compilation that a value of the
        /// receiver's static type <paramref name="receiver"/> (null: not known) can run.
        /// </summary>
        private IEnumerable<IMethodSymbol> Targets(IMethodSymbol method, bool exactly, ITypeSymbol? receiver)
        {
            yield return method;
            if (exactly || !(CfgSsaLowerer.IsOverridable(method) || method is { IsStatic: true, IsAbstract: true } or { IsStatic: true, IsVirtual: true }))
            {
                yield break;
            }

            if (_provedImplementations.Value.TryGetValue(method.OriginalDefinition, out var implementations))
            {
                foreach (var implementation in implementations.Where(i => VirtualDispatch.MayRun(receiver, i.ContainingType)))
                {
                    yield return implementation;
                }
            }
        }

        /// <summary>
        /// The facts <paramref name="target"/> assumes on entry that the values passed (<paramref name="arguments"/>, by
        /// parameter; a missing one is not known) and its receiver may break. <paramref name="called"/> is the member as
        /// the call sees it, whose parameter types carry the call's type arguments.
        /// </summary>
        private List<EntryFact> UncertainFacts(IMethodSymbol target, IMethodSymbol called, ImmutableArray<IOperation?> arguments, IOperation? instance = null)
        {
            var settings = SettingsOf(target);
            var facts = new List<EntryFact>();
            var parameters = SymbolEqualityComparer.Default.Equals(target.OriginalDefinition, called.OriginalDefinition) ? called.Parameters : target.Parameters;
            for (var i = 0; i < parameters.Length; i++)
            {
                AddParameterFacts(facts, parameters[i], i < arguments.Length ? arguments[i] : null, settings);
            }

            if (!target.IsStatic && target.MethodKind != MethodKind.Constructor && target.ContainingType is { } receiverType)
            {
                facts.AddRange(CageEntryContract.ReceiverFacts(receiverType, settings));
                if (instance?.Type is { } seenAs && CertainValues.PartsWidened(instance, seenAs))
                {
                    facts.Add(PartFact("this", seenAs));
                }
            }

            return facts;
        }

        /// <summary>The facts assumed of <paramref name="parameter"/> that <paramref name="argument"/> (null: not known) may break.</summary>
        private void AddParameterFacts(List<EntryFact> facts, IParameterSymbol parameter, IOperation? argument, CageEntrySettings settings)
        {
            try
            {
                facts.AddRange(CageEntryContract.ParameterFacts(parameter, settings)
                    .Where(fact => argument is null || !CertainValues.Meets(fact, argument)));
                var taken = NullableParts.Taken(parameter, compilation);
                if (Unknown(parameter, taken, argument))
                {
                    facts.Add(new EntryFact(CageEntryFact.NonNull, $"`{parameter.Name}` is not null{NullableHint}", AboutAPart: false));
                }

                if (argument is not null && parameter.RefKind != RefKind.Out && !CertainValues.PartsCertain(argument, taken))
                {
                    facts.Add(PartFact(parameter.Name, taken));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A bug here must not turn into an analyzer crash (AD0001, a warning) with nothing said of the call: it is refused.
                facts.Add(new EntryFact(CageEntryFact.NonNull, $"`{parameter.Name}` can be checked (internal error {ex.GetType().Name}; please report it)", AboutAPart: false));
            }
        }

        private const string NullableHint = " (C# may not know: where nullable is off or after `!`, enable it or check the value with `??`)";

        /// <summary>Whether a value C# knows nothing about goes where the member takes a type parameter's value as not null.</summary>
        private static bool Unknown(IParameterSymbol parameter, ITypeSymbol taken, IOperation? argument)
        {
            var declared = parameter.OriginalDefinition.Type;
            var onlyStated = CageEntryContract.IsNonNull(taken, declared) && !CageEntryContract.IsNonNull(parameter.Type, declared);
            return onlyStated && parameter.RefKind != RefKind.Out && (argument is null || !CertainValues.IsStatedNotNull(argument));
        }

        private static EntryFact PartFact(string name, ITypeSymbol expected) => new(
            CageEntryFact.NonNull,
            $"the parts of `{name}` are not null where `{Shown(expected)}` says so{NullableHint}",
            AboutAPart: true);

        private static string Shown(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        /// <summary>The fact a delegate of the type it is made as would break: its caller passes what that type takes (#417).</summary>
        private static string? DelegateParts(IMethodSymbol method, IOperation reference)
        {
            if (reference.Parent is not IDelegateCreationOperation { Type: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } } ||
                invoke.Parameters.Length != method.Parameters.Length)
            {
                return null;
            }

            var broken = invoke.Parameters.Zip(method.Parameters, (from, to) => (From: from.Type, To: to))
                .Where(p => NullableParts.PartsAllowMore(p.From, p.To.Type, 0))
                .Select(p => PartFact(p.To.Name, p.To.Type).Statement)
                .FirstOrDefault();
            return broken is null ? null : "assumes on entry that " + broken;
        }

        private static IOperation? InstanceOf(IOperation site) => site switch
        {
            IInvocationOperation invocation => invocation.Instance,
            IPropertyReferenceOperation property => property.Instance,
            _ => null,
        };

        /// <summary>The values passed for each parameter of the member a call runs, where they are known.</summary>
        private static ImmutableArray<IOperation?> ArgumentsOf(ExecutedCall call) => call.Kind switch
        {
            ExecutedCallKind.Invocation when call.Site is IInvocationOperation inv => ByParameter(call.Method!, inv.Arguments),
            ExecutedCallKind.Construction when call.Site is IObjectCreationOperation creation => ByParameter(call.Method!, creation.Arguments),
            ExecutedCallKind.Getter when call.Site is IPropertyReferenceOperation prop => ByParameter(call.Method!, prop.Arguments),
            ExecutedCallKind.Setter when call.Site is IPropertyReferenceOperation prop => SetterArguments(call.Method!, prop),
            ExecutedCallKind.Operator => OperandsOf(call.Site),
            _ => ImmutableArray<IOperation?>.Empty,
        };

        private static ImmutableArray<IOperation?> ByParameter(IMethodSymbol method, ImmutableArray<IArgumentOperation> arguments)
        {
            var values = new IOperation?[method.Parameters.Length];
            foreach (var argument in arguments)
            {
                if (argument.Parameter is { Ordinal: var ordinal } && ordinal < values.Length && argument.ArgumentKind != ArgumentKind.ParamArray)
                {
                    values[ordinal] = argument.Value;
                }
            }

            return [.. values];
        }

        /// <summary>The indexer's arguments and the value assigned (only that of a simple assignment is known).</summary>
        private static ImmutableArray<IOperation?> SetterArguments(IMethodSymbol setter, IPropertyReferenceOperation prop)
        {
            var values = ByParameter(setter, prop.Arguments).ToBuilder();
            if (values.Count > 0)
            {
                values[values.Count - 1] = prop.Parent is ISimpleAssignmentOperation assignment && ReferenceEquals(assignment.Target, prop) ? assignment.Value : null;
            }

            return values.ToImmutable();
        }

        private static ImmutableArray<IOperation?> OperandsOf(IOperation site) => site switch
        {
            IBinaryOperation bin => [bin.LeftOperand, bin.RightOperand],
            IUnaryOperation un => [un.Operand],
            IConversionOperation conv => [conv.Operand],
            _ => ImmutableArray<IOperation?>.Empty,
        };

        /// <summary>A call that runs the member it names: not dispatched at run time (<c>base.M()</c>, a struct's or sealed type's member, a static one).</summary>
        private static bool IsNonVirtualCall(ExecutedCall call) => call.Site switch
        {
            IInvocationOperation inv when call.Kind == ExecutedCallKind.Invocation => !inv.IsVirtual,
            _ => call.Method is { } method && !CfgSsaLowerer.IsOverridable(method),
        };

        /// <summary>
        /// Whether a member write changes a value other than the one an object or <see langword="with"/> initializer, or the
        /// type's own constructor, is making (those are checked where the value is made).
        /// </summary>
        private static bool IsMemberWriteOfAnotherValue(OperationAnalysisContext ctx, IOperation? instance) =>
            instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } &&
            !(instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } &&
              ctx.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor });

        private static bool IsWritten(IFieldReferenceOperation fieldRef) => fieldRef.Parent switch
        {
            IAssignmentOperation assignment => ReferenceEquals(assignment.Target, fieldRef),
            IIncrementOrDecrementOperation => true,
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } => true,
            _ => false,
        };

        private static bool IsInNameOf(IOperation op)
        {
            for (var cur = op.Parent; cur is not null; cur = cur.Parent)
            {
                if (cur is INameOfOperation)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A <see langword="default"/> only compared with, by the built-in or the compiler's or template's equality, or in a pattern:
        /// the value goes nowhere. A hand-written operator is a crossing like any other.
        /// </summary>
        private static bool IsComparedOnly(IDefaultValueOperation op)
        {
            var parent = op.Parent;
            while (parent is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false })
            {
                parent = parent.Parent;
            }

            return parent switch
            {
                IPatternOperation => true,
                IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } bin =>
                    bin.OperatorMethod is null || bin.OperatorMethod.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsExemptGeneratedCode(bin.OperatorMethod),
                _ => false,
            };
        }

        /// <summary>A struct made with its implicit parameterless constructor is its <see langword="default"/>, less what an initializer sets.</summary>
        private void AnalyzeImplicitStructConstruction(OperationAnalysisContext ctx, IObjectCreationOperation creation)
        {
            if (creation.Type is not { IsValueType: true } type || creation.Constructor is not { IsImplicitlyDeclared: true, Parameters.Length: 0 } ||
                SmtTypeSystem.GetInvariantMembers(type).Count > 0)
            {
                return;
            }

            var settings = SettingsOf(creation.Syntax.SyntaxTree);
            if (creation.Initializer is null
                    ? CageEntryContract.IsNonDefaultable(type, settings)
                    : StorageAnalysis.LeavesUnsafeDefault(type, creation.Initializer, settings))
            {
                ctx.ReportDiagnostic(DefaultDiagnostic(ctx.Compilation, creation.Syntax.GetLocation(), type, "a value with `new()` and no constructor (its parts start as `default`)"));
            }
        }

        /// <summary>A class whose values are taken as made by checked code, made with the compiler's constructor and a member left unset.</summary>
        private void AnalyzeUnsetMembers(OperationAnalysisContext ctx, IObjectCreationOperation creation)
        {
            if (creation.Type is not { IsReferenceType: true } type || creation.Constructor is not { IsImplicitlyDeclared: true, Parameters.Length: 0 } ||
                !CageEntryContract.IsMadeByCheckedCode(type))
            {
                return;
            }

            var set = StorageAnalysis.Assigned(creation.Initializer);
            if (StorageAnalysis.LeftUnset(type, set, SettingsOf(creation.Syntax.SyntaxTree), ctx.Compilation, ctx.CancellationToken) is { } unset)
            {
                ctx.ReportDiagnostic(DefaultDiagnostic(ctx.Compilation, creation.Syntax.GetLocation(), type, $"a value with `new()` that leaves `{unset.Name}` unset (it starts as `default`)"));
            }
        }

        /// <summary>
        /// A type argument with <c>[Invariant]</c> members given for a type parameter with the <see langword="new"/>() constraint:
        /// the generic code can then run <c>new T()</c>, a construction of the type that no rule sees. (A struct's
        /// <c>new T()</c> is its <see langword="default"/>, whose facts are checked where it crosses.)
        /// </summary>
        private static void AnalyzeConstructedTypeArguments(OperationAnalysisContext ctx, ISymbol member, Location loc)
        {
            var pairs = new List<(ITypeParameterSymbol Parameter, ITypeSymbol Argument)>();
            if (member is IMethodSymbol method)
            {
                pairs.AddRange(method.TypeParameters.Zip(method.TypeArguments, (p, a) => (p, a)));
            }

            for (var type = member as INamedTypeSymbol ?? member.ContainingType; type is not null; type = type.ContainingType)
            {
                pairs.AddRange(type.TypeParameters.Zip(type.TypeArguments, (p, a) => (p, a)));
            }

            foreach (var (parameter, argument) in pairs)
            {
                if (parameter.HasConstructorConstraint && argument is INamedTypeSymbol named && !SymbolEqualityComparer.Default.Equals(parameter, argument))
                {
                    AnalyzeInvariantMutation(ctx, named, loc);
                }
            }
        }

        private static void AnalyzeInvariantMutation(OperationAnalysisContext ctx, INamedTypeSymbol targetType, Location loc)
        {
            if (VerifiableSymbolHelpers.IsExemptGeneratedCode(targetType) ||
                SmtTypeSystem.GetInvariantMembers(targetType).Count == 0)
            {
                return;
            }

            var gateShortName = targetType.ContainingType is null
                ? $"{targetType.Name}Gate"
                : $"{targetType.ContainingType.Name}_{targetType.Name}Gate";
            var props = ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_InvariantBypass");
            var typeLoc = VerifiableSymbolHelpers.DeclarationIn(targetType, ctx.Compilation);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                loc,
                isCandidate: false,
                props,
                typeLoc,
                typeLoc is not null ? $"`{targetType.Name}` declares `[Invariant]` rules here:" : null,
                targetType.Name,
                gateShortName));
        }

        private static void ReportInboundPort(OperationAnalysisContext ctx, IMethodSymbol method, IOperation site)
        {
            var methodDisplay = Display(method);
            var portTypeName = method.ContainingType.Name + "Port";
            var portMethodDisplay = $"{portTypeName}.{method.Name}(...)";
            var props = ImmutableDictionary<string, string?>.Empty
                .Add("FixKind", "VER008_UsePort")
                .Add("PortType", portTypeName)
                .Add("MethodName", method.Name)
                .Add("IsStatic", method.IsStatic ? "true" : "false")
                .Add("PortNamespace", method.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : string.Empty);

            var targetLoc = VerifiableSymbolHelpers.DeclarationIn(method, ctx.Compilation);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                site.Syntax.GetLocation(),
                isCandidate: false,
                props,
                targetLoc,
                targetLoc is not null ? $"`{methodDisplay}` is marked `[InboundPort]` here:" : null,
                methodDisplay,
                portMethodDisplay));
        }

        private static void ReportRequires(OperationAnalysisContext ctx, IMethodSymbol target, IOperation site)
        {
            var methodDisplay = Display(target);
            var props = ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_RequiresBypass");
            var targetLoc = VerifiableSymbolHelpers.DeclarationIn(target, ctx.Compilation);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                site.Syntax.GetLocation(),
                isCandidate: false,
                props,
                targetLoc,
                targetLoc is not null ? $"`{methodDisplay}` declares `Spec.Requires` here:" : null,
                methodDisplay));
        }

        private static void Report(OperationAnalysisContext ctx, Location location, string fixKind, IMethodSymbol target, string detail)
        {
            var methodDisplay = Display(target);
            var targetLoc = VerifiableSymbolHelpers.DeclarationIn(target, ctx.Compilation);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                location,
                isCandidate: false,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", fixKind),
                targetLoc,
                targetLoc is not null ? $"`{methodDisplay}` is declared here:" : null,
                methodDisplay,
                detail));
        }

        private static Diagnostic DefaultDiagnostic(Compilation compilation, Location location, ITypeSymbol type, string what)
        {
            var typeLoc = VerifiableSymbolHelpers.DeclarationIn(type, compilation);
            return VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                location,
                isCandidate: false,
                ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_DefaultValue"),
                typeLoc,
                typeLoc is not null ? $"`{type.Name}` is declared here:" : null,
                type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                what);
        }

        private static string JoinFacts(List<EntryFact> facts)
        {
            const int Shown = 3;
            var statements = facts.Select(f => f.Statement).Distinct(StringComparer.Ordinal).ToList();
            var text = string.Join("; ", statements.Take(Shown));
            return statements.Count > Shown ? $"{text}; and {(statements.Count - Shown).ToString(CultureInfo.InvariantCulture)} more" : text;
        }

        private static string Display(IMethodSymbol method) => method switch
        {
            { MethodKind: MethodKind.Constructor } => $"new {method.ContainingType.Name}(...)",
            { AssociatedSymbol: IPropertySymbol property } => $"{method.ContainingType.Name}.{property.Name}",
            { AssociatedSymbol: IEventSymbol evt } => $"{method.ContainingType.Name}.{evt.Name}",
            _ => $"{method.ContainingType.Name}.{method.Name}",
        };

        /// <summary>For each overridable member, the proved members in this compilation that override or implement it.</summary>
        private static Dictionary<IMethodSymbol, List<IMethodSymbol>> ProvedImplementations(Compilation compilation)
        {
            Dictionary<IMethodSymbol, List<IMethodSymbol>> map = [with(SymbolEqualityComparer.Default)];
            foreach (var type in AllTypes(compilation.Assembly.GlobalNamespace))
            {
                AddProvedImplementations(map, type);
            }

            return map;
        }

        private static void AddProvedImplementations(Dictionary<IMethodSymbol, List<IMethodSymbol>> map, INamedTypeSymbol type)
        {
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(VerifiableSymbolHelpers.IsProved))
            {
                for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                {
                    AddImplementation(map, overridden, method);
                }

                foreach (var explicitImplementation in method.ExplicitInterfaceImplementations)
                {
                    AddImplementation(map, explicitImplementation, method);
                }
            }

            foreach (var member in type.AllInterfaces.SelectMany(i => i.GetMembers().OfType<IMethodSymbol>()))
            {
                if (type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation && VerifiableSymbolHelpers.IsProved(implementation))
                {
                    AddImplementation(map, member, implementation);
                }
            }
        }

        private static void AddImplementation(Dictionary<IMethodSymbol, List<IMethodSymbol>> map, IMethodSymbol overridden, IMethodSymbol implementation)
        {
            var key = overridden.OriginalDefinition;
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }

            if (!list.Contains(implementation, SymbolEqualityComparer.Default))
            {
                list.Add(implementation);
            }
        }

        private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceSymbol ns)
                {
                    foreach (var type in AllTypes(ns))
                    {
                        yield return type;
                    }
                }
                else if (member is INamedTypeSymbol type)
                {
                    yield return type;
                    foreach (var nested in AllTypes(type))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }
}
