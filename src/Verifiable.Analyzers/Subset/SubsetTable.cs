using System;
using System.Collections.Generic;

namespace Verifiable.Analyzers.Subset;

/// <summary>
/// The one definition of the C# subset Verifiable proves (#368): a row for each Roslyn <c>OperationKind</c>, syntax node
/// kind and <c>TypeKind</c>, and for each declaration shape. Keyed by name, because the compiler that runs the analyzer may
/// know kinds that the Roslyn it was built with does not. Nothing is supported by default: a kind with no row is outside,
/// and fails a test. Members of .NET are not here; <c>Bcl.BclManifest</c> lists them, and the gatekeeper asks it.
/// </summary>
internal static class SubsetTable
{
    private const string Vc001 = "VER001";
    private const string Vc002 = "VER002";
    private const string Vc004 = "VER004";
    private const string Vc005 = "VER005";
    private const string Vc006 = "VER006";
    private const string Vc101 = "VER101";

    private static readonly SubsetRow Always = new(SubsetClass.Supported, SubsetCondition.Always, "", "", "");
    private static readonly SubsetRow ByGatekeeper = new(SubsetClass.Supported, SubsetCondition.Gatekeeper, "", "", "");
    private static readonly SubsetRow NotYet = new(SubsetClass.Supported, SubsetCondition.NotYetChecked, "", "", "");
    private static readonly SubsetRow NotCSharp = new(SubsetClass.NotCSharp, SubsetCondition.Always, "", "", "");

    private static readonly SubsetRow Loop = new(SubsetClass.Supported, SubsetCondition.Measure,
        "nothing shows that it ends", "Add `Spec.Decreases(measure, \"why\");` at the top of the loop body: a non-negative `int` or `long` that goes down on every pass.", Vc101);

    private static readonly SubsetRow Recursion = new(SubsetClass.Supported, SubsetCondition.Measure,
        "nothing shows that the recursion ends", "Add `Spec.Decreases(measure, \"why\");` at the top of the method: a non-negative `int` or `long` over its parameters that is smaller at every recursive call.", Vc101);

    private static readonly SubsetRow Spread = Refused(Vc101, "a spread element enumerates its operand, which the prover does not model", "Write the items out, or keep the collection and combine it with a modelled member such as `AddRange`.");
    private static readonly SubsetRow EventAssignment = Refused(Vc101, "adding or removing an event handler runs the event's accessor", "Move the subscription to the shell, in code that is `[Unverifiable]`.");
    private static readonly SubsetRow NewOfTypeParameter = Refused(Vc101, "`new T()` runs a constructor chosen at run time", "Pass the value in as a parameter.");
    private static readonly SubsetRow SizeOf = Refused(Vc101, "`sizeof` is not modelled", "Write the number as a named constant.");
    private static readonly SubsetRow TypeOf = Refused(Vc101, "a `Type` value is not modelled", "Use a pattern on the value, or an enum that names the case.");
    private static readonly SubsetRow Utf8 = Refused(Vc101, "a UTF-8 string literal is not modelled", "Use a `string`, and encode it in the shell.");
    private static readonly SubsetRow Query = Refused(Vc101, "query syntax is not modelled", "Call the operators: `Where`, `Select`, `Any`, `All`, `Count`.");
    private static readonly SubsetRow Interpolation = new(SubsetClass.Supported, SubsetCondition.Constant,
        "an interpolated string is not modelled unless it is a constant", "Join the parts with `+`, and format a number with a modelled `ToString(CultureInfo.InvariantCulture)`.", Vc101);

    private static readonly SubsetRow Anonymous = Refused(Vc001, "an anonymous object is not modelled", "Declare a `readonly record struct`.");
    private static readonly SubsetRow Await = Refused(Vc005, "asynchronous code is not modelled", "Await in the shell, and pass the result to the verified method.");
    private static readonly SubsetRow Throws = Refused(Vc005, "verified code does not throw", "Return `Result<T, TError>`.");
    private static readonly SubsetRow TryCatch = Refused(Vc005, "exception handling is not in the subset", "Catch in the shell, and pass a `Result` to the verified method.");
    private static readonly SubsetRow Lock = Refused(Vc005, "verified code has no shared state to lock", "Keep the lock in the shell.");
    private static readonly SubsetRow Goto = Refused(Vc005, "`goto` is not allowed", "Use `if`, a loop or `return`.");
    private static readonly SubsetRow LocalFunction = Refused(Vc005, "a local function is not allowed", "Declare a method of the type.");
    private static readonly SubsetRow Dynamic = Refused(Vc006, "`dynamic` code is chosen at run time", "Use the static type.");
    private static readonly SubsetRow Delegate = Refused(Vc006, "a delegate is code the prover cannot see", "Pass an enum or a value that says what to do.");
    private static readonly SubsetRow Arrays = Refused(Vc002, "an array can change under the code that reads it", "Use `ImmutableArray<T>`.");
    private static readonly SubsetRow Unsafe = Refused(Vc001, "unsafe code is not modelled", "Keep it in `[Unverifiable]` code.");
    private static readonly SubsetRow ByReference = Refused(Vc001, "a `ref` makes a mutable alias", "Return the new value.");

    /// <summary>The operations of a method body.</summary>
    internal static readonly IReadOnlyDictionary<string, SubsetRow> Operations = Build(
        (Always, "Block VariableDeclarationGroup VariableDeclaration VariableDeclarator VariableInitializer ExpressionStatement " +
                 "Return YieldBreak Empty Literal LocalReference ParameterReference NameOf DefaultValue Discard " +
                 "MethodBody ConstructorBody Argument OmittedArgument ParameterInitializer"),
        (ByGatekeeper, "Invocation PropertyReference FieldReference ObjectCreation SimpleAssignment CompoundAssignment Increment Decrement " +
                       "Binary Unary TupleBinary InstanceReference FieldInitializer PropertyInitializer Branch"),
        (NotYet, "Switch SwitchCase CaseClause SwitchExpression SwitchExpressionArm YieldReturn Using UsingDeclaration Labeled Conditional " +
                 "Conversion Coalesce CoalesceAssignment ConditionalAccess ConditionalAccessInstance Tuple DeconstructionAssignment " +
                 "DeclarationExpression AnonymousFunction DelegateCreation IsPattern IsType ConstantPattern DeclarationPattern DiscardPattern " +
                 "NegatedPattern BinaryPattern TypePattern RelationalPattern RecursivePattern PropertySubpattern ListPattern SlicePattern " +
                 "With ObjectOrCollectionInitializer MemberInitializer CollectionExpression ImplicitIndexerReference Range Attribute " +
                 "InlineArrayAccess InterpolatedStringText Interpolation InterpolatedStringHandlerCreation InterpolatedStringAddition " +
                 "InterpolatedStringAppendLiteral InterpolatedStringAppendFormatted InterpolatedStringAppendInvalid " +
                 "InterpolatedStringHandlerArgumentPlaceholder"),
        (Loop, "Loop"),
        (Interpolation, "InterpolatedString"),
        (Spread, "Spread"),
        (EventAssignment, "EventAssignment"),
        (NewOfTypeParameter, "TypeParameterObjectCreation"),
        (SizeOf, "SizeOf"),
        (TypeOf, "TypeOf"),
        (Utf8, "Utf8String"),
        (Query, "TranslatedQuery"),
        (Anonymous, "AnonymousObjectCreation"),
        (Await, "Await"),
        (Throws, "Throw"),
        (TryCatch, "Try CatchClause"),
        (Lock, "Lock"),
        (LocalFunction, "LocalFunction"),
        (Dynamic, "DynamicObjectCreation DynamicMemberReference DynamicInvocation DynamicIndexerAccess CollectionElementInitializer"),
        (Delegate, "MethodReference EventReference"),
        (Arrays, "ArrayCreation ArrayElementReference ArrayInitializer"),
        (Unsafe, "AddressOf FunctionPointerInvocation"),
        (Refused(Vc101, "code with errors does not build", "Fix the compiler errors."), "Invalid"),
        (NotCSharp, "None Stop End RaiseEvent ReDim ReDimClause StaticLocalInitializationSemaphore Parenthesized " +
                    "FlowCapture FlowCaptureReference IsNull CaughtException FlowAnonymousFunction"));

    /// <summary>The syntax nodes of a method and of what declares it. Tokens and trivia have no rows.</summary>
    internal static readonly IReadOnlyDictionary<string, SubsetRow> Syntax = Build(
        (Always, "IdentifierName QualifiedName AliasQualifiedName PredefinedType NullableType ParameterList Parameter " +
                 "ArgumentList Argument NameColon Block ExpressionStatement LocalDeclarationStatement VariableDeclaration " +
                 "VariableDeclarator EqualsValueClause EmptyStatement ReturnStatement IfStatement ElseClause " +
                 "ParenthesizedExpression NumericLiteralExpression StringLiteralExpression CharacterLiteralExpression " +
                 "TrueLiteralExpression FalseLiteralExpression NullLiteralExpression DefaultLiteralExpression " +
                 "ArrowExpressionClause CompilationUnit UsingDirective NamespaceDeclaration FileScopedNamespaceDeclaration " +
                 "ExternAliasDirective NameEquals AttributeList Attribute AttributeArgumentList AttributeArgument " +
                 "AttributeTargetSpecifier"),
        (ByGatekeeper, "InvocationExpression SimpleMemberAccessExpression ObjectCreationExpression ImplicitObjectCreationExpression " +
                       "SimpleAssignmentExpression ThisExpression BaseExpression GenericName TypeArgumentList " +
                       "AddExpression SubtractExpression MultiplyExpression DivideExpression ModuloExpression " +
                       "LeftShiftExpression RightShiftExpression UnsignedRightShiftExpression LogicalOrExpression " +
                       "LogicalAndExpression BitwiseOrExpression BitwiseAndExpression ExclusiveOrExpression EqualsExpression " +
                       "NotEqualsExpression LessThanExpression LessThanOrEqualExpression GreaterThanExpression " +
                       "GreaterThanOrEqualExpression UnaryPlusExpression UnaryMinusExpression BitwiseNotExpression " +
                       "LogicalNotExpression PreIncrementExpression PreDecrementExpression PostIncrementExpression " +
                       "PostDecrementExpression AddAssignmentExpression SubtractAssignmentExpression " +
                       "MultiplyAssignmentExpression DivideAssignmentExpression ModuloAssignmentExpression " +
                       "AndAssignmentExpression ExclusiveOrAssignmentExpression OrAssignmentExpression " +
                       "LeftShiftAssignmentExpression RightShiftAssignmentExpression UnsignedRightShiftAssignmentExpression " +
                       "ClassDeclaration StructDeclaration RecordDeclaration RecordStructDeclaration InterfaceDeclaration " +
                       "EnumDeclaration EnumMemberDeclaration MethodDeclaration ConstructorDeclaration PropertyDeclaration " +
                       "FieldDeclaration IndexerDeclaration OperatorDeclaration ConversionOperatorDeclaration AccessorList " +
                       "GetAccessorDeclaration SetAccessorDeclaration InitAccessorDeclaration BracketedParameterList " +
                       "BreakStatement ContinueStatement"),
        (NotYet, "ConditionalExpression CoalesceExpression CoalesceAssignmentExpression ConditionalAccessExpression " +
                 "MemberBindingExpression ElementBindingExpression ElementAccessExpression BracketedArgumentList " +
                 "IndexExpression RangeExpression TupleExpression TupleType TupleElement DeclarationExpression " +
                 "SingleVariableDesignation DiscardDesignation ParenthesizedVariableDesignation SwitchStatement " +
                 "SwitchSection CaseSwitchLabel CasePatternSwitchLabel DefaultSwitchLabel WhenClause SwitchExpression " +
                 "SwitchExpressionArm IsExpression IsPatternExpression ConstantPattern DeclarationPattern DiscardPattern " +
                 "VarPattern NotPattern AndPattern OrPattern ParenthesizedPattern RelationalPattern RecursivePattern " +
                 "PositionalPatternClause PropertyPatternClause Subpattern TypePattern ListPattern SlicePattern " +
                 "ExpressionColon AsExpression CastExpression SimpleLambdaExpression ParenthesizedLambdaExpression " +
                 "AnonymousMethodExpression UsingStatement YieldReturnStatement YieldBreakStatement LabeledStatement " +
                 "CheckedStatement UncheckedStatement CheckedExpression UncheckedExpression DefaultExpression " +
                 "WithExpression WithInitializerExpression ObjectInitializerExpression CollectionInitializerExpression " +
                 "ComplexElementInitializerExpression CollectionExpression ExpressionElement " +
                 "SuppressNullableWarningExpression BaseConstructorInitializer ThisConstructorInitializer BaseList " +
                 "SimpleBaseType PrimaryConstructorBaseType TypeParameterList TypeParameter TypeParameterConstraintClause " +
                 "ConstructorConstraint ClassConstraint StructConstraint TypeConstraint DefaultConstraint " +
                 "AllowsConstraintClause RefStructConstraint ExplicitInterfaceSpecifier OmittedTypeArgument ScopedType " +
                 "FieldExpression ExtensionBlockDeclaration ExtensionMemberCref"),
        (Loop, "ForStatement ForEachStatement ForEachVariableStatement WhileStatement DoStatement"),
        (Interpolation, "InterpolatedStringExpression InterpolatedStringText Interpolation InterpolationAlignmentClause InterpolationFormatClause"),
        (Spread, "SpreadElement"),
        (SizeOf, "SizeOfExpression"),
        (TypeOf, "TypeOfExpression"),
        (Utf8, "Utf8StringLiteralExpression"),
        (Query, "QueryExpression QueryBody FromClause LetClause JoinClause JoinIntoClause WhereClause OrderByClause " +
                "AscendingOrdering DescendingOrdering SelectClause GroupClause QueryContinuation"),
        (Anonymous, "AnonymousObjectCreationExpression AnonymousObjectMemberDeclarator"),
        (Await, "AwaitExpression"),
        (Throws, "ThrowStatement ThrowExpression"),
        (TryCatch, "TryStatement CatchClause CatchDeclaration CatchFilterClause FinallyClause"),
        (Lock, "LockStatement"),
        (Goto, "GotoStatement GotoCaseStatement GotoDefaultStatement"),
        (LocalFunction, "LocalFunctionStatement GlobalStatement"),
        (Delegate, "DelegateDeclaration EventDeclaration EventFieldDeclaration AddAccessorDeclaration RemoveAccessorDeclaration"),
        (Arrays, "ArrayType ArrayRankSpecifier OmittedArraySizeExpression ArrayCreationExpression ImplicitArrayCreationExpression " +
                 "ArrayInitializerExpression StackAllocArrayCreationExpression ImplicitStackAllocArrayCreationExpression"),
        (Unsafe, "PointerType FunctionPointerType FunctionPointerParameterList FunctionPointerParameter FunctionPointerCallingConvention " +
                 "FunctionPointerUnmanagedCallingConventionList FunctionPointerUnmanagedCallingConvention UnsafeStatement " +
                 "FixedStatement PointerIndirectionExpression AddressOfExpression PointerMemberAccessExpression " +
                 "MakeRefExpression RefValueExpression RefTypeExpression ArgListExpression"),
        (ByReference, "RefType RefExpression"),
        (Refused(Vc101, "a finalizer runs when the runtime chooses", "Keep resources in the shell."), "DestructorDeclaration"),
        (NotYet, "IncompleteMember SkippedTokensTrivia UnknownAccessorDeclaration"),
        (NotCSharp, "None List InterpolatedSingleLineStringStartToken LoadDirectiveTrivia NameMemberCref " +
                    "QualifiedCref TypeCref IndexerMemberCref OperatorMemberCref ConversionOperatorMemberCref CrefParameterList " +
                    "CrefBracketedParameterList CrefParameter XmlElement XmlElementStartTag XmlElementEndTag XmlEmptyElement " +
                    "XmlName XmlPrefix XmlText XmlCDataSection XmlComment XmlProcessingInstruction XmlTextAttribute " +
                    "XmlCrefAttribute XmlNameAttribute"));

    /// <summary>The kinds of type a signature or an expression has.</summary>
    internal static readonly IReadOnlyDictionary<string, SubsetRow> Types = Build(
        (ByGatekeeper, "Class Struct Structure Enum Interface"),
        (NotYet, "TypeParameter Extension"),
        (Arrays, "Array"),
        (Delegate, "Delegate"),
        (Dynamic, "Dynamic"),
        (Unsafe, "Pointer FunctionPointer"),
        (NotCSharp, "Unknown Error Module Submission"));

    /// <summary>The shapes a declaration can have.</summary>
    internal static readonly IReadOnlyDictionary<string, SubsetRow> Declarations = Build(
        (ByGatekeeper, "StaticClass Record RecordStruct ReadOnlyStruct Enum Method ExtensionMethod GenericMethod ExpressionBodiedMethod " +
                       "GetOnlyProperty InitProperty ReadOnlyField ConstField"),
        (NotYet, "Interface Constructor StaticConstructor Operator ConversionOperator Indexer VirtualMethod PartialMethod"),
        (Refused(Vc001, "a class that can change can be changed through another reference", "Declare a `record` or a `readonly record struct`."), "MutableClass"),
        (Refused(Vc001, "a struct that is not `readonly` can change", "Declare it `readonly`."), "MutableStruct"),
        (Refused(Vc001, "a property with a setter is mutable state", "Use `init`, and `with` for a changed copy."), "SettableProperty"),
        (Refused(Vc001, "a field that is not `readonly` is mutable state", "Declare it `readonly`."), "MutableField"),
        (Refused(Vc004, "a mutable static field is shared state", "Pass the value in as a parameter."), "MutableStaticField"),
        (Refused(Vc001, "an event is a mutable delegate field", "Keep events in the shell."), "Event"),
        (Refused(Vc006, "an `extern` method has no code to prove", "Call it from the shell, or mark it `[PureAxiom]`."), "ExternMethod"),
        (Await, "AsyncMethod"),
        (ByReference, "RefOrOutParameter RefReturn"),
        (Unsafe, "UnsafeMember"));

    /// <summary>The row of a method that calls itself.</summary>
    internal static SubsetRow RecursiveMethod => Recursion;

    private static SubsetRow Refused(string id, string reason, string instead) =>
        new(SubsetClass.Refused, SubsetCondition.Always, reason, instead, id);

    private static Dictionary<string, SubsetRow> Build(params (SubsetRow Row, string Names)[] groups)
    {
        var rows = new Dictionary<string, SubsetRow>(StringComparer.Ordinal);
        foreach (var (row, names) in groups)
        {
            foreach (var name in names.Split([' '], StringSplitOptions.RemoveEmptyEntries))
            {
                rows.Add(name, row);
            }
        }

        return rows;
    }
}
