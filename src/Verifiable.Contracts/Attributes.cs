using System;

namespace Verifiable.Contracts;

/// <summary>
/// Marks an assembly, type, enum, or method as a hermetically sealed Verifiable Cage enforced with compile-time errors.
/// When applied to a non-<see cref="FlagsAttribute"/> enum, constrains SMT verification to declared enum members.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Enum)]
public sealed class VerifiableAttribute : Attribute;

/// <summary>
/// Opts a specific type or method out of an enclosing assembly- or type-level <see cref="VerifiableAttribute"/> or <see cref="VerifiableCandidateAttribute"/> scope.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method)]
public sealed class UnverifiableAttribute : Attribute;

/// <summary>
/// Marks an assembly, type, or method as an incremental migration target; gatekeeper violations emit warnings instead of errors.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method)]
public sealed class VerifiableCandidateAttribute : Attribute;

/// <summary>
/// Marks a parameterless <see langword="bool"/> instance method or property as a type invariant
/// proved by Z3 and evaluated at <see cref="InboundPortAttribute"/> gates.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
public sealed class InvariantAttribute(string? description = null) : Attribute
{
    /// <summary>
    /// Gets an optional human-readable explanation of the spirit of this invariant.
    /// </summary>
    public string? Description { get; } = description;

    /// <summary>
    /// Gets or sets the ID of the spec clause this rule came from (for example <c>"C1"</c>). It does not change any proof;
    /// the build uses it to report which clauses have code.
    /// </summary>
    public string? Clause { get; init; }
}

/// <summary>
/// Links a type, property, field or record parameter to a spec clause (for example <c>[Clause("L1")]</c>). A definition
/// clause such as "Every loan has a book and a member" maps to a record's fields, not to a contract; this attribute
/// carries that link. It counts as coverage for the clause, never changes a proof, and is part of the contract lock.
/// The ID must be a clause ID: <see cref="Spec.Technical"/> (the technical-contract marker) is an error here.
/// </summary>
/// <param name="id">The clause ID, a constant string without whitespace.</param>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum |
    AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter,
    AllowMultiple = true,
    Inherited = false)]
public sealed class ClauseAttribute(string id) : Attribute
{
    /// <summary>Gets the ID of the spec clause.</summary>
    public string Id { get; } = id;
}

/// <summary>
/// Marks a value type as a linear obligation token that must be passed to a <see cref="ConsumesObligationAttribute"/> sink on every control-flow path.
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class MustConsumeAttribute : Attribute;

/// <summary>
/// Marks a method as a linear obligation sink that discharges any <see cref="MustConsumeAttribute"/> arguments passed to it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConsumesObligationAttribute : Attribute;

/// <summary>
/// Triggers source generation of raw DTOs, invariant gates, and safe port wrappers for an I/O boundary method.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class InboundPortAttribute : Attribute;

/// <summary>
/// Marks a proof-only specification member. Ghost fields and properties are excluded from generated raw I/O DTOs.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method)]
public sealed class GhostAttribute : Attribute;

/// <summary>
/// Marks a trusted BCL wrapper or generator intrinsic whose contracts are assumed without analyzing its body.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PureAxiomAttribute : Attribute;

/// <summary>
/// Requires that <c>int</c> and <c>long</c> arithmetic in the annotated scope never overflows. This is the default for
/// <c>[Verifiable]</c> code; the attribute restores it inside an <see cref="UncheckedArithmeticAttribute"/> scope.
/// </summary>
/// <remarks>
/// The prover models <c>int</c> and <c>long</c> as 32- and 64-bit values and proves that every <c>+</c>, <c>-</c>,
/// <c>*</c> and unary <c>-</c> stays in range. Code inside an explicit <c>unchecked(...)</c> expression or
/// <c>unchecked { }</c> block may wrap around instead, and is modelled as wrapping.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method)]
public sealed class CheckedArithmeticAttribute : Attribute;

/// <summary>
/// Lets <c>int</c> and <c>long</c> arithmetic in the annotated scope wrap around, as C# does by default.
/// </summary>
/// <remarks>
/// The prover still models <c>int</c> and <c>long</c> as 32- and 64-bit values, so wrap-around is taken into account
/// and proofs stay sound; it just does not require that overflow never happens. Arithmetic in a C# <c>checked</c>
/// context still must not overflow, because there it throws. The nearest of this attribute and
/// <see cref="CheckedArithmeticAttribute"/> (method, then enclosing types, then assembly) wins.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method)]
public sealed class UncheckedArithmeticAttribute : Attribute;

/// <summary>
/// Marks a <c>readonly partial record struct</c> declaring <c>public static bool IsValid(TUnderlying value)</c>
/// for constrained type alias generation by <c>Verifiable.Generators</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class TypeAliasAttribute<TUnderlying>(string? description = null) : Attribute
{
    /// <summary>
    /// Gets an optional human-readable explanation of why values of this type are constrained.
    /// </summary>
    public string? Description { get; } = description;

    /// <summary>
    /// Gets or sets the ID of the spec clause this rule came from (for example <c>"C1"</c>). It does not change any proof;
    /// the build uses it to report which clauses have code.
    /// </summary>
    public string? Clause { get; init; }
}

/// <summary>
/// Marks a <c>readonly partial record struct</c> declaring <c>public static bool IsValid(TUnderlying value)</c>
/// for refinement type expansion by <c>Verifiable.Generators</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class RefinedAttribute<TUnderlying>(string? description = null) : Attribute
{
    /// <summary>
    /// Gets an optional human-readable explanation of why values of this type are constrained.
    /// </summary>
    public string? Description { get; } = description;

    /// <summary>
    /// Gets or sets the ID of the spec clause this rule came from (for example <c>"C1"</c>). It does not change any proof;
    /// the build uses it to report which clauses have code.
    /// </summary>
    public string? Clause { get; init; }
}

/// <summary>
/// Triggers source generation of a verified 1:1 field/property projection mapping to <see cref="TargetType"/>
/// (or to the annotated <c>static partial</c> method's return type when omitted).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method, AllowMultiple = true)]
public sealed class MapToAttribute : Attribute
{
    /// <summary>
    /// Initializes a <see cref="MapToAttribute"/> for a <c>static partial</c> projection method whose target type is inferred from its return type.
    /// </summary>
    public MapToAttribute()
    {
    }

    /// <summary>
    /// Initializes a <see cref="MapToAttribute"/> targeting <paramref name="targetType"/>.
    /// </summary>
    /// <param name="targetType">The target record, struct, or DTO class to project into.</param>
    public MapToAttribute(Type targetType)
    {
        TargetType = targetType;
    }

    /// <summary>
    /// Gets the target type to map to, or <see langword="null"/> when inferred from an annotated <c>static partial</c> method's return type.
    /// </summary>
    public Type? TargetType { get; }

    /// <summary>
    /// Gets or sets an optional generated method name when applied to a type (defaults to <c>To&lt;TargetTypeName&gt;</c>).
    /// </summary>
    public string? MethodName { get; set; }
}

/// <summary>
/// Marks an <c>ImmutableArray&lt;T&gt;</c> parameter, property, field, or return value as guaranteed non-default
/// (<c>!value.IsDefault</c>). Inside <c>[Verifiable]</c> scopes, Z3 assumes incoming values are initialized
/// and verifies that call sites, constructors, and returns never supply <c>default(ImmutableArray&lt;T&gt;)</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.ReturnValue)]
public sealed class NonDefaultAttribute : Attribute;

/// <summary>
/// Stores compiler-generated contract metadata for an externally accessible verified member so referencing
/// compilations can prove helper predicates, preconditions, postconditions, invariants, and type aliases across assembly boundaries.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class VerifiableContractMetadataAttribute(
    string memberId,
    string kind,
    string expression,
    string? description = null) : Attribute
{
    /// <summary>
    /// Gets the Roslyn documentation comment ID (for example <c>M:Sample.Bounds.IsValid(System.Decimal)</c>) of the exported member.
    /// </summary>
    public string MemberId { get; } = memberId;

    /// <summary>
    /// Gets the contract metadata kind: <c>"Body"</c>, <c>"Requires"</c>, <c>"Ensures"</c>, <c>"Invariant"</c>,
    /// <c>"IsValid"</c>, or (see <see cref="Field"/>) <c>"Construct"</c>, <c>"Equality"</c>, <c>"Copy"</c> or
    /// <c>"Deconstruct"</c>.
    /// </summary>
    public string Kind { get; } = kind;

    /// <summary>
    /// Gets the canonical self-contained C# expression using fully-qualified <c>global::</c> symbol references.
    /// </summary>
    public string Expression { get; } = expression;

    /// <summary>
    /// Gets an optional plain-English explanation (<c>because</c> or invariant/type-alias description).
    /// </summary>
    public string? Description { get; } = description;

    /// <summary>
    /// Gets the same contract as <see cref="Expression"/> in the <c>verifiable-contracts/1</c> expression-tree format
    /// (compact JSON; see docs/manual.md "Contract export"), so tools outside C# can read it. It is built by the
    /// same code as <c>verifiable-query export</c>. The prover reads <see cref="Expression"/>, not this.
    /// </summary>
    public string? ExprTree { get; init; }

    /// <summary>
    /// Set when this entry stands for a contract that could not be exported (it uses a private helper, for example):
    /// says which one and why. For a precondition (of a method, constructor or accessor) the entry is a
    /// <c>Requires</c> of <c>false</c>, so no caller in another assembly can be proved against it. For a type rule it
    /// is an <c>IsValid</c> or <c>Invariant</c> entry keyed on the type (<c>T:...</c>), and for a computed property's
    /// value a <c>Body</c> entry whose expression compiles nowhere. An analyzer that reads this property refuses the
    /// call, the construction of the type, or the read with the reason.
    /// </summary>
    public string? NotExported { get; init; }

    /// <summary>
    /// For a <c>Construct</c> entry, keyed on a constructor (<c>M:...#ctor(...)</c>): the stored member (field or
    /// auto-property) whose value after that constructor is <see cref="Expression"/>, written over the constructor's
    /// parameters. A constructor has one entry for each stored member it is known to set; a member without one is
    /// unknown to other assemblies. For an <c>Equality</c> or <c>Copy</c> entry, keyed on a record type: the stored
    /// members, comma-separated, that its compiler-written <c>Equals</c> compares or its compiler-written copy copies.
    /// For a <c>Deconstruct</c> entry, keyed on a record type: the parameters of its compiler-written <c>Deconstruct</c>,
    /// comma-separated and in order, each the positional property of the same name. The generator computes these from source; an analyzer that does not know these kinds ignores them.
    /// </summary>
    public string? Field { get; init; }

    /// <summary>
    /// The arithmetic mode <see cref="Expression"/> was written in, when it is not the default (integer arithmetic must
    /// not overflow): <c>"Unchecked"</c> in <see cref="UncheckedArithmeticAttribute"/> code, where it wraps around, and
    /// <c>"Checked"</c> when the assembly is built with overflow checks on, where it throws. An analyzer reads the
    /// expression in this mode, whatever the mode of the code that uses it.
    /// </summary>
    public string? Arithmetic { get; init; }
}

/// <summary>
/// Declares the date a version of a rule takes effect (requirement R6). Methods in one static partial
/// class that share <see cref="Rule"/> are versions of the same rule: each is an ordinary method, proved
/// on its own, and a generated dispatcher <c>Rule(DateOnly asOf, ...)</c> calls the version in force on
/// <c>asOf</c>. The build fails if two versions share a date or their signatures differ.
/// </summary>
/// <param name="date">The first day the version applies, as <c>yyyy-MM-dd</c>.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class EffectiveFromAttribute(string date) : Attribute
{
    /// <summary>
    /// Gets the first day the version applies, as <c>yyyy-MM-dd</c>.
    /// </summary>
    public string Date { get; } = date;

    /// <summary>
    /// Gets or sets the name of the rule this method is a version of, and of the generated dispatcher.
    /// </summary>
    public string Rule { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the ID of the spec clause this version comes from.
    /// </summary>
    public string? Clause { get; set; }
}

/// <summary>
/// Marks a mapping from old types to a new one (requirement R8), such as splitting a type or merging two.
/// The method must be static, verified, and return a value for every input (no nullable or <c>Result</c>
/// return), so the prover shows that every valid old value maps to a value that keeps every new invariant.
/// A field of an old type that the mapping does not read must be named in <see cref="Drops"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class MigrationAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the old fields the mapping deliberately drops, as <c>"Field"</c> or <c>"parameter.Field"</c>.
    /// </summary>
    public string[] Drops { get; set; } = [];

    /// <summary>
    /// Gets or sets the ID of the spec clause this migration comes from.
    /// </summary>
    public string? Clause { get; set; }
}

/// <summary>
/// Declares the effects a domain can ask the outer shell to perform (requirement R10), as the methods of
/// a partial interface: <c>[Effects] public partial interface IBookingEffects { void SendConfirmation(string email); }</c>.
/// A generator turns it into a closed union of effect values (<c>BookingEffect.SendConfirmation</c>) that
/// pure code returns, and a <c>Handle</c> dispatcher. The shell implements the interface, so an unhandled
/// effect is a compile error.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
public sealed class EffectsAttribute : Attribute;

/// <summary>
/// One row of a dated value table (requirement R6): the value in force from <paramref name="from"/>
/// (<c>yyyy-MM-dd</c>, inclusive), until the next row starts or until <see cref="To"/>. Put the rows on a
/// <c>static partial class</c>; a generator adds <c>For(DateOnly date)</c>, whose contracts give the value
/// for each range, and the build fails on a gap (VER204) or an overlap (VER205) between ranges.
/// The value's type is the literal's (<c>int</c>, <c>long</c>, <c>double</c>, <c>bool</c>, <c>string</c>);
/// use <see cref="ValueTableAttribute{T}"/> for another, such as <c>decimal</c>.
/// </summary>
/// <param name="from">The first day the value applies, as <c>yyyy-MM-dd</c>.</param>
/// <param name="value">The value.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ValueTableAttribute(string from, object value) : Attribute
{
    /// <summary>Gets the first day the value applies.</summary>
    public string From { get; } = from;

    /// <summary>Gets the value.</summary>
    public object Value { get; } = value;

    /// <summary>Gets or sets the last day the value applies (inclusive), when it does not run until the next row.</summary>
    public string? To { get; set; }

    /// <summary>Gets or sets the ID of the spec clause this row comes from.</summary>
    public string? Clause { get; set; }
}

/// <summary>
/// A row of a dated value table whose values are of type <typeparamref name="T"/>, e.g.
/// <c>[ValueTable&lt;decimal&gt;("2026-01-01", 99.5)]</c>. See <see cref="ValueTableAttribute"/>.
/// </summary>
/// <typeparam name="T">The value type: <c>int</c>, <c>long</c>, <c>decimal</c>, <c>double</c>, <c>bool</c> or <c>string</c>.</typeparam>
/// <param name="from">The first day the value applies, as <c>yyyy-MM-dd</c>.</param>
/// <param name="value">The value, converted to <typeparamref name="T"/>.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ValueTableAttribute<T>(string from, object value) : Attribute
{
    /// <summary>Gets the first day the value applies.</summary>
    public string From { get; } = from;

    /// <summary>Gets the value.</summary>
    public object Value { get; } = value;

    /// <summary>Gets or sets the last day the value applies (inclusive), when it does not run until the next row.</summary>
    public string? To { get; set; }

    /// <summary>Gets or sets the ID of the spec clause this row comes from.</summary>
    public string? Clause { get; set; }
}

/// <summary>
/// Records that more than one result is acceptable for a method, so the one-answer check
/// (<c>verifiable-query one-answer</c>, build option <c>VerifiableRequireOneAnswer</c>) does not treat its open contract as a gap.
/// Use it only where the spec really allows several answers; otherwise strengthen the contract.
/// </summary>
/// <param name="reason">Why any valid result is acceptable.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AnyValidResultAttribute(string reason) : Attribute
{
    /// <summary>Gets why any valid result is acceptable.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Trusts by hand a module initializer that the project cannot edit, such as one a source generator or a package adds.
/// The runtime runs a module initializer with no call, so in a project with <c>[Verifiable]</c> code one that is neither
/// <c>[Verifiable]</c> nor trusted is an error. Mark code you can edit with <see cref="PureAxiomAttribute"/> instead.
/// </summary>
/// <param name="method">The method, as <c>Namespace.Type.Method</c>.</param>
/// <param name="because">Why it is safe to trust: that it cannot throw.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class TrustedModuleInitializerAttribute(string method, string because) : Attribute
{
    /// <summary>The trusted method.</summary>
    public string Method { get; } = method;

    /// <summary>Why it is trusted.</summary>
    public string Because { get; } = because;
}
