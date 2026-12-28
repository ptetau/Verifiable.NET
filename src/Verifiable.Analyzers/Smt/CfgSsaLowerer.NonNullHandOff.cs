using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    private readonly record struct NonNullTarget(ITypeSymbol Type, string Subject, string What, string Reason, string Kind = "Precondition")
    {
        /// <summary>The type the place is declared with by code of the program, its type parameters not replaced, when there is one.</summary>
        public ITypeSymbol? Declared { get; init; }
    }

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

    /// <summary>
    /// The goals of <see cref="CheckNonNullHandOff"/> for a part of a deconstruction stored in a field or property
    /// (<c>(t.A, t.B) = (s!, 1)</c>, or <c>(X, Y) = (x, y)</c> in a constructor), which goes to the member as an
    /// assignment's value does but is no operation of its own (#347). The member's type says the part is not null, and so
    /// does the term of the value it is stored in afterwards, which its readers and its hand-offs take on trust.
    /// <paramref name="written"/> is the expression written for the part, when the value is a tuple literal.
    /// </summary>
    private void CheckDeconstructedStore(IOperation elemTarget, SmtTypedTerm part, IOperation? written, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations) || elemTarget is not IMemberReferenceOperation { Member: IPropertySymbol or IFieldSymbol } member)
        {
            return;
        }

        var target = MemberTarget(member.Member);
        var location = (written ?? elemTarget).Syntax.GetLocation();
        CheckNestedNonNull(part, part.Type, target.Type, gamma, location, target, depth: 0);
        // Without the expression written for the part, nothing rules out a null.
        if (NonNullGoal(part, target.Type, () => written is null || MayGiveNull(location, written.SemanticModel)) is { } goal)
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
    /// How many parts deep <see cref="CheckNestedNonNull"/> follows a value (a field of an element of a field ...). A
    /// type that holds a value of itself (<c>Node&lt;T&gt;(T Value, Node&lt;T&gt;? Next)</c>) has no last level, so a
    /// value whose parts still differ from the target's past this depth is refused (<see cref="RefuseUncheckedPart"/>).
    /// </summary>
    private const int MaxNestedNonNullDepth = 8;

    /// <summary>Where a goal of <see cref="WalkNestedNonNull"/> goes: the path condition it holds under, the goal, and what to call it.</summary>
    private delegate void NestedNonNullSink(string gamma, string goal, NonNullTarget what);

    /// <summary>One walk of <see cref="WalkNestedNonNull"/>: where the value is handed on, what it is, and where its goals go.</summary>
    private readonly record struct NestedNonNullWalk(Location Loc, NonNullTarget What, NestedNonNullSink Emit, int PartsDown, int Reach);

    /// <summary>The items of a collection, as one quantified part: the bound variable, its sort, which values of it are items, and the item.</summary>
    private readonly record struct NestedItems(string Binder, string Sort, string Items, SmtTypedTerm Item, ITypeSymbol ItemTarget, string Name);

    /// <summary>
    /// A value whose type differs from the type it goes to only in the nullable annotations of its parts (a
    /// <c>Box&lt;Square?&gt;</c> passed as a <c>Box&lt;Square&gt;</c>, an <c>ImmutableList&lt;Square?&gt;</c> as an
    /// <c>ImmutableList&lt;Square&gt;</c>, a <c>(Square?, int)</c> as a <c>(Square, int)</c>: C# only warns, and <c>!</c>
    /// silences it) holds its parts as they are, but the reader of the target type assumes each part it says is not null
    /// is not (EmitTypeAssumptions walks fields, tuple elements, the payload of a <c>Nullable&lt;T&gt;</c>, and the items of
    /// a collection, each read afresh at any depth). So each part the target type makes non-null, and the source type
    /// does not, must be proved not null: a field or tuple element of a record or class type always, one of a type
    /// without a null case where it may be null (its source type says so), and the items of a collection all at once,
    /// with the parts of each (#319). A part this cannot follow is refused (<see cref="RefuseUncheckedPart"/>).
    /// </summary>
    private void CheckNestedNonNull(SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, Location loc, NonNullTarget what, int depth) =>
        WalkNestedNonNull(new NestedNonNullWalk(loc, what, (g, goal, w) => EmitNonNullGoal(goal, g, loc, w), PartsDown(value.Term),
            CageEntryContract.ReachOf(what.Declared, EntrySettings)), value, source, target, gamma, depth);

    private void WalkNestedNonNull(NestedNonNullWalk walk, SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, int depth)
    {
        var asksMore = !SymbolEqualityComparer.IncludeNullability.Equals(source, target) && PartsAskMore(source, target, 0);
        if (!asksMore && !ReadsPastTheCheck(walk, target, depth))
        {
            return;
        }

        EmitDeepArrayGoal(walk, value, gamma, depth);
        // Where nothing but the depth asks, the walk ends where the reader's facts do (ReadsPastTheCheck).
        if (asksMore && depth > MaxNestedNonNullDepth)
        {
            RefuseUncheckedPart($"that the parts of {walk.What.Subject} are not null", walk.Loc,
                $"a '{Shown(source)}' is used as a '{Shown(target)}', whose parts are not null where the other's may be, and its parts nest more than {MaxNestedNonNullDepth.ToString(CultureInfo.InvariantCulture)} levels deep (a type that holds a value of itself has no last level)",
                "Fix: Build the value with the non-nullable type from the start, so there is nothing to convert, or keep the nullable type.");
            return;
        }

        source = AsItIsSeen(source, target);

        // A part is read only from a value that is not null.
        if (_types.TryGetNullTerm(value.Type, out var valueNull))
        {
            gamma = CombineAnd(gamma, $"(not (= {value.Term} {valueNull}))");
        }

        if (TryWalkNullablePayload(walk, value, source, target, gamma, depth) || TryWalkItems(walk, value, source, target, gamma, depth))
        {
            return;
        }

        if (IsSameTypeButForAnnotations(source, target) && _types.TryGetComposite(value.Type, out var composite) && composite is not null)
        {
            WalkNestedParts(walk, value, composite, source, target, gamma, depth);
            return;
        }

        RefuseUncheckedPart($"that the parts of {walk.What.Subject} are not null", walk.Loc,
            $"a '{Shown(source)}' is used as a '{Shown(target)}', whose parts are not null where the other's may be, and the parts of such a value are not followed",
            "Fix: Build the value with the non-nullable type from the start, so there is nothing to convert, or keep the nullable type.");
    }

    /// <summary>A value seen as its <c>Nullable&lt;T&gt;</c> payload (<c>(S)n</c> of an <c>S?</c>) has the payload's parts.</summary>
    private static ITypeSymbol AsItIsSeen(ITypeSymbol source, ITypeSymbol target) =>
        NullablePayload(source) is { } payload && NullablePayload(target) is null ? payload : source;

    /// <summary>The payload of a <c>Nullable&lt;T&gt;</c> (#319): it is read only when there is one, and has the parts of its own type.</summary>
    private bool TryWalkNullablePayload(NestedNonNullWalk walk, SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, int depth)
    {
        if (NullablePayload(target) is not { } targetPayload || !_types.TryGetNullableInfo(value.Type, out _, out var optId, out var inner))
        {
            return false;
        }

        var payload = new SmtTypedTerm($"(opt-val-{optId.ToString(CultureInfo.InvariantCulture)} {value.Term})", inner!);
        WalkNestedNonNull(walk, payload, NullablePayload(source) ?? source, targetPayload, CombineAnd(gamma, $"(not (= {value.Term} opt-none-{optId.ToString(CultureInfo.InvariantCulture)}))"), depth + 1);
        return true;
    }

    private static ITypeSymbol? NullablePayload(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable ? nullable.TypeArguments[0] : null;

    /// <summary>
    /// For a collection passed as itself or as an interface it implements (<c>IEnumerable&lt;Square&gt;</c>, which C#'s
    /// variance allows), the goals of <see cref="CheckNestedNonNull"/> for its items: the elements of a list, an array, a
    /// stack or a queue, the members of a set, and the keys and values of a dictionary, each with its own parts (#319).
    /// False when the value is not such a collection.
    /// </summary>
    private bool TryWalkItems(NestedNonNullWalk walk, SmtTypedTerm value, ITypeSymbol source, ITypeSymbol target, string gamma, int depth)
    {
        if (target is not INamedTypeSymbol targetNamed || SourceTypeArguments(source, targetNamed.OriginalDefinition) is not { IsDefault: false } sourceArguments ||
            sourceArguments.Length != targetNamed.TypeArguments.Length)
        {
            return false;
        }

        // A collection known through an interface (an ImmutableList<Square?> stored in an IReadOnlyList<Square?>) is still
        // that collection: its term has the collection's shape (#342).
        var shape = IsModelledCollection(source) ? source : value.Type;
        var binder = "__ver_nn_" + (++_quantifierCounter).ToString(CultureInfo.InvariantCulture);
        var v = value.Term;
        if (targetNamed.TypeArguments.Length == 1)
        {
            var sourceItem = sourceArguments[0];
            var targetItem = targetNamed.TypeArguments[0];
            NestedItems items;
            if (_types.TryGetSequenceInfo(shape, out _, out var seqId, out _))
            {
                items = new NestedItems(binder, "Int", $"(and (>= {binder} 0) (< {binder} (seq_count_{seqId.ToString(CultureInfo.InvariantCulture)} {v})))",
                    new SmtTypedTerm($"(select (seq_elems_{seqId.ToString(CultureInfo.InvariantCulture)} {v}) {binder})", sourceItem), targetItem, "every element");
            }
            else if (_types.TryGetStackQueueInfo(shape, out _, out var sqId, out _, out _))
            {
                items = new NestedItems(binder, "Int", $"(and (>= {binder} 0) (< {binder} (sq_count_{sqId.ToString(CultureInfo.InvariantCulture)} {v})))",
                    new SmtTypedTerm($"(select (sq_elems_{sqId.ToString(CultureInfo.InvariantCulture)} {v}) {binder})", sourceItem), targetItem, "every element");
            }
            else if (_types.TryGetSetInfo(shape, out _, out var setId, out var setItem))
            {
                items = new NestedItems(binder, _types.GetSort(setItem!), $"(select (set_has_{setId.ToString(CultureInfo.InvariantCulture)} {v}) {binder})",
                    new SmtTypedTerm(binder, sourceItem), targetItem, "every member");
            }
            else
            {
                return false;
            }

            WalkItems(walk, items, source, target, gamma, depth);
            return true;
        }

        if (targetNamed.TypeArguments.Length == 2 && _types.TryGetDictionaryInfo(shape, out _, out var dictId, out var keyType, out _))
        {
            var present = $"(select (map_has_{dictId.ToString(CultureInfo.InvariantCulture)} {v}) {binder})";
            var keySort = _types.GetSort(keyType!);
            WalkItems(walk, new NestedItems(binder, keySort, present, new SmtTypedTerm(binder, sourceArguments[0]), targetNamed.TypeArguments[0], "every key"),
                source, target, gamma, depth);
            WalkItems(walk, new NestedItems(binder, keySort, present, new SmtTypedTerm($"(select (map_data_{dictId.ToString(CultureInfo.InvariantCulture)} {v}) {binder})", sourceArguments[1]), targetNamed.TypeArguments[1], "every value"),
                source, target, gamma, depth);
            return true;
        }

        return false;
    }

    private bool IsModelledCollection(ITypeSymbol type) =>
        _types.TryGetSequenceInfo(type, out _, out _, out _) || _types.TryGetStackQueueInfo(type, out _, out _, out _, out _) ||
        _types.TryGetSetInfo(type, out _, out _, out _) || _types.TryGetDictionaryInfo(type, out _, out _, out _, out _);

    /// <summary>
    /// The goal that each of <paramref name="items"/> is not null where the target says so, and the goals of its parts,
    /// each quantified over the items under <paramref name="gamma"/>.
    /// </summary>
    private void WalkItems(NestedNonNullWalk walk, NestedItems items, ITypeSymbol source, ITypeSymbol target, string gamma, int depth)
    {
        string Quantified(string itemGamma, string goal) =>
            $"(forall (({items.Binder} {items.Sort})) (=> {CombineAnd(items.Items, itemGamma)} {goal}))";

        if ((items.Item.Type.NullableAnnotation != NullableAnnotation.NotAnnotated || IsPastTheCheck(walk, depth + 1)) && NestedPartGoal(items.Item, items.ItemTarget) is { } notNull)
        {
            walk.Emit(gamma, Quantified("true", notNull), items.Item.Type.NullableAnnotation == NullableAnnotation.NotAnnotated ? UncheckedTarget(walk, items.Name) : NestedTarget(walk.What, items.Name, source, target));
        }

        var outer = walk;
        var inner = new NestedNonNullWalk(walk.Loc, walk.What with { Subject = $"{items.Name} of {walk.What.Subject}" },
            (itemGamma, goal, what) => outer.Emit(gamma, Quantified(itemGamma, goal), what), walk.PartsDown, walk.Reach);
        WalkNestedNonNull(inner, items.Item, items.Item.Type, items.ItemTarget, "true", depth + 1);
    }

    /// <summary>
    /// The goals of <see cref="CheckNestedNonNull"/> for each slot of <paramref name="value"/>, and for the parts of each: the
    /// value's own slots (a tuple with other element names is a datatype of its own), read as the target's parts.
    /// </summary>
    private void WalkNestedParts(NestedNonNullWalk walk, SmtTypedTerm value, SmtCompositeInfo composite, ITypeSymbol source, ITypeSymbol target, string gamma, int depth)
    {
        for (var i = 0; i < composite.Fields.Count; i++)
        {
            var field = composite.Fields[i];
            if (PartType(target, field, i) is not { } targetPart || PartType(source, field, i) is not { } sourcePart)
            {
                // A slot the model makes up (a constrained type's Value) has the same type in both, unless the type is generic.
                if (target is INamedTypeSymbol { TypeArguments.Length: > 0 })
                {
                    RefuseUncheckedPart($"that the parts of {walk.What.Subject} are not null", walk.Loc,
                        $"a '{Shown(source)}' is used as a '{Shown(target)}', whose parts are not null where the other's may be, and the type of its part '{field.Name}' is not known",
                        "Fix: Build the value with the non-nullable type from the start, so there is nothing to convert, or keep the nullable type.");
                }

                continue;
            }

            var partGamma = ResultSlotGuard(composite, field, value, target) is { } guard ? CombineAnd(gamma, guard) : gamma;
            WalkNestedPart(walk, value, field, (source, target), (sourcePart, targetPart), partGamma, depth);
        }

        foreach (var c in composite.Cases)
        {
            WalkNestedNonNull(walk, CaseValue(value, c), c.Symbol, c.Symbol, CombineAnd(gamma, CaseTest(value, c)), depth + 1);
        }
    }

    /// <summary>The goals of <see cref="WalkNestedParts"/> for the slot <paramref name="field"/> of <paramref name="value"/>, and for its parts.</summary>
    private void WalkNestedPart(NestedNonNullWalk walk, SmtTypedTerm value, SmtFieldInfo field,
        (ITypeSymbol Source, ITypeSymbol Target) types, (ITypeSymbol Source, ITypeSymbol Target) partTypes, string partGamma, int depth)
    {
        var (source, target) = types;
        var (sourcePart, targetPart) = partTypes;
        var part = new SmtTypedTerm($"({field.AccessorName} {value.Term})", field.Type);
        // Nothing is assumed of a Result's Error, so it is checked only where the types differ.
        if (IsResultType(target) && string.Equals(field.Name, "Error", StringComparison.Ordinal)) walk = walk with { PartsDown = 0 };

        var mayBeNull = sourcePart.NullableAnnotation != NullableAnnotation.NotAnnotated;
        if ((mayBeNull || IsPastTheCheck(walk, depth + 1)) && NestedPartGoal(part, targetPart) is { } notNull)
        {
            walk.Emit(partGamma, notNull, mayBeNull ? NestedTarget(walk.What, field.Name, source, target) : UncheckedTarget(walk, field.Name));
        }

        WalkNestedNonNull(walk, part, sourcePart, targetPart, partGamma, depth + 1);
    }

    /// <summary>
    /// A <c>Result</c>'s <c>Value</c> is read only when it succeeded, and its <c>Error</c> only when it failed: the other
    /// is <see langword="default"/> whatever its type says.
    /// </summary>
    private static string? ResultSlotGuard(SmtCompositeInfo composite, SmtFieldInfo field, SmtTypedTerm value, ITypeSymbol target)
    {
        if (field.Member is not null || !IsResultType(target) || composite.Fields.FirstOrDefault(f => f.Name == "IsSuccess") is not { } isSuccess)
        {
            return null;
        }

        var succeeded = $"({isSuccess.AccessorName} {value.Term})";
        return field.Name switch
        {
            "Value" => succeeded,
            "Error" => $"(not {succeeded})",
            _ => null,
        };
    }

    private static bool IsResultType(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeArguments.Length: 2 } named &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal);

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

    /// <summary>A part its readers take as not null: one <see cref="IsCheckedNonNullPart"/>, or a value of a type parameter declared not nullable.</summary>
    private static bool IsAssumedNonNullPart(ITypeSymbol part) =>
        IsCheckedNonNullPart(part) || part is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated };

    /// <summary>
    /// Whether a value of type <paramref name="source"/> used as a <paramref name="target"/> has a part (a type argument,
    /// a tuple element, an array's element, the payload of a <c>Nullable&lt;T&gt;</c>, at any depth) that the target says
    /// is not null and the source does not (<see cref="IsAssumedNonNullPart"/>). A part the target only takes in (an
    /// <see langword="in"/> type parameter, as of <c>IComparer&lt;T&gt;</c>) is never read from the value. Where the
    /// source has no part that matches the target's (a cast from <see cref="object"/>), each part the target says is not
    /// null counts. The value itself is checked apart from its parts.
    /// </summary>
    internal static bool PartsAskMore(ITypeSymbol? source, ITypeSymbol target, int depth)
    {
        if (depth > MaxTypeArgumentDepth)
        {
            return true;
        }

        if (NullablePayload(target) is { } targetPayload)
        {
            return PartAsksMore(source is null ? null : NullablePayload(source) ?? source, targetPayload, depth);
        }

        if (source is not null && NullablePayload(source) is { } sourcePayload)
        {
            source = sourcePayload;
        }

        switch (target)
        {
            case IArrayTypeSymbol targetArray:
                return PartAsksMore((source as IArrayTypeSymbol)?.ElementType, targetArray.ElementType, depth);
            case INamedTypeSymbol named when AllTypeArguments(named) is { IsEmpty: false } targetArguments:
                return TypeArgumentsAskMore(source, named, targetArguments, depth);
            default:
                return false;
        }
    }

    /// <summary>
    /// The type arguments of <paramref name="named"/> in <see cref="PartsAskMore"/>, with those of the types it is nested
    /// in, which are parts too (<c>Outer&lt;Square&gt;.Inner</c>, #342).
    /// </summary>
    private static bool TypeArgumentsAskMore(ITypeSymbol? source, INamedTypeSymbol named, ImmutableArray<ITypeSymbol> targetArguments, int depth)
    {
        var sourceArguments = source is null ? default : SourceTypeArguments(source, named.OriginalDefinition);
        var known = !sourceArguments.IsDefault && sourceArguments.Length == targetArguments.Length;
        var parameters = AllTypeParameters(named.OriginalDefinition);
        for (var i = 0; i < targetArguments.Length; i++)
        {
            var takenInOnly = i < parameters.Length && parameters[i].Variance == VarianceKind.In;
            if (!takenInOnly && PartAsksMore(known ? sourceArguments[i] : null, targetArguments[i], depth))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A part of <see cref="PartsAskMore"/>: the target says it is not null and the source does not, or so of one of its own parts.</summary>
    private static bool PartAsksMore(ITypeSymbol? source, ITypeSymbol target, int depth) =>
        (IsAssumedNonNullPart(target) && source?.NullableAnnotation != NullableAnnotation.NotAnnotated) || PartsAskMore(source, target, depth + 1);

    /// <summary>The goal of <see cref="CheckNestedNonNull"/> for the part <paramref name="part"/> of <paramref name="outer"/>'s value.</summary>
    private static NonNullTarget NestedTarget(NonNullTarget outer, string part, ITypeSymbol source, ITypeSymbol target) =>
        outer with
        {
            What = $"'{part}' of {outer.Subject} must be non-null",
            Reason = $"The value is a '{Shown(source)}', which says '{part}' may be null, but it is used as a '{Shown(target)}', which says it is not, and code that reads it relies on that. Make sure '{part}' is not null, or keep the nullable type.",
        };

    /// <summary>
    /// The type arguments <paramref name="source"/> has as a <paramref name="definition"/>: its own when it is a
    /// construction of that type, or those of the base class or the interface of that type it derives from or implements.
    /// Default when it is none of these.
    /// </summary>
    internal static ImmutableArray<ITypeSymbol> SourceTypeArguments(ITypeSymbol source, INamedTypeSymbol definition)
    {
        for (var type = source as INamedTypeSymbol; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition))
            {
                return AllTypeArguments(type);
            }
        }

        var implemented = source.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, definition));
        ImmutableArray<ITypeSymbol> arguments = default;
        if (implemented is not null)
        {
            arguments = AllTypeArguments(implemented);
        }

        return arguments;
    }

    /// <summary>
    /// The type arguments of <paramref name="type"/> and of the types it is nested in, outermost first: each is a part of
    /// a value of the type (a member of <c>Outer&lt;T&gt;.Inner</c> can be a <c>T</c>).
    /// </summary>
    internal static ImmutableArray<ITypeSymbol> AllTypeArguments(INamedTypeSymbol type) =>
        type.ContainingType is { } outer ? AllTypeArguments(outer).AddRange(type.TypeArguments) : type.TypeArguments;

    /// <summary>The type parameters of <paramref name="definition"/> and of the types it is nested in, in the order of <see cref="AllTypeArguments"/>.</summary>
    private static ImmutableArray<ITypeParameterSymbol> AllTypeParameters(INamedTypeSymbol definition) =>
        definition.ContainingType is { } outer ? AllTypeParameters(outer).AddRange(definition.TypeParameters) : definition.TypeParameters;

    /// <summary>The type <paramref name="type"/> gives the slot <paramref name="field"/> (the <paramref name="index"/>th): a tuple element's, or its member's.</summary>
    private static ITypeSymbol? PartType(ITypeSymbol type, SmtFieldInfo field, int index)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            return index < tuple.TupleElements.Length ? tuple.TupleElements[index].Type : null;
        }

        if (field.Member is not { } member)
        {
            // The slots of a Result are its payloads (#319).
            return IsResultType(type) && type is INamedTypeSymbol result
                ? field.Name switch
                {
                    "Value" => result.TypeArguments[0],
                    "Error" => result.TypeArguments[1],
                    _ => field.Type,
                }
                : null;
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
    /// initializer or tuple it is an element of, or the parameter of an operator it is an operand of. Null otherwise, and for a value under a conversion that is being lowered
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
            _ => OperandTarget(parent, cur),
        };
    }

    /// <summary>
    /// An operand of a user-defined operator or conversion is an argument of it (#426), with no <see cref="IArgumentOperation"/>.
    /// A conversion C# makes with no operation (of a tuple element or a deconstructed part) is checked where it is
    /// lowered (<see cref="ConvertPartWithOperator"/>).
    /// </summary>
    private static NonNullTarget? OperandTarget(IOperation? parent, IOperation operand)
    {
        var (method, ordinal) = parent switch
        {
            IBinaryOperation binary => (binary.OperatorMethod, ReferenceEquals(binary.LeftOperand, operand) ? 0 : 1),
            ICompoundAssignmentOperation compound => (compound.OperatorMethod, ReferenceEquals(compound.Target, operand) ? 0 : 1),
            IUnaryOperation unary => (unary.OperatorMethod, 0),
            IIncrementOrDecrementOperation increment => (increment.OperatorMethod, 0),
            IConversionOperation conversion => (conversion.OperatorMethod, 0),
            _ => (null, 0),
        };
        // One the compiler wrote assumes nothing of its operands (a record's `==` takes them as they are).
        return method is not null && IsUserDeclared(method) && ordinal < method.Parameters.Length
            ? ArgumentTarget(method.Parameters[ordinal])
            : null;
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
        if (AllowsNull(parameter) && VerifiableSymbolHelpers.IsProved(member))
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
            $"The parameter '{parameter.Name}' of {callee} has the non-nullable type '{Shown(parameter.Type)}', and {callee} is proved as if it is not null. Pass a value that is not null on every path, or make the parameter nullable.")
        {
            // Asked of .NET's parameters too: more than a .NET member needs, and only past eight parts of nesting.
            Declared = parameter.OriginalDefinition.Type,
        };
    }

    private static NonNullTarget MemberTarget(ISymbol member)
    {
        var type = member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type;
        var name = $"'{member.ContainingType?.Name}.{member.Name}'";
        return new NonNullTarget(
            type,
            $"the value stored in {name}",
            $"The value stored in {name} must be non-null",
            $"{name} has the non-nullable type '{Shown(type)}', and every reader of it is proved as if it is not null. Store a value that is not null on every path, or make its type nullable.")
        {
            Declared = member.OriginalDefinition is IPropertySymbol declared ? declared.Type : ((IFieldSymbol)member.OriginalDefinition).Type,
        };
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
