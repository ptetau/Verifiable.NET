using System;
using System.Collections.Generic;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The closed table of <see cref="UserCodeChannelTests"/>. A new <c>OperationKind</c>, or a new symbol-carrying property, has
/// no row and fails a test until somebody decides what it runs.
/// </summary>
public partial class UserCodeChannelTests
{
    private enum Handling
    {
        /// <summary>The program is proved when its callee is good, and not when the callee is unchecked or its Requires broken.</summary>
        Funnelled,

        /// <summary>The program is not proved even when its callee is good.</summary>
        Refused,

        /// <summary>No code of the program runs through this.</summary>
        NoUserCode,

        /// <summary>A false proof, open under an issue.</summary>
        Gap,
    }

    private sealed record Row(Handling Handling, string? ProgramName = null, string? Reason = null, int Issue = 0);

    private static Row Funnelled(string program) => new(Handling.Funnelled, program);

    private static Row Refused(string program) => new(Handling.Refused, program);

    private static Row None(string reason) => new(Handling.NoUserCode, Reason: reason);

    private static Row Open(int issue, string program) => new(Handling.Gap, program, Issue: issue);

    private const string Structure = "Holds other operations and calls nothing itself.";
    private const string Value = "Reads or makes a value without calling a member.";
    private const string Pattern = "Tests a value without calling a member; members of its subpatterns have rows of their own.";
    private const string VisualBasic = "Roslyn makes it for Visual Basic only.";
    private const string FlowGraph = "Only in a control flow graph, standing for an operation that has its own row.";
    private const string Local = "Names a local that the pattern declares.";

    private static readonly Dictionary<string, Row> Kinds = new(StringComparer.Ordinal)
    {
        ["None"] = None("Syntax Roslyn gives no operation; the channels known to have none are rows of their own."),
        ["Invalid"] = None("Code that does not compile."),
        ["Block"] = None(Structure),
        ["VariableDeclarationGroup"] = None(Structure),
        ["Switch"] = None(Structure),
        ["Loop"] = Funnelled("foreach"),
        ["Labeled"] = None(Structure),
        ["Branch"] = None(Structure),
        ["Empty"] = None(Structure),
        ["Return"] = None(Structure),
        ["YieldBreak"] = None("Ends an iterator; the call of the iterator is an Invocation."),
        ["Lock"] = None("Enters a monitor or System.Threading.Lock, both of .NET."),
        ["Try"] = None(Structure),
        ["Using"] = Funnelled("using"),
        ["YieldReturn"] = Funnelled("iterator"),
        ["ExpressionStatement"] = None(Structure),
        ["LocalFunction"] = Refused("local-function"),
        ["Stop"] = None(VisualBasic),
        ["End"] = None(VisualBasic),
        ["RaiseEvent"] = None(VisualBasic),
        ["Literal"] = None(Value),
        ["Conversion"] = Funnelled("implicit-conversion"),
        ["Invocation"] = Funnelled("call"),
        ["ArrayElementReference"] = None(Value),
        ["LocalReference"] = None(Value),
        ["ParameterReference"] = None(Value),
        ["FieldReference"] = Funnelled("static-field-initializer"),
        ["MethodReference"] = Refused("delegate"),
        ["PropertyReference"] = Funnelled("getter"),
        ["EventReference"] = Refused("event-raise"),
        ["Unary"] = Funnelled("unary"),
        ["Binary"] = Funnelled("binary"),
        ["Conditional"] = Funnelled("truth-operator"),
        ["Coalesce"] = Refused("coalesce-conversion"),
        ["AnonymousFunction"] = Funnelled("linq-lambda"),
        ["ObjectCreation"] = Funnelled("new"),
        ["TypeParameterObjectCreation"] = Refused("generic-new"),
        ["ArrayCreation"] = None(Value),
        ["InstanceReference"] = None(Value),
        ["IsType"] = None(Pattern),
        ["Await"] = Refused("await"),
        ["SimpleAssignment"] = Funnelled("init"),
        ["CompoundAssignment"] = Funnelled("compound-operator"),
        ["Parenthesized"] = None(VisualBasic),
        ["EventAssignment"] = Refused("event-add"),
        ["ConditionalAccess"] = None(Structure),
        ["ConditionalAccessInstance"] = None(Value),
        ["InterpolatedString"] = Refused("interpolation"),
        ["AnonymousObjectCreation"] = None("The anonymous type and its members are written by the compiler."),
        ["ObjectOrCollectionInitializer"] = Funnelled("collection-initializer"),
        ["MemberInitializer"] = Funnelled("init"),
        ["CollectionElementInitializer"] = None("Obsolete: C# gives an Invocation of Add."),
        ["NameOf"] = None(Value),
        ["Tuple"] = None(Value),
        ["DynamicObjectCreation"] = Refused("dynamic"),
        ["DynamicMemberReference"] = Refused("dynamic"),
        ["DynamicInvocation"] = Refused("dynamic"),
        ["DynamicIndexerAccess"] = Refused("dynamic"),
        ["TranslatedQuery"] = Refused("query"),
        ["DelegateCreation"] = Refused("delegate"),
        ["DefaultValue"] = None(Value),
        ["TypeOf"] = None(Value),
        ["SizeOf"] = None(Value),
        ["AddressOf"] = None(Value),
        ["IsPattern"] = None(Pattern),
        ["Increment"] = Funnelled("increment-operator"),
        ["Throw"] = None("Throws a value; creating the value is an ObjectCreation."),
        ["Decrement"] = Funnelled("decrement-operator"),
        ["DeconstructionAssignment"] = Refused("deconstruct"),
        ["DeclarationExpression"] = None(Structure),
        ["OmittedArgument"] = None(VisualBasic),
        ["FieldInitializer"] = Refused("instance-field-initializer"),
        ["VariableInitializer"] = None(Structure),
        ["PropertyInitializer"] = Refused("property-initializer"),
        ["ParameterInitializer"] = None("A default value is a constant."),
        ["ArrayInitializer"] = None(Structure),
        ["VariableDeclarator"] = None(Structure),
        ["VariableDeclaration"] = None(Structure),
        ["Argument"] = None("Its value and any conversion are operations of their own."),
        ["CatchClause"] = None(Structure),
        ["SwitchCase"] = None(Structure),
        ["CaseClause"] = None(Pattern),
        ["InterpolatedStringText"] = None(Value),
        ["Interpolation"] = Refused("interpolation"),
        ["ConstantPattern"] = None(Pattern),
        ["DeclarationPattern"] = None(Pattern),
        ["TupleBinaryOperator"] = Refused("tuple-equality"),
        ["MethodBodyOperation"] = None(Structure),
        ["ConstructorBodyOperation"] = Funnelled("implicit-base-ctor"),
        ["Discard"] = None(Value),
        ["FlowCapture"] = None(FlowGraph),
        ["FlowCaptureReference"] = None(FlowGraph),
        ["IsNull"] = None(FlowGraph),
        ["CaughtException"] = None(FlowGraph),
        ["StaticLocalInitializationSemaphore"] = None(VisualBasic),
        ["FlowAnonymousFunction"] = None(FlowGraph),
        ["CoalesceAssignment"] = None("Its property accessors are PropertyReference operations."),
        ["Range"] = None("Makes a System.Range."),
        ["ReDim"] = None(VisualBasic),
        ["ReDimClause"] = None(VisualBasic),
        ["RecursivePattern"] = Refused("positional-pattern"),
        ["DiscardPattern"] = None(Pattern),
        ["SwitchExpression"] = None(Structure),
        ["SwitchExpressionArm"] = None(Structure),
        ["PropertySubpattern"] = Funnelled("property-pattern"),
        ["UsingDeclaration"] = Funnelled("using-declaration"),
        ["NegatedPattern"] = None(Pattern),
        ["BinaryPattern"] = None(Pattern),
        ["TypePattern"] = None(Pattern),
        ["RelationalPattern"] = None(Pattern),
        ["With"] = Funnelled("with-init"),
        ["InterpolatedStringHandlerCreation"] = Funnelled("interpolation-handler"),
        ["InterpolatedStringAddition"] = Funnelled("interpolation-handler"),
        ["InterpolatedStringAppendLiteral"] = Funnelled("interpolation-handler"),
        ["InterpolatedStringAppendFormatted"] = Funnelled("interpolation-handler"),
        ["InterpolatedStringAppendInvalid"] = None("Code that does not compile."),
        ["InterpolatedStringHandlerArgumentPlaceholder"] = None(Value),
        ["FunctionPointerInvocation"] = None("Needs unsafe code, which the harness does not compile; not probed."),
        ["ListPattern"] = Refused("list-pattern"),
        ["SlicePattern"] = Refused("slice-pattern"),
        ["ImplicitIndexerReference"] = Refused("implicit-indexer"),
        ["Utf8String"] = None(Value),
        ["Attribute"] = None("An attribute's constructor runs only when reflection reads it."),
        ["InlineArrayAccess"] = None(Value),
        ["CollectionExpression"] = Refused("collection-builder"),
        ["Spread"] = Refused("spread"),
    };

    private static readonly Dictionary<string, Row> Properties = new(StringComparer.Ordinal)
    {
        ["IAnonymousFunctionOperation.Symbol"] = Funnelled("linq-lambda"),
        ["IArgumentOperation.InConversion"] = None(VisualBasic),
        ["IArgumentOperation.OutConversion"] = None(VisualBasic),
        ["IBinaryOperation.OperatorMethod"] = Funnelled("equality"),
        ["ICoalesceOperation.ValueConversion"] = Refused("coalesce-conversion"),
        ["ICollectionElementInitializerOperation.AddMethod"] = None("Obsolete: C# gives an Invocation of Add."),
        ["ICollectionExpressionOperation.ConstructMethod"] = Refused("collection-builder"),
        ["ICompoundAssignmentOperation.InConversion"] = Refused("compound-conversion"),
        ["ICompoundAssignmentOperation.OperatorMethod"] = Funnelled("compound-operator"),
        ["ICompoundAssignmentOperation.OutConversion"] = Refused("compound-conversion"),
        ["IConversionOperation.Conversion"] = Funnelled("explicit-conversion"),
        ["IConversionOperation.OperatorMethod"] = Funnelled("implicit-conversion"),
        ["IDeclarationPatternOperation.DeclaredSymbol"] = None(Local),
        ["IEventReferenceOperation.Event"] = Refused("event-raise"),
        ["IFlowAnonymousFunctionOperation.Symbol"] = None(FlowGraph),
        ["IImplicitIndexerReferenceOperation.IndexerSymbol"] = Refused("implicit-indexer"),
        ["IImplicitIndexerReferenceOperation.LengthSymbol"] = Refused("implicit-slice"),
        ["IIncrementOrDecrementOperation.OperatorMethod"] = Funnelled("increment-operator"),
        ["IInvocationOperation.TargetMethod"] = Funnelled("call"),
        ["IListPatternOperation.DeclaredSymbol"] = None(Local),
        ["IListPatternOperation.IndexerSymbol"] = Refused("list-pattern"),
        ["IListPatternOperation.LengthSymbol"] = Refused("list-pattern"),
        ["ILocalFunctionOperation.Symbol"] = Refused("local-function"),
        ["IMemberReferenceOperation.Member"] = Funnelled("indexer"),
        ["IMethodReferenceOperation.Method"] = Refused("delegate"),
        ["IObjectCreationOperation.Constructor"] = Funnelled("new"),
        ["IPropertyReferenceOperation.Property"] = Funnelled("getter"),
        ["IRangeOperation.Method"] = None("A constructor or factory of System.Range."),
        ["IRecursivePatternOperation.DeclaredSymbol"] = None(Local),
        ["IRecursivePatternOperation.DeconstructSymbol"] = Refused("positional-pattern"),
        ["ISlicePatternOperation.SliceSymbol"] = Refused("slice-pattern"),
        ["ISpreadOperation.ElementConversion"] = Refused("spread"),
        ["IUnaryOperation.OperatorMethod"] = Funnelled("unary"),
        ["IWithOperation.CloneMethod"] = Refused("virtual-init"),
    };

    /// <summary>What no one kind or property names: code that runs with no operation, and cases of one kind.</summary>
    private static readonly Dictionary<string, Row> Channels = new(StringComparer.Ordinal)
    {
        ["static constructor"] = Funnelled("static-constructor"),
        ["static field initializer"] = Funnelled("static-field-initializer"),
        ["instance field initializer"] = Refused("instance-field-initializer"),
        ["event initializer"] = Refused("event-initializer"),
        ["module initializer"] = Open(420, "module-initializer"),
        ["finalizer"] = Open(330, "finalizer"),
        ["implicit base constructor"] = Funnelled("implicit-base-ctor"),
        ["compiler-written constructor"] = Funnelled("implicit-ctor"),
        ["this(...)"] = Refused("this-ctor"),
        ["base(...)"] = Refused("base-ctor"),
        ["record Equals of a member"] = Refused("record-equality"),
        ["record GetHashCode of a member"] = Funnelled("record-hash"),
        ["record GetHashCode of a member, Requires"] = Open(330, "record-hash-requires"),
        ["record ToString of a member"] = Funnelled("record-to-string"),
        ["record ToString of a member, Requires"] = Open(330, "record-to-string-requires"),
        ["record ToString of a getter"] = Funnelled("record-printed-getter"),
        ["record ToString of a getter, Requires"] = Open(330, "record-printed-getter-requires"),
        ["Equals run by a .NET set"] = Refused("collection-equality"),
        ["GetHashCode run by a .NET set"] = Refused("collection-hash"),
        ["Equals run by Contains"] = Refused("collection-contains"),
        ["Equals run by tuple Equals"] = Refused("tuple-equals-member"),
        ["CompareTo run by a sorted set"] = Refused("collection-compare"),
        ["CompareTo run by Max"] = Refused("max-compare"),
        ["ToString in +"] = Funnelled("to-string"),
        ["tuple element conversion"] = Funnelled("tuple-conversion"),
        ["deconstruction conversion"] = Funnelled("deconstruction-conversion"),
        ["copy constructor"] = Refused("copy-constructor"),
        ["lambda held as a delegate"] = Refused("lambda"),
        ["virtual getter"] = Refused("virtual-getter"),
        ["default interface member"] = Refused("default-interface"),
        ["recursion through a field initializer"] = Refused("new-recursion"),
        ["recursion through a constructor"] = Refused("ctor-recursion"),
        ["recursion through an operator"] = Refused("operator-recursion"),
        ["recursion through Dispose"] = Refused("finally-recursion"),
        ["recursion through an init accessor"] = Open(330, "init-recursion"),
        ["null argument of a call"] = Refused("call-argument"),
        ["null argument of a tuple element conversion"] = Refused("tuple-conversion-argument"),
        ["null argument of an operator"] = Open(426, "operator-argument"),
        ["null argument of a conversion"] = Open(426, "conversion-argument"),
    };
}
