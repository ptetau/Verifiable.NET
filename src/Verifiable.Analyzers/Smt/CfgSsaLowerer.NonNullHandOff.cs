using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// #268: a value whose type the nullable annotations say is not null is assumed not null wherever it enters a method: a
// parameter (EmitTypeAssumptions at the entry), a field or property of a value read there, an element of a collection.
// So each place where code hands a value to such a type must prove it is not null, or a caller inherits a false proof:
// `Square? q = null; return Lib.Seven(q);` was proved because Seven's proof assumes its parameter is not null. The
// places are the arguments of every call (methods, constructors, `base(...)`/`this(...)`, indexers, extension methods'
// `this`, `ref`/`in` arguments, framework members), the values stored in fields and properties (object initializers,
// `with`, constructor bodies), and the elements of collection expressions, array initializers and tuples. A method's
// own returns and `out`/`ref` parameters are checked at its exits (VerifyNonNullExit, #250) with the same rules.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The operations whose lowering is in progress: a value under a conversion is checked once, after the conversion.</summary>
    private readonly HashSet<IOperation> _operationsBeingLowered = [];

    /// <summary>
    /// The non-null goals set here, as path condition and goal. A goal set again under the same path condition is the same
    /// fact (the earlier one is proved under fewer assumptions), so it is not set twice, also not by a framework member's
    /// own check of the same argument (<see cref="IsRepeatedNonNullGoal"/>).
    /// </summary>
    private readonly HashSet<string> _nonNullHandOffGoals = [with(StringComparer.Ordinal)];

    /// <summary>Semantic models by syntax tree, for C#'s null-state analysis (<see cref="MayGiveNull"/>).</summary>
    private readonly Dictionary<SyntaxTree, SemanticModel> _semanticModels = [];

    /// <summary>Where a value goes that its type says is not null, and what to call it in a diagnostic.</summary>
    private readonly record struct NonNullTarget(ITypeSymbol Type, string Subject, string What, string Reason, string Kind = "Precondition");

    private SemanticModel SemanticModelOf(SyntaxTree tree)
    {
        if (!_semanticModels.TryGetValue(tree, out var model))
        {
            model = _compilation.GetSemanticModel(tree);
            _semanticModels[tree] = model;
        }

        return model;
    }

    /// <summary>The value each operation was lowered to last (<see cref="OwnTypedValue"/>).</summary>
    private readonly Dictionary<IOperation, SmtTypedTerm> _loweredValues = [];

    /// <summary>
    /// The symbols that can hold a null C#'s null-state analysis was told is not there, by the member whose code it is
    /// (<see cref="NullCarryingSymbols"/>).
    /// </summary>
    private readonly Dictionary<SyntaxNode, HashSet<ISymbol>> _nullCarryingSymbols = [];

    /// <summary>
    /// Whether the value of <paramref name="node"/> can be a null that C#'s null-state analysis does not see (#250, #268):
    /// a <see langword="null"/> or <see langword="default"/>, a <c>!</c> that silenced a value the analysis says may be null,
    /// or a variable, field or property such a null was stored in (<see cref="NullCarryingSymbols"/>), as the value
    /// itself, an arm of a <c>?:</c> or <see langword="switch"/> expression, the right of a <c>??</c>, or under parentheses or a cast.
    /// One inside an argument, a lambda or an initializer is not the value: where that one goes is checked there, and
    /// what a call or member returns is not null when its type says so. A <c>!</c> on a value the analysis already knows
    /// is not null silences only a warning about its parts (<c>Box&lt;T?&gt;</c> as <c>Box&lt;T&gt;</c>), which
    /// <see cref="CheckNestedNonNull"/> checks.
    /// </summary>
    private bool CarriesNull(SyntaxNode node, SemanticModel model) => node switch
    {
        PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression) => SilencesNull(suppressed, model),
        LiteralExpressionSyntax or DefaultExpressionSyntax => IsNullSource(node),
        ParenthesizedExpressionSyntax paren => CarriesNull(paren.Expression, model),
        CastExpressionSyntax cast => CarriesNull(cast.Expression, model),
        ConditionalExpressionSyntax conditional => CarriesNull(conditional.WhenTrue, model) || CarriesNull(conditional.WhenFalse, model),
        BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) => CarriesNull(coalesce.Right, model),
        SwitchExpressionSyntax switchExpression => switchExpression.Arms.Any(arm => CarriesNull(arm.Expression, model)),
        AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) => CarriesNull(assignment.Right, model),
        AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression) =>
            CarriesNull(assignment.Left, model) || CarriesNull(assignment.Right, model),
        IdentifierNameSyntax or MemberAccessExpressionSyntax when model.GetSymbolInfo(node).Symbol is { } symbol && NullCarryingSymbols(node, model).Contains(symbol) => true,
        // A value of a type parameter declared `T?` (a call's result, a member): C#'s analysis says that of every value of
        // an unconstrained type parameter, so it is asked only here, where nothing else would say so.
        ExpressionSyntax expression when model.GetTypeInfo(expression).Type is ITypeParameterSymbol => AnalysisSaysMayBeNull(expression, model),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="expression"/> is a value C#'s analysis knows nothing about: it comes from code where
    /// nullable annotations are off (<c>#nullable disable</c>, or a member declared there), which may give null whatever
    /// its type says. A new object, array or collection is not null wherever it is made.
    /// </summary>
    private static bool IsOblivious(ExpressionSyntax expression, SemanticModel model)
    {
        switch (expression)
        {
            case BaseObjectCreationExpressionSyntax:
            case ArrayCreationExpressionSyntax:
            case ImplicitArrayCreationExpressionSyntax:
            case CollectionExpressionSyntax:
            case LiteralExpressionSyntax:
            case InterpolatedStringExpressionSyntax:
                return false;
        }

        var info = model.GetTypeInfo(expression);
        return info.Nullability.Annotation == NullableAnnotation.None && info.Type is { IsValueType: false };
    }

    /// <summary>
    /// A cast that changes only the nullable annotations of a value's parts (<c>(Box&lt;Square&gt;)(object)box</c> for a
    /// <c>Box&lt;Square?&gt;</c>, or a direct cast, which C# only warns about) keeps the parts as they are, but the code that
    /// reads the result takes the parts its type says are not null as not null: each must be proved so
    /// (<see cref="CheckNestedNonNull"/>), as at a hand-off.
    /// </summary>
    private void CheckCastKeepsParts(IOperation op, SmtTypedTerm value, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations) ||
            op is not IConversionOperation { IsImplicit: false, Conversion.IsUserDefined: false, Type: { IsReferenceType: true } target } cast)
        {
            return;
        }

        IOperation source = cast.Operand;
        while (source is IConversionOperation { Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            source = source is IConversionOperation inner ? inner.Operand : ((IParenthesizedOperation)source).Operand;
        }

        if (source.Type is { } sourceType)
        {
            CheckNestedNonNull(value, sourceType, target, gamma, op.Syntax.GetLocation(), CastTarget(target), depth: 0);
        }
    }

    private static NonNullTarget CastTarget(ITypeSymbol type) =>
        new(type,
            $"the cast to '{Shown(type)}'",
            $"The cast to '{Shown(type)}' must keep its parts non-null",
            $"The cast gives a '{Shown(type)}', which is not nullable where its parts are, and the code that reads it relies on that.");

    /// <summary>Whether a <c>!</c> silenced a null: the analysis says its operand may be null, or its operand can carry one.</summary>
    private bool SilencesNull(PostfixUnaryExpressionSyntax suppressed, SemanticModel model) =>
        AnalysisSaysMayBeNull(suppressed.Operand, model) || IsDeclaredNullable(suppressed.Operand, model) || CarriesNull(suppressed.Operand, model);

    /// <summary>
    /// Whether <paramref name="expression"/> names a parameter, a local (not a <see langword="var"/> one: those are always
    /// declared nullable, and <see cref="CarriesNull"/> follows what they hold), a field, a property or a method whose
    /// declared type is a nullable reference type. C#'s analysis does not always say so of the operand of a <c>!</c>: in a
    /// lambda passed to a generic method, it reports the operand as not null.
    /// </summary>
    private static bool IsDeclaredNullable(ExpressionSyntax expression, SemanticModel model) =>
        model.GetSymbolInfo(expression).Symbol switch
        {
            IParameterSymbol parameter => parameter.Type,
            ILocalSymbol local when !IsVarLocal(local) => local.Type,
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            IMethodSymbol method => method.ReturnType,
            _ => null,
        } is { IsValueType: false, NullableAnnotation: NullableAnnotation.Annotated };

    /// <summary>Whether <paramref name="local"/> is declared with <see langword="var"/> (<c>var x = ...</c>, or <c>out var x</c> and the like).</summary>
    private static bool IsVarLocal(ILocalSymbol local) =>
        local.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: true } } ||
                                                 r.GetSyntax() is SingleVariableDesignationSyntax { Parent: DeclarationExpressionSyntax { Type.IsVar: true } });

    /// <summary>
    /// Whether C#'s null-state analysis says <paramref name="expression"/> may be null. For a value of an unconstrained
    /// type parameter it says so always (the type argument may be nullable), which tells nothing of where a null comes
    /// from: there only a value whose type is <c>T?</c> counts, and the nulls <see cref="CarriesNull"/> finds.
    /// </summary>
    private static bool AnalysisSaysMayBeNull(ExpressionSyntax expression, SemanticModel model)
    {
        var info = model.GetTypeInfo(expression);
        if (info.Type is ITypeParameterSymbol)
        {
            // The type of the expression carries the flow state, so the declaration says whether it is `T?`.
            var declared = model.GetSymbolInfo(expression).Symbol switch
            {
                // A `var` local is always declared `T?`: what it holds is known from its initializer (CarriesNull).
                ILocalSymbol local => IsVarLocal(local) ? null : local.Type,
                IParameterSymbol parameter => parameter.Type,
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                IMethodSymbol method => method.ReturnType,
                _ => null,
            };
            return declared?.NullableAnnotation == NullableAnnotation.Annotated;
        }

        return info.Nullability.FlowState == NullableFlowState.MaybeNull;
    }

    /// <summary>
    /// The variables, fields and properties that the code of the member holding <paramref name="node"/> (the method being
    /// proved, or a member whose body is lowered into it) can store a null C#'s null-state analysis does not see in: the
    /// operand of a <c>!</c> that silenced a null (after it, the analysis takes it as not null), and what is declared or
    /// assigned from a value that <see cref="CarriesNull"/>. Found once per member, to a fixed point (each round adds a
    /// symbol or ends).
    /// </summary>
    private HashSet<ISymbol> NullCarryingSymbols(SyntaxNode node, SemanticModel model)
    {
        var body = node.AncestorsAndSelf().LastOrDefault(n => n is MemberDeclarationSyntax and not BaseTypeDeclarationSyntax) ?? node.SyntaxTree.GetRoot();
        if (_nullCarryingSymbols.TryGetValue(body, out var known))
        {
            return known;
        }

        var carrying = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        _nullCarryingSymbols[body] = carrying;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var inner in body.DescendantNodes())
            {
                foreach (var stored in StoredNulls(inner, model))
                {
                    changed |= carrying.Add(stored);
                }
            }
        }

        return carrying;
    }

    /// <summary>
    /// The symbols <paramref name="node"/> stores a value that <see cref="CarriesNull"/> in: the operand of a <c>!</c> that
    /// silenced a null, a declared or assigned variable, field or property (also <c>??=</c>), each part of a
    /// deconstruction of a tuple written out (<c>var (a, b) = (x!, 1)</c>), and a <see langword="var"/> pattern's variable.
    /// </summary>
    private IEnumerable<ISymbol> StoredNulls(SyntaxNode node, SemanticModel model)
    {
        switch (node)
        {
            case PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression) && SilencesNull(suppressed, model):
                return Symbols(model.GetSymbolInfo(suppressed.Operand).Symbol);
            case VariableDeclaratorSyntax { Initializer.Value: { } value } declarator when CarriesNull(value, model):
                return Symbols(model.GetDeclaredSymbol(declarator));
            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax, Right: TupleExpressionSyntax parts } deconstruction
                when deconstruction.IsKind(SyntaxKind.SimpleAssignmentExpression):
                return DeconstructedNulls(deconstruction.Left, parts, model);
            case AssignmentExpressionSyntax assignment when (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)) &&
                                                         CarriesNull(assignment.Right, model):
                return Symbols(model.GetSymbolInfo(assignment.Left).Symbol);
            case IsPatternExpressionSyntax { Pattern: VarPatternSyntax { Designation: SingleVariableDesignationSyntax variable } } test when CarriesNull(test.Expression, model):
                return Symbols(model.GetDeclaredSymbol(variable));
            default:
                return [];
        }
    }

    private static IEnumerable<ISymbol> Symbols(ISymbol? symbol) => symbol is null ? [] : [symbol];

    /// <summary>The parts of <paramref name="target"/> (a tuple of variables, or <c>var (a, b)</c>) that get a value that <see cref="CarriesNull"/>.</summary>
    private IEnumerable<ISymbol> DeconstructedNulls(ExpressionSyntax target, TupleExpressionSyntax parts, SemanticModel model)
    {
        IReadOnlyList<SyntaxNode> targets = target switch
        {
            TupleExpressionSyntax tuple => tuple.Arguments.Select(a => (SyntaxNode)a.Expression).ToList(),
            DeclarationExpressionSyntax { Designation: ParenthesizedVariableDesignationSyntax designation } => designation.Variables,
            _ => [],
        };
        for (var i = 0; i < targets.Count && i < parts.Arguments.Count; i++)
        {
            var value = parts.Arguments[i].Expression;
            var symbol = targets[i] switch
            {
                SingleVariableDesignationSyntax single => model.GetDeclaredSymbol(single),
                DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax single } => model.GetDeclaredSymbol(single),
                ExpressionSyntax expression => model.GetSymbolInfo(expression).Symbol,
                _ => null,
            };
            if (symbol is not null && CarriesNull(value, model))
            {
                yield return symbol;
            }
        }
    }

    /// <summary>
    /// Lowers <paramref name="op"/> (see <see cref="LowerExpressionCore"/>), recording that it is in progress so that a
    /// value under a conversion is checked by <see cref="CheckNonNullHandOff"/> after the conversion, not before.
    /// </summary>
    private SmtTypedTerm LowerTrackedExpression(IOperation op, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var added = _operationsBeingLowered.Add(op);
        try
        {
            var value = LowerExpressionCore(op, gamma, env, emitObligations, inlineDepth);
            _loweredValues[op] = value;
            return value;
        }
        finally
        {
            if (added)
            {
                _operationsBeingLowered.Remove(op);
            }
        }
    }

    /// <summary>
    /// The goal that <paramref name="value"/>, the value of <paramref name="op"/>, is not null where it goes to a type that
    /// says so (<see cref="HandOffTarget"/>), by the rules of <see cref="NonNullGoal"/>, the same as for a return.
    /// </summary>
    private void CheckNonNullHandOff(IOperation op, SmtTypedTerm value, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations) || HandOffTarget(op) is not { } target)
        {
            return;
        }

        value = OwnTypedValue(op, value);

        // The parts of the value are known not to be null where its term's type says so (ContractExpressionTranslator.PartsAsKnown),
        // which can say less than the static type of the expression: C# gives a part the null state it worked out (#268).
        if (SourceType(op) is { } source)
        {
            CheckNestedNonNull(value, _translator.PartsAsKnown(value.Type, source), target.Type, gamma, op.Syntax.GetLocation(), target, depth: 0);
        }

        var location = op.Syntax.GetLocation();
        var model = op.SemanticModel;
        if (NonNullGoal(value, target.Type, () => MayGiveNull(location, model)) is { } goal)
        {
            EmitNonNullGoal(goal, gamma, location, target);
        }
    }

    private void EmitNonNullGoal(string goal, string gamma, Location loc, NonNullTarget target)
    {
        var key = gamma + "\n" + goal;
        if (_inQuantifierDepth == 0 && _nonNullHandOffGoals.Contains(key))
        {
            return;
        }

        EmitSafetyObligation(target.Kind, target.What, loc, gamma, goal, target.Reason);
        if (_inQuantifierDepth == 0)
        {
            _nonNullHandOffGoals.Add(key);
        }
    }

    /// <summary>
    /// The goals of <see cref="CheckNestedNonNull"/> for a returned value (#250's non-null return, for its parts): the
    /// static type of the returned expression at <paramref name="loc"/> may say less than the return type.
    /// </summary>
    private void CheckNestedNonNullReturn(SmtTypedTerm retTerm, string gamma, Location loc)
    {
        if (loc.SourceTree is not { } tree || !_compilation.ContainsSyntaxTree(tree) ||
            tree.GetRoot().FindNode(loc.SourceSpan, getInnermostNodeForTie: true) is not { } node)
        {
            return;
        }

        var expression = node switch
        {
            ReturnStatementSyntax { Expression: { } returned } => returned,
            ArrowExpressionClauseSyntax arrow => arrow.Expression,
            ExpressionSyntax e => e,
            _ => null,
        };
        if (expression is null || SemanticModelOf(tree).GetTypeInfo(expression).Type is not { } source)
        {
            return;
        }

        var returnType = _method.ReturnType;
        CheckNestedNonNull(retTerm, _translator.PartsAsKnown(retTerm.Type, source), returnType, gamma, loc, new NonNullTarget(
            returnType,
            $"the return of '{_method.Name}'",
            $"non-null return of '{_method.Name}'",
            "",
            "Postcondition"), depth: 0);
    }

    /// <summary>The static type of the value <paramref name="op"/> hands on, under the conversions the compiler adds (null for a <see langword="null"/>).</summary>
    /// <summary>
    /// The value of <paramref name="op"/> with the type its term has: a conversion to an interface or <see cref="object"/>
    /// can keep its operand's term (an <c>ImmutableDictionary</c> seen as an <c>IImmutableDictionary</c> is still the
    /// map), and the null of that term is its operand's type's.
    /// </summary>
    private SmtTypedTerm OwnTypedValue(IOperation op, SmtTypedTerm value)
    {
        while (op is IConversionOperation { Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            op = op is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)op).Operand;
            if (_loweredValues.TryGetValue(op, out var inner) && string.Equals(inner.Term, value.Term, StringComparison.Ordinal))
            {
                value = inner;
            }
        }

        return value;
    }

    private static ITypeSymbol? SourceType(IOperation op)
    {
        while (op is IConversionOperation { Conversion.IsUserDefined: false } conversion)
        {
            op = conversion.Operand;
        }

        return op.Type;
    }

    /// <summary>
    /// A value whose type differs from the type it goes to only in the nullable annotations of its parts (a
    /// <c>Box&lt;Square?&gt;</c> passed as a <c>Box&lt;Square&gt;</c>, an <c>ImmutableList&lt;Square?&gt;</c> as an
    /// <c>ImmutableList&lt;Square&gt;</c>, a <c>(Square?, int)</c> as a <c>(Square, int)</c>: C# only warns, and <c>!</c>
    /// silences it) holds its parts as they are, but the reader of the target type assumes each part it says is not null
    /// is not (EmitTypeAssumptions walks fields, tuple elements and the elements of a sequence). So each part the target
    /// type makes non-null, and the source type does not, must be proved not null: a field or tuple element of a record
    /// or class type always, one of a type without a null case where it may be null (its source type says so), and the
    /// elements of a sequence all at once.
    /// </summary>
    private void CheckNestedNonNull(SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, Location loc, NonNullTarget what, int depth)
    {
        if (depth > 3 || SymbolEqualityComparer.IncludeNullability.Equals(source, target))
        {
            return;
        }

        // A part is read only from a value that is not null.
        if (_types.TryGetNullTerm(value.Type, out var valueNull))
        {
            gamma = CombineAnd(gamma, $"(not (= {value.Term} {valueNull}))");
        }

        if (!TryCheckNestedElements(value, source, target, gamma, loc, what) && IsSameTypeButForAnnotations(source, target))
        {
            CheckNestedParts(value, source, target, gamma, loc, what, depth);
        }
    }

    /// <summary>
    /// For a sequence passed as itself or as an interface it implements (<c>IEnumerable&lt;Square&gt;</c>, which C#'s
    /// variance allows), the goal of <see cref="CheckNestedNonNull"/> that each element of <paramref name="value"/> is not
    /// null, when the target's element type says so and the source's does not. False when the value is not such a sequence.
    /// </summary>
    private bool TryCheckNestedElements(SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, Location loc, NonNullTarget what)
    {
        if (target is not INamedTypeSymbol { TypeArguments.Length: 1 } targetSequence ||
            !_types.TryGetSequenceInfo(source, out _, out var seqId, out _) || SourceElement(source, targetSequence) is not { } sourceElement)
        {
            return false;
        }

        var element = targetSequence.TypeArguments[0];
        if (sourceElement.NullableAnnotation == NullableAnnotation.NotAnnotated)
        {
            return true;
        }

        var index = "__ver_nn_" + (++_quantifierCounter).ToString(CultureInfo.InvariantCulture);
        var id = seqId.ToString(CultureInfo.InvariantCulture);
        var item = new SmtTypedTerm($"(select (seq_elems_{id} {value.Term}) {index})", sourceElement);
        if (NestedPartGoal(item, element) is { } notNull)
        {
            EmitNonNullGoal(
                $"(forall (({index} Int)) (=> (and (>= {index} 0) (< {index} (seq_count_{id} {value.Term}))) {notNull}))",
                gamma, loc, NestedTarget(what, "every element", source, targetSequence));
        }

        return true;
    }

    /// <summary>
    /// The goals of <see cref="CheckNestedNonNull"/> for each slot of <paramref name="value"/>, and for the parts of each: the
    /// value's own slots (a tuple with other element names is a datatype of its own), read as the target's parts.
    /// </summary>
    private void CheckNestedParts(SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, Location loc, NonNullTarget what, int depth)
    {
        if (!_types.TryGetComposite(value.Type, out var composite) || composite is null)
        {
            return;
        }

        for (var i = 0; i < composite.Fields.Count; i++)
        {
            var field = composite.Fields[i];
            if (PartType(target, field, i) is not { } targetPart || PartType(source, field, i) is not { } sourcePart)
            {
                continue;
            }

            var part = new SmtTypedTerm($"({field.AccessorName} {value.Term})", field.Type);
            if (sourcePart.NullableAnnotation != NullableAnnotation.NotAnnotated && NestedPartGoal(part, targetPart) is { } notNull)
            {
                EmitNonNullGoal(notNull, gamma, loc, NestedTarget(what, field.Name, source, target));
            }

            CheckNestedNonNull(part, sourcePart, targetPart, gamma, loc, what, depth + 1);
        }
    }

    /// <summary>
    /// The goal that <paramref name="part"/>, a part of a value, is not null as the target's part type
    /// <paramref name="targetPart"/> says (<see cref="CheckNestedNonNull"/>), or null when that type says nothing its
    /// readers rely on. A part of a type parameter has its own null test, and its readers take it as not null where the
    /// type argument is not nullable (<see cref="AssumeTypeParameterValueNotNull"/>), so it has the goal too (#268).
    /// </summary>
    private string? NestedPartGoal(SmtTypedTerm part, ITypeSymbol targetPart)
    {
        if (targetPart is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated } typeParameter)
        {
            return part.Type is ITypeParameterSymbol &&
                   _types.Resolve(typeParameter) is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false }
                ? WithTypeParameterPremises(TypeParameterNonNullGoal(part, typeParameter, targetPart))
                : null;
        }

        if (!IsCheckedNonNullPart(targetPart))
        {
            return null;
        }

        var partNull = _types.TryGetNullTerm(targetPart, out var modelled) ? modelled : GetOrDeclareNullRefTerm(part.Type);
        return $"(not (= {part.Term} {partNull}))";
    }

    /// <summary>Whether <paramref name="source"/> and <paramref name="target"/> are one type but for the annotations of their parts (a tuple: the same element types).</summary>
    private static bool IsSameTypeButForAnnotations(ITypeSymbol source, ITypeSymbol target)
    {
        if (source is INamedTypeSymbol { IsTupleType: true } sourceTuple && target is INamedTypeSymbol { IsTupleType: true } targetTuple)
        {
            return SymbolEqualityComparer.Default.Equals(sourceTuple.TupleUnderlyingType ?? sourceTuple, targetTuple.TupleUnderlyingType ?? targetTuple);
        }

        return SymbolEqualityComparer.Default.Equals(source.OriginalDefinition, target.OriginalDefinition);
    }

    /// <summary>Whether a part of type <paramref name="part"/> is assumed not null by its readers and checked here (not a string, a type parameter or a delegate).</summary>
    private static bool IsCheckedNonNullPart(ITypeSymbol part) =>
        part is not ITypeParameterSymbol and
        { IsReferenceType: true, NullableAnnotation: NullableAnnotation.NotAnnotated, SpecialType: not SpecialType.System_String, TypeKind: not TypeKind.Delegate };

    /// <summary>The goal of <see cref="CheckNestedNonNull"/> for the part <paramref name="part"/> of <paramref name="outer"/>'s value.</summary>
    private static NonNullTarget NestedTarget(NonNullTarget outer, string part, ITypeSymbol source, ITypeSymbol target) =>
        outer with
        {
            What = $"'{part}' of {outer.Subject} must be non-null",
            Reason = $"The value is a '{Shown(source)}', which says '{part}' may be null, but it is used as a '{Shown(target)}', which says it is not, and code that reads it relies on that. Make sure '{part}' is not null, or keep the nullable type.",
        };

    /// <summary>
    /// The element type <paramref name="source"/> has as a <paramref name="target"/>: its own type argument when it is a
    /// construction of the same type, or the type argument of the interface of that type it implements.
    /// </summary>
    private static ITypeSymbol? SourceElement(ITypeSymbol source, INamedTypeSymbol target)
    {
        var definition = target.OriginalDefinition;
        if (source is INamedTypeSymbol { TypeArguments.Length: 1 } named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, definition))
        {
            return named.TypeArguments[0];
        }

        return source.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, definition)) is { TypeArguments.Length: 1 } implemented
            ? implemented.TypeArguments[0]
            : null;
    }

    /// <summary>The type <paramref name="type"/> gives the slot <paramref name="field"/> (the <paramref name="index"/>th): a tuple element's, or its member's.</summary>
    private static ITypeSymbol? PartType(ITypeSymbol type, SmtFieldInfo field, int index)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            return index < tuple.TupleElements.Length ? tuple.TupleElements[index].Type : null;
        }

        if (field.Member is not { } member)
        {
            return null;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.GetMembers(member.Name).FirstOrDefault(c => SymbolEqualityComparer.Default.Equals(c.OriginalDefinition, member.OriginalDefinition)) is { } candidate)
            {
                return candidate switch
                {
                    IPropertySymbol property => property.Type,
                    IFieldSymbol f => f.Type,
                    IParameterSymbol parameter => parameter.Type,
                    _ => null,
                };
            }
        }

        return null;
    }

    /// <summary>Whether a <c>Precondition</c> goal was set already, under the same path condition, by <see cref="CheckNonNullHandOff"/>.</summary>
    private bool IsRepeatedNonNullGoal(string kind, string gamma, string goalTerm) =>
        _inQuantifierDepth == 0 && _nonNullHandOffGoals.Count > 0 && string.Equals(kind, "Precondition", StringComparison.Ordinal) &&
        _nonNullHandOffGoals.Contains(gamma + "\n" + goalTerm);

    /// <summary>
    /// Where the value of <paramref name="op"/> goes, when that place has a reference type that may say it is not null:
    /// the parameter of an argument (not an <see langword="out"/> one, which the callee does not read), the field or
    /// property an assignment or initializer stores it in, or the element type of the collection expression, array
    /// initializer or tuple it is an element of. Null otherwise, and for a value under a conversion that is being lowered
    /// (the converted value is checked instead). <c>Spec</c>'s members are not calls that run.
    /// </summary>
    private NonNullTarget? HandOffTarget(IOperation op)
    {
        var cur = op;
        var parent = cur.Parent;
        while (parent is IConversionOperation { Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            if (_operationsBeingLowered.Contains(parent))
            {
                return null;
            }

            cur = parent;
            parent = cur.Parent;
        }

        return parent switch
        {
            IArgumentOperation { Parameter: { RefKind: not RefKind.Out } parameter } arg when ReferenceEquals(arg.Value, cur) =>
                ArgumentTarget(parameter),
            ISimpleAssignmentOperation { Target: IMemberReferenceOperation { Member: IPropertySymbol or IFieldSymbol } member } assign
                when ReferenceEquals(assign.Value, cur) => MemberTarget(member.Member),
            IPropertyInitializerOperation { InitializedProperties.Length: 1 } property => MemberTarget(property.InitializedProperties[0]),
            IFieldInitializerOperation { InitializedFields.Length: 1 } field => MemberTarget(field.InitializedFields[0]),
            ICollectionExpressionOperation collection when collection.Type is { } collectionType && ElementType(collectionType) is { } element =>
                ElementTarget(element, collectionType),
            IArrayInitializerOperation initializer when ArrayOf(initializer) is { } array => ElementTarget(array.ElementType, array),
            ITupleOperation { Type: INamedTypeSymbol { IsTupleType: true } tupleType } tuple => TupleTarget(tuple, cur, tupleType),
            IReturnOperation { Kind: OperationKind.Return } ret when EnclosingLambda(ret) is { } lambda => LambdaReturnTarget(LambdaReturnType(lambda)),
            _ => null,
        };
    }

    /// <summary>The anonymous function whose body holds <paramref name="op"/>, when the nearest function around it is one.</summary>
    private static IAnonymousFunctionOperation? EnclosingLambda(IOperation op)
    {
        for (var parent = op.Parent; parent is not null; parent = parent.Parent)
        {
            switch (parent)
            {
                case IAnonymousFunctionOperation lambda:
                    return lambda;
                case ILocalFunctionOperation or IMethodBodyBaseOperation:
                    return null;
            }
        }

        return null;
    }

    /// <summary>
    /// The type that what <paramref name="lambda"/> returns goes to: its delegate's return type, as the code that calls it
    /// (a LINQ operator building an <c>ImmutableList&lt;Square&gt;</c>) takes it, which C# infers again in its null-state
    /// analysis (<c>Func&lt;int, Square&gt;</c> for <c>i =&gt; c ? null! : new Square(i)</c>, whose own return type it
    /// left oblivious). Where either says the result is not null, it is the non-null one.
    /// </summary>
    private static ITypeSymbol LambdaReturnType(IAnonymousFunctionOperation lambda)
    {
        var own = lambda.Symbol.ReturnType;
        return lambda.Parent is IDelegateCreationOperation { Type: INamedTypeSymbol { DelegateInvokeMethod.ReturnType: { NullableAnnotation: NullableAnnotation.NotAnnotated } delegateReturn } } &&
               own.NullableAnnotation != NullableAnnotation.NotAnnotated
            ? delegateReturn
            : own;
    }

    /// <summary>
    /// What an anonymous function returns goes to its delegate's return type (<see cref="LambdaReturnType"/>), which the
    /// code that calls it takes as not null. The goal is the same as for any other hand-off, proved in the lambda's body,
    /// where its parameter is an element of the source with that element's facts (#268): not only where the code can give
    /// null, which missed a <c>default(Square)!</c> and a <c>default(T)!</c>.
    /// </summary>
    private static NonNullTarget LambdaReturnTarget(ITypeSymbol returnType) =>
        new(returnType,
            "the value the lambda returns",
            "The value the lambda returns must be non-null",
            $"The lambda returns a '{Shown(returnType)}', which is not nullable, and the code that uses its results relies on that. Return a value that is not null on every path, or make the lambda's return type nullable.");

    private static NonNullTarget? ArgumentTarget(IParameterSymbol parameter)
    {
        var member = parameter.ContainingSymbol;
        if (member is not (IMethodSymbol or IPropertySymbol) ||
            string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(member.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
        {
            return null;
        }

        // A verified member does not take an [AllowNull] parameter as not null (EmitParameterAssumptions), so it may be given null.
        if (AllowsNull(parameter) && VerifiableSymbolHelpers.GetScope(member) == VerificationScope.Verifiable)
        {
            return null;
        }

        var callee = member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor } => $"the constructor of '{member.ContainingType?.Name}'",
            IPropertySymbol => $"the indexer of '{member.ContainingType?.Name}'",
            _ => $"'{member.ContainingType?.Name}.{member.Name}'",
        };
        return new NonNullTarget(
            parameter.Type,
            $"argument '{parameter.Name}' of {callee}",
            $"Argument '{parameter.Name}' of {callee} must be non-null",
            $"The parameter '{parameter.Name}' of {callee} has the non-nullable type '{Shown(parameter.Type)}', and {callee} is proved as if it is not null. Pass a value that is not null on every path, or make the parameter nullable.");
    }

    private static NonNullTarget MemberTarget(ISymbol member)
    {
        var type = member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type;
        var name = $"'{member.ContainingType?.Name}.{member.Name}'";
        return new NonNullTarget(
            type,
            $"the value stored in {name}",
            $"The value stored in {name} must be non-null",
            $"{name} has the non-nullable type '{Shown(type)}', and every reader of it is proved as if it is not null. Store a value that is not null on every path, or make its type nullable.");
    }

    private static NonNullTarget ElementTarget(ITypeSymbol element, ITypeSymbol container) =>
        new(element,
            $"an element of '{Shown(container)}'",
            $"Element of '{Shown(container)}' must be non-null",
            $"Each element of '{Shown(container)}' has the non-nullable type '{Shown(element)}', and every reader of one is proved as if it is not null. Add a value that is not null, or make the element type nullable.");

    private static NonNullTarget? TupleTarget(ITupleOperation tuple, IOperation element, INamedTypeSymbol tupleType)
    {
        var index = tuple.Elements.IndexOf(element);
        if (index < 0 || index >= tupleType.TupleElements.Length)
        {
            return null;
        }

        var field = tupleType.TupleElements[index];
        return new NonNullTarget(
            field.Type,
            $"element '{field.Name}' of the tuple",
            $"Element '{field.Name}' of the tuple must be non-null",
            $"The element '{field.Name}' of '{Shown(tupleType)}' has the non-nullable type '{Shown(field.Type)}', and every reader of it is proved as if it is not null. Use a value that is not null, or make the element type nullable.");
    }

    /// <summary>The array an initializer (or a nested one, of a multi-dimensional array) fills.</summary>
    private static IArrayTypeSymbol? ArrayOf(IArrayInitializerOperation initializer)
    {
        IOperation? cur = initializer;
        while (cur is IArrayInitializerOperation)
        {
            cur = cur.Parent;
        }

        return (cur as IArrayCreationOperation)?.Type as IArrayTypeSymbol;
    }

    /// <summary>The element type of a collection a collection expression builds: an array's, or the one type argument of a generic collection.</summary>
    private static ITypeSymbol? ElementType(ITypeSymbol collection) => collection switch
    {
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol { TypeArguments.Length: 1 } named => named.TypeArguments[0],
        _ => null,
    };
}
