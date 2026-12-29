using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

internal sealed class CrossAssemblyContractCache
{
    public const string ThisPlaceholder = "__verifiable_this";
    public const string ResultPlaceholder = "__verifiable_result";

    private static readonly SymbolDisplayFormat StubTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly ConditionalWeakTable<Compilation, CrossAssemblyContractCache> CacheByCompilation = new();

    public sealed record StubEntry(
        IOperation Expression,
        IMethodSymbol StubMethod,
        string RawExpression,
        string? Description);

    private sealed class MemberContracts
    {
        public StubEntry? Body { get; set; }
        public List<StubEntry> Requires { get; } = new();
        public List<StubEntry> Ensures { get; } = new();

        /// <summary>An unbelieved record states a precondition of this member (#394): an obligation, with nothing to prove it by.</summary>
        public bool UnbelievedRequires { get; set; }

        /// <summary>Why a precondition of this member cannot be used here; any entry makes calls fail closed (#101).</summary>
        public List<string> NotExported { get; } = new();

        /// <summary>
        /// For a member of an interface: why a postcondition of it cannot be used here. Callers know less, and a type here may not
        /// implement it, as nothing would hold the type to the rule (decision 0019).
        /// </summary>
        public List<string> EnsuresNotRead { get; } = new();

        /// <summary>For a type: why one of its rules (IsValid, [Invariant]) was not exported; constructions fail closed (#104).</summary>
        public List<string> RulesNotExported { get; } = new();

        /// <summary>For a computed property: why its value was not exported; reads fail closed (#104).</summary>
        public List<string> ValueNotExported { get; } = new();

        /// <summary>For a constructor: the value it gives each stored member, over its parameters (#114).</summary>
        public Dictionary<string, StubEntry> Construct { get; } = new(StringComparer.Ordinal);

        /// <summary>For a record: the stored members its compiler-written Equals compares, when the library says so (#114).</summary>
        public HashSet<string>? EqualityFields { get; set; }

        /// <summary>For a record class: set when the library says `with` copies every field unchanged (#114).</summary>
        public bool FieldwiseCopy { get; set; }

        /// <summary>For a record: the parameters of its compiler-written Deconstruct, in order, when the library says so (#131).</summary>
        public IReadOnlyList<string>? DeconstructParameters { get; set; }
    }

    private sealed class AssemblyContracts
    {
        public static readonly AssemblyContracts Empty = new(
            new Dictionary<ISymbol, MemberContracts>(SymbolEqualityComparer.Default),
            new HashSet<ISymbol>(SymbolEqualityComparer.Default),
            new HashSet<ISymbol>(SymbolEqualityComparer.Default),
            new HashSet<ISymbol>([], SymbolEqualityComparer.Default));

        public Dictionary<ISymbol, MemberContracts> Members { get; }
        public HashSet<ISymbol> MembersWithBodyAttr { get; }
        public HashSet<ISymbol> MembersWithRequiresAttr { get; }

        /// <summary>
        /// The members whose code the library records as checked by its own build (#250): empty unless the library also
        /// carries its <c>CheckedBuild</c> entry.
        /// </summary>
        public HashSet<ISymbol> Checked { get; }

        /// <summary>The members an unbelieved record has entries for (#394): a use of one's contract is refused.</summary>
        public HashSet<ISymbol> Unbelieved { get; } = new([], SymbolEqualityComparer.Default);

        public AssemblyContracts(
            Dictionary<ISymbol, MemberContracts> members,
            HashSet<ISymbol> membersWithBodyAttr,
            HashSet<ISymbol> membersWithRequiresAttr,
            HashSet<ISymbol> checkedMembers)
        {
            Members = members;
            MembersWithBodyAttr = membersWithBodyAttr;
            MembersWithRequiresAttr = membersWithRequiresAttr;
            Checked = checkedMembers;
        }
    }

    private readonly Compilation _compilation;
    private readonly ConcurrentDictionary<IAssemblySymbol, AssemblyContracts> _byAssembly =
        new(SymbolEqualityComparer.Default);

    private CrossAssemblyContractCache(Compilation compilation)
    {
        _compilation = compilation;
    }

    /// <summary>
    /// The symbol the entries of <paramref name="symbol"/> are kept under: its original definition, and for the
    /// implementing part of a partial method its defining part. A call is lowered as a call of the implementing part
    /// (#266), while an ID names the defining part, which the assembly's members list.
    /// </summary>
    private static ISymbol Key(ISymbol symbol) =>
        symbol.OriginalDefinition is IMethodSymbol { PartialDefinitionPart: { } definition } ? definition.OriginalDefinition : symbol.OriginalDefinition;

    private static CrossAssemblyContractCache ForCompilation(Compilation compilation) =>
        CacheByCompilation.GetValue(compilation, static c => new CrossAssemblyContractCache(c));

    public static bool HasExportedBodyMetadata(IPropertySymbol prop)
    {
        if (prop.ContainingAssembly is null)
        {
            return false;
        }

        var memberId = prop.OriginalDefinition.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(memberId))
        {
            return false;
        }

        return Verifiable.Shared.CheckedCodeRules.BelievedEntries(prop.ContainingAssembly).Any(attr =>
            attr.ConstructorArguments[0].Value is string id &&
            attr.ConstructorArguments[1].Value is string kind &&
            string.Equals(kind, "Body", StringComparison.Ordinal) &&
            string.Equals(id, memberId, StringComparison.Ordinal));
    }

    public static bool HasExportedBody(Compilation compilation, ISymbol member)
    {
        if (member.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(member.ContainingAssembly);
        return asmContracts.Members.TryGetValue(Key(member), out var mc) && mc.Body is not null;
    }

    public static bool HasRequires(Compilation compilation, IMethodSymbol method)
    {
        if (method.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(method.ContainingAssembly);
        return asmContracts.Members.TryGetValue(Key(method), out var mc) &&
            (mc.UnbelievedRequires || mc.Requires.Count > 0 || mc.NotExported.Count > 0);
    }

    /// <summary>
    /// True when a precondition of <paramref name="method"/>, declared in another assembly, is not available here:
    /// the library marked it as not exportable (it uses a private helper, for example), or its exported expression
    /// does not compile in this compilation. A call to such a member cannot be checked, so it is refused (#101).
    /// </summary>
    public static bool TryGetUnexportedPrecondition(Compilation compilation, IMethodSymbol method, out string reason)
    {
        reason = string.Empty;
        if (method.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(method.ContainingAssembly);
        if (asmContracts.Members.TryGetValue(Key(method), out var mc) && mc.NotExported.Count > 0)
        {
            reason = string.Join("; ", mc.NotExported);
            return true;
        }

        return false;
    }

    /// <summary>
    /// True when a rule of <paramref name="member"/>, a member of an interface of another assembly, is not available here, so a type here
    /// that implements it cannot be held to it (decision 0019).
    /// </summary>
    public static bool TryGetUnreadRule(Compilation compilation, IMethodSymbol member, out string reason)
    {
        reason = string.Empty;
        if (!IsForeign(compilation, member) ||
            !ForCompilation(compilation).GetOrBuild(member.ContainingAssembly).Members.TryGetValue(Key(member), out var contracts))
        {
            return false;
        }

        reason = string.Join("; ", contracts.NotExported.Concat(contracts.EnsuresNotRead));
        return reason.Length > 0;
    }

    /// <summary>
    /// True when a rule of <paramref name="type"/> (its <c>IsValid</c>, or an <c>[Invariant]</c> of it or of a base type)
    /// is declared in another assembly and is not available here: the library marked it as not exportable, or its
    /// exported expression does not compile here, or the metadata has none. Code here cannot be held to such a rule,
    /// so constructing the type is refused, and the rule is neither assumed nor checked where values only pass (#104).
    /// </summary>
    public static bool TryGetUnexportedRule(Compilation compilation, ITypeSymbol type, out string reason)
    {
        var reasons = new List<string>();
        for (var cur = type as INamedTypeSymbol; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            if (cur.ContainingAssembly is null ||
                SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly))
            {
                continue;
            }

            var asmContracts = ForCompilation(compilation).GetOrBuild(cur.ContainingAssembly);
            if (asmContracts.Members.TryGetValue(Key(cur), out var typeContracts))
            {
                reasons.AddRange(typeContracts.RulesNotExported);
            }

            // A marker already says why; otherwise a rule this compilation cannot read (metadata from an older
            // library, or an expression naming something invisible here) fails closed the same way.
            if (typeContracts is { RulesNotExported.Count: > 0 })
            {
                continue;
            }

            if (SmtTypeSystem.TryGetIsValidMethod(cur, out var isValid) && !HasLoadedBody(asmContracts, isValid!))
            {
                reasons.Add($"the rule `{cur.Name}.IsValid` is not in its assembly's contract metadata, or cannot be read in this compilation");
            }

            foreach (var member in SmtTypeSystem.GetInvariantMembers(cur))
            {
                if (SymbolEqualityComparer.Default.Equals(member.ContainingType?.OriginalDefinition, cur.OriginalDefinition) &&
                    !HasLoadedBody(asmContracts, member))
                {
                    reasons.Add($"the [Invariant] `{cur.Name}.{member.Name}` is not in its assembly's contract metadata, or cannot be read in this compilation");
                }
            }
        }

        reason = string.Join("; ", reasons.Distinct(StringComparer.Ordinal));
        return reasons.Count > 0;
    }

    /// <summary>
    /// True when <paramref name="property"/>, declared in another assembly, is a computed property whose value the
    /// library could not export (#104). Code here would otherwise take it for a stored field, so reads are refused.
    /// </summary>
    public static bool TryGetUnexportedValue(Compilation compilation, IPropertySymbol property, out string reason)
    {
        reason = string.Empty;
        if (property.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(property.ContainingAssembly);
        if (asmContracts.Members.TryGetValue(Key(property), out var mc) && mc.ValueNotExported.Count > 0)
        {
            reason = string.Join("; ", mc.ValueNotExported);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The construction projection of <paramref name="ctor"/>, declared in another assembly (#114): for each stored
    /// member the library knows the constructor sets, an expression over the constructor's parameters (the stub
    /// method's parameters, in the same order). Members without an entry are unknown after the construction.
    /// </summary>
    public static IReadOnlyDictionary<string, StubEntry> GetConstructionProjection(Compilation compilation, IMethodSymbol ctor)
    {
        if (!IsForeign(compilation, ctor))
        {
            return EmptyProjection;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(ctor.ContainingAssembly);
        RequireBelieved(asmContracts, ctor);
        return asmContracts.Members.TryGetValue(Key(ctor), out var mc) ? mc.Construct : EmptyProjection;
    }

    private static readonly IReadOnlyDictionary<string, StubEntry> EmptyProjection = new Dictionary<string, StubEntry>();

    /// <summary>
    /// The stored members whose values the compiler-written <c>Equals</c> of <paramref name="type"/>, declared in
    /// another assembly, compares, when its assembly exported that (#114); null otherwise.
    /// </summary>
    public static IReadOnlyCollection<string>? GetEqualityFields(Compilation compilation, INamedTypeSymbol type)
    {
        if (!IsForeign(compilation, type))
        {
            return null;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(type.ContainingAssembly);
        return asmContracts.Members.TryGetValue(Key(type), out var mc) ? mc.EqualityFields : null;
    }

    /// <summary>True when the assembly of <paramref name="type"/> exported that its <c>with</c> copies every field unchanged (#114).</summary>
    public static bool HasFieldwiseCopy(Compilation compilation, INamedTypeSymbol type)
    {
        if (!IsForeign(compilation, type))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(type.ContainingAssembly);
        return asmContracts.Members.TryGetValue(Key(type), out var mc) && mc.FieldwiseCopy;
    }

    /// <summary>
    /// True when <paramref name="method"/>, declared in another assembly, is the compiler-written <c>Deconstruct</c> of a
    /// positional record whose library exported that (#131): each out parameter is the stored property of the same name.
    /// </summary>
    public static bool IsExportedCompilerDeconstruct(Compilation compilation, IMethodSymbol method)
    {
        // Metadata does not mark a record struct as a record; the library's marker, written only for records, does.
        if (!IsForeign(compilation, method) || method.ContainingType is not { } type)
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(type.ContainingAssembly);
        return asmContracts.Members.TryGetValue(Key(type), out var mc) && mc.DeconstructParameters is { } names &&
               method is { Name: "Deconstruct", IsStatic: false, ReturnsVoid: true } &&
               method.Parameters.Length == names.Count &&
               method.Parameters.Select((p, i) => p.RefKind == RefKind.Out && p.Name == names[i]).All(ok => ok);
    }

    /// <summary>The metadata kind of the entry that records a member as checked by its library's build (#250).</summary>
    public const string CheckedKind = Verifiable.Shared.CheckedCodeRules.CheckedKind;

    /// <summary>
    /// True when <paramref name="method"/>, declared in another assembly, is recorded there as checked: its library's
    /// <c>ContractMetadataGenerator</c> wrote a <c>Checked</c> entry for it, which it does only for code its own build
    /// must check, where code that cannot be checked is an error (#250). A member with no entry (a library built by an
    /// older Verifiable, or with weakened proofs, code that is not <c>[Verifiable]</c>, an ID several members share) is not.
    /// </summary>
    public static bool IsRecordedChecked(Compilation compilation, IMethodSymbol method)
    {
        if (method.ContainingAssembly is null)
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(method.ContainingAssembly);
        if (asmContracts.Checked.Contains(Key(method)) ||
            method.ReducedFrom is { } reduced && asmContracts.Checked.Contains(Key(reduced)))
        {
            return true;
        }

        return method.PartialImplementationPart is { } impl && asmContracts.Checked.Contains(impl.OriginalDefinition);
    }

    /// <summary>
    /// True when the static initialization of <paramref name="type"/> (its static constructor and static initializers),
    /// declared in another assembly, is recorded there as checked (#250): the entry is on the type, since metadata does not
    /// show a static constructor.
    /// </summary>
    public static bool IsRecordedChecked(Compilation compilation, INamedTypeSymbol type) =>
        type.ContainingAssembly is not null &&
        ForCompilation(compilation).GetOrBuild(type.ContainingAssembly).Checked.Contains(type.OriginalDefinition);

    /// <summary>True when <paramref name="member"/> is declared in another assembly than <paramref name="compilation"/>'s.</summary>
    public static bool IsForeign(Compilation compilation, ISymbol member) =>
        member.ContainingAssembly is not null &&
        !SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly);

    private static bool HasLoadedBody(AssemblyContracts asmContracts, ISymbol member) =>
        asmContracts.Members.TryGetValue(Key(member), out var mc) && mc.Body is not null;

    public static bool TryGetBodyOperation(
        Compilation compilation,
        ISymbol member,
        out IParameterSymbol? singleParam,
        out IOperation? bodyOp,
        out IMethodSymbol? stubMethod)
    {
        singleParam = null;
        bodyOp = null;
        stubMethod = null;

        if (member.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(member.ContainingAssembly);
        RequireBelieved(asmContracts, member);
        if (!asmContracts.Members.TryGetValue(Key(member), out var mc) || mc.Body is null)
        {
            return false;
        }

        bodyOp = mc.Body.Expression;
        stubMethod = mc.Body.StubMethod;
        if (member is IMethodSymbol { IsStatic: true, Parameters.Length: 1 } &&
            stubMethod.Parameters.Length == 1)
        {
            singleParam = stubMethod.Parameters[0];
        }

        return true;
    }

    public static bool TryGetMethodSpecs(
        Compilation compilation,
        IMethodSymbol method,
        out IReadOnlyList<StubEntry> requires,
        out IReadOnlyList<StubEntry> ensures)
    {
        requires = Array.Empty<StubEntry>();
        ensures = Array.Empty<StubEntry>();

        if (method.ContainingAssembly is null ||
            SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        var asmContracts = ForCompilation(compilation).GetOrBuild(method.ContainingAssembly);
        RequireBelieved(asmContracts, method);
        if (!asmContracts.Members.TryGetValue(Key(method), out var mc) ||
            (mc.Requires.Count == 0 && mc.Ensures.Count == 0))
        {
            return false;
        }

        requires = mc.Requires;
        ensures = mc.Ensures;
        return true;
    }

    public static void BindStubParameters(
        IDictionary<ISymbol, SmtTypedTerm> vars,
        IMethodSymbol originalMethod,
        IMethodSymbol stubMethod,
        IReadOnlyList<SmtTypedTerm> args)
    {
        var offset = !originalMethod.IsStatic && stubMethod.IsStatic ? 1 : 0;
        for (var i = 0; i < originalMethod.Parameters.Length && i < args.Count; i++)
        {
            var stubIndex = i + offset;
            if (stubIndex < stubMethod.Parameters.Length)
            {
                vars[stubMethod.Parameters[stubIndex]] = args[i];
            }
        }
    }

    /// <summary>
    /// Every type and member declared in <paramref name="assembly"/>, by documentation ID. More than one symbol under one
    /// ID is a collision that the metadata cannot resolve.
    /// </summary>
    private static Dictionary<string, List<ISymbol>> DeclarationIdIndex(IAssemblySymbol assembly)
    {
        var index = new Dictionary<string, List<ISymbol>>(StringComparer.Ordinal);
        void Add(ISymbol symbol)
        {
            if (symbol.GetDocumentationCommentId() is { Length: > 0 } id)
            {
                if (!index.TryGetValue(id, out var list))
                {
                    list = new List<ISymbol>();
                    index[id] = list;
                }
                if (!list.Contains(symbol, SymbolEqualityComparer.Default)) list.Add(symbol);
            }
        }

        void WalkType(INamedTypeSymbol type)
        {
            Add(type);
            foreach (var member in type.GetMembers())
            {
                if (member is INamedTypeSymbol nested) WalkType(nested);
                else Add(member);
            }
        }

        void WalkNamespace(INamespaceSymbol ns)
        {
            foreach (var member in ns.GetMembers())
            {
                if (member is INamespaceSymbol child) WalkNamespace(child);
                else if (member is INamedTypeSymbol type) WalkType(type);
            }
        }

        WalkNamespace(assembly.GlobalNamespace);
        return index;
    }

    private AssemblyContracts GetOrBuild(IAssemblySymbol assembly) =>
        _byAssembly.GetOrAdd(assembly, BuildAssemblyContracts);

    /// <summary>
    /// Refuses (<c>VER101</c>) a use that would read the contract of <paramref name="member"/> from a record that is not
    /// believed (#394), in the words that refuse a call of its code.
    /// </summary>
    private static void RequireBelieved(AssemblyContracts contracts, ISymbol member)
    {
        if (contracts.Unbelieved.Contains(Key(member)))
        {
            throw new ContractLoweringException(CfgSsaLowerer.UnbelievedContractReason(member));
        }
    }

    /// <summary>
    /// The contracts of an unbelieved record (#394): what refuses or reports only. A use of a contract it names is refused,
    /// and its preconditions and what it says it could not export still count; no expression, body or mark is kept.
    /// </summary>
    private static AssemblyContracts UnbelievedContracts(IAssemblySymbol assembly)
    {
        var entries = Verifiable.Shared.CheckedCodeRules.UnbelievedObligations(assembly).ToList();
        if (entries.Count == 0)
        {
            return AssemblyContracts.Empty;
        }

        var index = DeclarationIdIndex(assembly);
        var contracts = new AssemblyContracts(
            [with(SymbolEqualityComparer.Default)],
            [with(SymbolEqualityComparer.Default)],
            [with(SymbolEqualityComparer.Default)],
            new HashSet<ISymbol>([], SymbolEqualityComparer.Default));
        foreach (var (id, kind, notExported) in entries)
        {
            foreach (var symbol in index.TryGetValue(id, out var found) ? found : [])
            {
                contracts.Unbelieved.Add(Key(symbol));
                AddObligation(contracts.Members, Key(symbol), kind, notExported);
            }
        }

        return contracts;
    }

    private static void AddObligation(Dictionary<ISymbol, MemberContracts> members, ISymbol symbol, string? kind, string? notExported)
    {
        var requires = string.Equals(kind, "Requires", StringComparison.Ordinal);
        if (!requires && notExported is null)
        {
            return;
        }

        if (!members.TryGetValue(symbol, out var mc))
        {
            members[symbol] = mc = new MemberContracts();
        }

        mc.UnbelievedRequires |= requires;

        if (notExported is null)
        {
            return;
        }

        var reasons = kind switch
        {
            "Requires" => mc.NotExported,
            "Body" => mc.ValueNotExported,
            "IsValid" or "Invariant" when symbol is INamedTypeSymbol => mc.RulesNotExported,
            _ => null,
        };
        reasons?.Add(notExported);
    }

    /// <summary>
    /// Records a Checked entry, and passes over a compiler-written or generated one; whether <paramref name="kind"/> was one of them
    /// (the caller skips the entry then).
    /// </summary>
    private static bool TryRecordCheckedOrSkipCompilerWritten(string kind, ISymbol resolved, string? notExported, string expr, HashSet<ISymbol> checkedMembers)
    {
        if (string.Equals(kind, CheckedKind, StringComparison.Ordinal))
        {
            if (resolved is IMethodSymbol or INamedTypeSymbol && notExported is null && string.Equals(expr, "true", StringComparison.Ordinal))
            {
                checkedMembers.Add(resolved.OriginalDefinition);
            }
            return true;
        }

        // Read where they are needed (CheckedCodeRules.IsRecordedCompilerWritten, IsRecordedGenerated).
        return kind is Verifiable.Shared.CheckedCodeRules.CompilerWrittenKind or Verifiable.Shared.CheckedCodeRules.GeneratedKind or ConstructionSets.Kind;
    }

    private static bool HoldsNothing(Dictionary<ISymbol, MemberContracts> members, HashSet<ISymbol> checkedMembers) =>
        members.Count == 0 && checkedMembers.Count == 0;

    /// <summary>Whether two markers of one kind name the same members; one with none (<c>NotExported</c>) never does.</summary>
    private static bool SameFields(List<string> earlier, List<string>? fields) =>
        fields is not null && earlier.SequenceEqual(fields, StringComparer.Ordinal);

    /// <summary>The members a type marker names, or null when the library marked it <c>NotExported</c> (#348).</summary>
    private static List<string>? MarkerFields(AttributeData attr, string? notExported) =>
        notExported is null
            ? (RawNamedString(attr, "Field") ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList()
            : null;

    /// <summary>
    /// Applies the type-level markers. Each grants trust, and anyone can write the attribute (#332, #343): like every
    /// entry, it is read only from a believed record (#394). <c>Equality</c> compares a type field by field (a constrained struct as its
    /// <c>Value</c>), <c>Deconstruct</c> reads its out parameters as stored properties, and <c>Copy</c> models <c>with</c>
    /// as a field-by-field copy. A type with two markers of one kind that disagree gets neither (fail closed): which
    /// one the library meant cannot be told. A marker the library marked <c>NotExported</c> disagrees with any (#348).
    /// </summary>
    private static void ApplyTypeMarkers(List<(ISymbol Type, string Kind, List<string>? Fields)> typeMarkers, Func<ISymbol, MemberContracts> forMember)
    {
        var seen = new Dictionary<(ISymbol Type, string Kind), List<string>?>(TypeKindComparer.Instance);
        foreach (var (type, kind, fields) in typeMarkers)
        {
            // A marker with no fields is one the library marked NotExported: it counts as a conflict.
            var key = (type, kind);
            if (!seen.TryGetValue(key, out var earlier))
            {
                seen[key] = fields;
            }
            else if (earlier is not null && !SameFields(earlier, fields))
            {
                seen[key] = null;
            }
        }

        foreach (var pair in seen)
        {
            if (pair.Value is not { } fields)
            {
                continue;
            }

            var (type, kind) = pair.Key;
            if (kind == "Equality")
            {
                forMember(type).EqualityFields = new HashSet<string>(fields, StringComparer.Ordinal);
            }
            else if (kind == "Deconstruct")
            {
                forMember(type).DeconstructParameters = fields;
            }
            else
            {
                forMember(type).FieldwiseCopy = true;
            }
        }
    }

    private sealed class TypeKindComparer : IEqualityComparer<(ISymbol Type, string Kind)>
    {
        public static readonly TypeKindComparer Instance = new();

        public bool Equals((ISymbol Type, string Kind) x, (ISymbol Type, string Kind) y) =>
            SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && string.Equals(x.Kind, y.Kind, StringComparison.Ordinal);

        public int GetHashCode((ISymbol Type, string Kind) obj) =>
            (SymbolEqualityComparer.Default.GetHashCode(obj.Type) * 397) ^ StringComparer.Ordinal.GetHashCode(obj.Kind);
    }

    private AssemblyContracts BuildAssemblyContracts(IAssemblySymbol assembly)
    {
        if (!Verifiable.Shared.CheckedCodeRules.IsRecordBelieved(assembly))
        {
            return UnbelievedContracts(assembly);
        }

        var metadata = ReadContractMetadata(assembly);
        var reqSet = metadata.ReqSet;
        var checkedMembers = metadata.CheckedMembers;

        var members = new Dictionary<ISymbol, MemberContracts>(SymbolEqualityComparer.Default);
        MemberContracts For(ISymbol member)
        {
            if (!members.TryGetValue(member, out var mc))
            {
                mc = new MemberContracts();
                members[member] = mc;
            }
            return mc;
        }

        ApplyAmbiguousIds(metadata.Ambiguous, assembly.Name, reqSet, For);

        foreach (var (member, reason) in metadata.NotExportedEntries)
        {
            For(member).NotExported.Add(reason);
        }

        foreach (var (type, reason) in metadata.RulesNotExported)
        {
            For(type).RulesNotExported.Add(reason);
        }

        foreach (var (property, reason) in metadata.ValuesNotExported)
        {
            For(property).ValueNotExported.Add(reason);
        }

        foreach (var (member, reason) in metadata.EnsuresNotExported)
        {
            For(member).EnsuresNotRead.Add(reason);
        }

        ApplyTypeMarkers(metadata.TypeMarkers, For);

        AssemblyContracts Result() => HoldsNothing(members, checkedMembers)
            ? AssemblyContracts.Empty
            : new AssemblyContracts(members, metadata.BodySet, reqSet, checkedMembers);

        var loaded = LoadStubs(metadata.RawEntries, assembly.Name, For);
        FailUnloaded(metadata.RawEntries, loaded, For);
        return Result();
    }

    /// <summary>What an assembly's <c>VerifiableContractMetadata</c> entries say, sorted by what is done with each.</summary>
    private sealed record ContractMetadata(
        List<(ISymbol Member, string Kind, string Expression, string? Description, string? Field, string? Arithmetic)> RawEntries,
        List<(ISymbol Type, string Kind, List<string>? Fields)> TypeMarkers,
        HashSet<ISymbol> BodySet,
        HashSet<ISymbol> ReqSet,
        List<(ISymbol Member, string Reason)> NotExportedEntries,
        List<(ISymbol Type, string Reason)> RulesNotExported,
        List<(ISymbol Property, string Reason)> ValuesNotExported,
        List<(ISymbol Member, string Reason)> EnsuresNotExported,
        List<(string Id, List<ISymbol> Members)> Ambiguous,
        HashSet<ISymbol> CheckedMembers);

    /// <summary>Reads the contract metadata of <paramref name="assembly"/>: the entries to load, and the members it names that cannot be trusted.</summary>
    private static ContractMetadata ReadContractMetadata(IAssemblySymbol assembly)
    {
        var rawEntries = new List<(ISymbol Member, string Kind, string Expression, string? Description, string? Field, string? Arithmetic)>();
        var typeMarkers = new List<(ISymbol Type, string Kind, List<string>? Fields)>();
        var bodySet = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var reqSet = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var notExportedEntries = new List<(ISymbol Member, string Reason)>();
        var rulesNotExported = new List<(ISymbol Type, string Reason)>();
        var valuesNotExported = new List<(ISymbol Property, string Reason)>();
        var ensuresNotExported = new List<(ISymbol Member, string Reason)>();
        var ambiguous = new List<(string Id, List<ISymbol> Members)>();
        var checkedMembers = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        Dictionary<string, List<ISymbol>>? idIndex = null;

        foreach (var attr in Verifiable.Shared.CheckedCodeRules.BelievedEntries(assembly))
        {
            if (attr.ConstructorArguments[0].Value is not string memberId ||
                attr.ConstructorArguments[1].Value is not string kind ||
                attr.ConstructorArguments[2].Value is not string expr ||
                string.IsNullOrWhiteSpace(memberId) ||
                string.IsNullOrWhiteSpace(expr))
            {
                continue;
            }

            string? desc = attr.ConstructorArguments.Length >= 4
                ? attr.ConstructorArguments[3].Value as string
                : null;

            // The ID is looked up in the assembly that carries the metadata, not in this compilation, where it may
            // name another symbol first (a type of the same name here) or nothing (a reference under an extern alias),
            // and the contract would be dropped without a word (#152). An ID that more than one member of the
            // assembly shares cannot be matched to one of them, so each of them fails closed.
            idIndex ??= DeclarationIdIndex(assembly);
            if (!idIndex.TryGetValue(memberId, out var candidates))
            {
                continue;
            }
            if (candidates.Count > 1)
            {
                ambiguous.Add((memberId, candidates));
                continue;
            }

            var resolved = candidates[0];

            var notExported = NamedString(attr, "NotExported");

            // The library's build checked this member's code (#250). An ID more than one member shares (above) records
            // none of them, and a member with no such entry is not trusted.
            if (TryRecordCheckedOrSkipCompilerWritten(kind, resolved, notExported, expr, checkedMembers))
            {
                continue;
            }

            // The arithmetic mode the contract was written in (#149): "Unchecked" when it may wrap, "Checked" when the
            // library was built with overflow checks on; absent means the default (it must not overflow). A library
            // built before the mode was exported writes nothing, which for [UncheckedArithmetic] code is ambiguous
            // (it may also have been built with overflow checks on), so such an entry fails closed.
            var arithmetic = NamedString(attr, "Arithmetic");
            if (notExported is null && arithmetic is null && kind is not ("Equality" or "Copy" or "Deconstruct") &&
                !CfgSsaLowerer.RequiresNoOverflow(resolved))
            {
                notExported = "it is [UncheckedArithmetic] code from a library built by an older Verifiable, which does not record " +
                    "whether its arithmetic wraps; rebuild the library with this version";
            }

            // A type rule the library could not export (#104): the entry is keyed on the type, which an older
            // analyzer skips. Constructions of the type in this compilation are refused with the reason.
            if (resolved is INamedTypeSymbol && kind is "IsValid" or "Invariant" && notExported is not null)
            {
                rulesNotExported.Add((resolved.OriginalDefinition, notExported));
                continue;
            }

            // A record's equality, copy (#114) or deconstruction (#131) marker, keyed on the type; an older analyzer skips it.
            // One marked NotExported says the library could not describe the type that way: it conflicts with any other
            // marker of its kind (no fields, #348), so the type has none.
            if (resolved is INamedTypeSymbol && kind is "Equality" or "Copy" or "Deconstruct")
            {
                typeMarkers.Add((resolved.OriginalDefinition, kind, MarkerFields(attr, notExported)));
                continue;
            }

            if (resolved is not IMethodSymbol and not IPropertySymbol)
            {
                continue;
            }

            // A constructor's value for one stored member (#114).
            if (kind == "Construct")
            {
                if (resolved is IMethodSymbol { MethodKind: MethodKind.Constructor } && notExported is null &&
                    NamedString(attr, "Field") is { } field)
                {
                    rawEntries.Add((resolved.OriginalDefinition, kind, expr, desc, field, arithmetic));
                }
                continue;
            }

            // What the library could not export: a precondition (#101; its expression is `false`, which an older analyzer turns
            // into an unprovable precondition), a computed property's value (#104; its expression compiles nowhere) or a
            // postcondition of an interface's member. Uses are refused with the library's reason.
            if (notExported is not null)
            {
                var reasons = kind switch { "Requires" => notExportedEntries, "Body" => valuesNotExported, "Ensures" => ensuresNotExported, _ => null };
                reasons?.Add((resolved.OriginalDefinition, notExported));
                if (kind == "Requires") reqSet.Add(resolved.OriginalDefinition);
                continue;
            }

            rawEntries.Add((resolved.OriginalDefinition, kind, expr, desc, null, arithmetic));
            if (kind is "Body" or "IsValid" or "Invariant")
            {
                bodySet.Add(resolved.OriginalDefinition);
            }
            else if (kind == "Requires")
            {
                reqSet.Add(resolved.OriginalDefinition);
            }
        }

        return new ContractMetadata(rawEntries, typeMarkers, bodySet, reqSet, notExportedEntries, rulesNotExported,
            valuesNotExported, ensuresNotExported, ambiguous, checkedMembers);
    }

    /// <summary>Fails closed each member that shares a documentation ID with another member of its assembly.</summary>
    private static void ApplyAmbiguousIds(
        List<(string Id, List<ISymbol> Members)> ambiguous,
        string assemblyName,
        HashSet<ISymbol> reqSet,
        Func<ISymbol, MemberContracts> forMember)
    {
        foreach (var (id, candidates) in ambiguous)
        {
            var reason = $"its contract metadata names it by the documentation ID `{id}`, which {candidates.Count} members of " +
                         $"'{assemblyName}' share, so its contracts cannot be told apart from theirs";
            foreach (var member in candidates)
            {
                var mc = forMember(member.OriginalDefinition);
                switch (member)
                {
                    case IMethodSymbol:
                        mc.NotExported.Add(reason);
                        reqSet.Add(member.OriginalDefinition);
                        break;
                    case IPropertySymbol prop:
                        mc.ValueNotExported.Add(reason);
                        foreach (var accessor in new[] { prop.GetMethod, prop.SetMethod })
                        {
                            if (accessor is not null) forMember(accessor.OriginalDefinition).NotExported.Add(reason);
                        }
                        break;
                    case INamedTypeSymbol:
                        mc.RulesNotExported.Add(reason);
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Every precondition read from the metadata must reach the prover. One whose expression does not compile
    /// here (it names something this compilation cannot see) would otherwise be dropped without a word, and
    /// callers proved against a weaker contract; it fails closed instead (#101). So does a postcondition, for a type
    /// that implements an interface's member (decision 0019).
    /// </summary>
    private static void FailUnloaded(
        List<(ISymbol Member, string Kind, string Expression, string? Description, string? Field, string? Arithmetic)> rawEntries,
        HashSet<int> loaded,
        Func<ISymbol, MemberContracts> forMember)
    {
        for (var i = 0; i < rawEntries.Count; i++)
        {
            var (member, kind, expr, _, _, _) = rawEntries[i];
            if (loaded.Contains(i))
            {
                continue;
            }

            if (kind == "Requires")
            {
                forMember(member).NotExported.Add($"its exported precondition `{expr}` cannot be read in this compilation");
            }
            else if (kind == "Ensures")
            {
                forMember(member).EnsuresNotRead.Add($"its exported postcondition `{expr}` cannot be read in this compilation");
            }
        }
    }

    /// <summary>
    /// Writes each entry as a stub method, parses the stubs as one tree in this compilation and binds each into its
    /// member's contracts; the indices of the <c>Requires</c> and <c>Ensures</c> entries that loaded (none when no stub could be written or parsed).
    /// </summary>
    private HashSet<int> LoadStubs(
        List<(ISymbol Member, string Kind, string Expression, string? Description, string? Field, string? Arithmetic)> rawEntries,
        string assemblyName,
        Func<ISymbol, MemberContracts> forMember)
    {
        var loaded = new HashSet<int>();
        if (rawEntries.Count == 0)
        {
            return loaded;
        }

        var stubPlan = new List<(int Index, string StubName, ISymbol Member, string Kind, string Expression, string? Description, string? Field)>();
        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable");
        sb.Append("internal static class __VerifiableCrossAssemblyStubs_")
            .Append(SmtTypeSystem.SanitizeName(assemblyName))
            .AppendLine();
        sb.AppendLine("{");

        var wrappingStubs = new HashSet<string>(StringComparer.Ordinal);
        for (var idx = 0; idx < rawEntries.Count; idx++)
        {
            var (member, kind, expr, desc, field, arithmetic) = rawEntries[idx];
            var stubName = $"__stub_{idx}";

            // The stub is read in the library's arithmetic mode, not this compilation's (#149): wrapped in
            // unchecked(...) or checked(...) so this compilation's overflow-check option does not leak in, and a
            // lambda inside an unchecked stub is found by its stub name.
            var stubExpr = arithmetic switch
            {
                "Unchecked" => $"unchecked({expr})",
                "Checked" => $"checked({expr})",
                _ => expr,
            };
            if (!(kind == "Construct"
                    ? TryAppendConstructStub(sb, stubName, (IMethodSymbol)member, field!, stubExpr)
                    : TryAppendStubMethod(sb, stubName, member, kind, stubExpr)))
            {
                continue;
            }

            if (arithmetic == "Unchecked")
            {
                wrappingStubs.Add(stubName);
            }

            stubPlan.Add((idx, stubName, member, kind, expr, desc, field));
        }

        sb.AppendLine("}");

        if (stubPlan.Count == 0)
        {
            return loaded;
        }

        var parseOptions = (_compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions)
            ?? new CSharpParseOptions(LanguageVersion.Preview);
        var stubTree = CSharpSyntaxTree.ParseText(
            sb.ToString(),
            parseOptions,
            path: $"__VerifiableCrossAssemblyStubs_{SmtTypeSystem.SanitizeName(assemblyName)}.g.cs");

        if (stubTree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return loaded;
        }

        StubModes.Add(stubTree, wrappingStubs);
        var stubCompilation = _compilation.AddSyntaxTrees(stubTree);
        var stubModel = stubCompilation.GetSemanticModel(stubTree);
        return BindStubs(stubTree, stubModel, stubPlan, forMember);
    }

    /// <summary>Binds each planned stub of <paramref name="stubTree"/> into its member's contracts; the indices of the <c>Requires</c> and <c>Ensures</c> entries that loaded.</summary>
    private static HashSet<int> BindStubs(
        SyntaxTree stubTree,
        SemanticModel stubModel,
        List<(int Index, string StubName, ISymbol Member, string Kind, string Expression, string? Description, string? Field)> stubPlan,
        Func<ISymbol, MemberContracts> forMember)
    {
        var loaded = new HashSet<int>();
        var methodDecls = stubTree.GetRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .ToDictionary(m => m.Identifier.ValueText, m => m, StringComparer.Ordinal);

        foreach (var (index, stubName, member, kind, expr, desc, field) in stubPlan)
        {
            if (!methodDecls.TryGetValue(stubName, out var md) || md.ExpressionBody is null)
            {
                continue;
            }

            if (stubModel.GetDiagnostics(md.Span).Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                continue;
            }

            if (stubModel.GetDeclaredSymbol(md) is not IMethodSymbol stubMethod)
            {
                continue;
            }

            if (stubModel.GetOperation(md.ExpressionBody) is not IBlockOperation arrowBlock)
            {
                continue;
            }

            var retValue = arrowBlock.Operations.OfType<IReturnOperation>().SingleOrDefault()?.ReturnedValue;
            if (retValue is null)
            {
                continue;
            }

            var mc = forMember(member);
            var entry = new StubEntry(retValue, stubMethod, expr, desc);
            if (stubMethod.IsGenericMethod)
            {
                StubMembers.GetValue(stubMethod, _ => member);
            }
            switch (kind)
            {
                case "Body":
                case "IsValid":
                case "Invariant":
                    mc.Body ??= entry;
                    break;
                case "Requires":
                    mc.Requires.Add(entry);
                    loaded.Add(index);
                    break;
                case "Ensures":
                    mc.Ensures.Add(entry);
                    loaded.Add(index);
                    break;
                case "Construct" when !mc.Construct.ContainsKey(field!):
                    mc.Construct[field!] = entry;
                    break;
            }
        }

        return loaded;
    }

    /// <summary>For each tree of contract stubs: the stubs whose arithmetic may wrap (the library's [UncheckedArithmetic] code).</summary>
    private static readonly ConditionalWeakTable<SyntaxTree, HashSet<string>> StubModes = new();

    /// <summary>
    /// When <paramref name="node"/> is a contract stub read from another assembly, or a lambda in one: whether its
    /// arithmetic must not overflow, as in the library it came from (#149).
    /// </summary>
    internal static bool TryGetStubMode(SyntaxNode node, out bool requiresNoOverflow)
    {
        requiresNoOverflow = true;
        if (!StubModes.TryGetValue(node.SyntaxTree, out var wrapping))
        {
            return false;
        }

        var stub = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        requiresNoOverflow = stub is null || !wrapping.Contains(stub.Identifier.ValueText);
        return true;
    }

    private static string? NamedString(AttributeData attr, string name)
    {
        foreach (var arg in attr.NamedArguments)
        {
            if (arg.Key == name && arg.Value.Value is string value && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? RawNamedString(AttributeData attr, string name)
    {
        foreach (var arg in attr.NamedArguments)
        {
            if (arg.Key == name && arg.Value.Value is string value)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    /// A stub for one member of a construction projection: a static method of the constructor's parameters (no
    /// receiver: the object does not exist yet) returning the member's type.
    /// </summary>
    private static bool TryAppendConstructStub(StringBuilder sb, string stubName, IMethodSymbol ctor, string field, string expression)
    {
        if (SyntaxFactory.ParseExpression(expression).ContainsDiagnostics ||
            ctor.ContainingType is not { } type ||
            ctor.Parameters.Any(p => p.RefKind != RefKind.None) ||
            !TryStubTypeParameters(ctor, out var typeParameters, out var constraints, out var renames))
        {
            return false;
        }

        ITypeSymbol? fieldType = null;
        for (var cur = type; cur is not null && fieldType is null; cur = cur.BaseType)
        {
            fieldType = cur.GetMembers(field).Select(m => m switch
            {
                IPropertySymbol { IsStatic: false, IsIndexer: false } p => p.Type,
                IFieldSymbol { IsStatic: false, IsConst: false } f => f.Type,
                _ => null,
            }).FirstOrDefault(t => t is not null);
        }

        if (fieldType is null)
        {
            return false;
        }

        sb.Append("    internal static ")
            .Append(StubType(fieldType, renames))
            .Append(' ')
            .Append(stubName)
            .Append(typeParameters)
            .Append('(')
            .Append(string.Join(", ", ctor.Parameters.Select(p => $"{StubType(p.Type, renames)} {EscapeIdentifier(p.Name)}")))
            .Append(')')
            .Append(constraints)
            .Append(" => (")
            .Append(expression)
            .AppendLine(");");
        return true;
    }

    /// <summary>
    /// Whether a contract stub can take <paramref name="parameter"/> by value: a value parameter, or an <c>in</c> one, which
    /// the contract only reads (#271). A <c>ref</c> or <c>out</c> parameter is not.
    /// </summary>
    private static bool IsReadAsAValue(IParameterSymbol parameter) => parameter.RefKind is RefKind.None or RefKind.In;

    private static bool TryAppendStubMethod(
        StringBuilder sb,
        string stubName,
        ISymbol member,
        string kind,
        string expression)
    {
        if (SyntaxFactory.ParseExpression(expression).ContainsDiagnostics)
        {
            return false;
        }

        if (member is IMethodSymbol method)
        {
            if (method.ContainingType is null || !TryStubTypeParameters(method, out var typeParameters, out var constraints, out var renames))
            {
                return false;
            }

            var returnType = kind is "Requires" or "Ensures" or "Invariant" or "IsValid"
                ? "bool"
                : StubType(method.ReturnType, renames);

            if (kind == "Body" && method.ReturnsVoid)
            {
                return false;
            }

            // A constructor's postconditions are about the object it built, which is also its result (#116).
            var isConstructor = method.MethodKind == MethodKind.Constructor;
            // A [Ghost] lemma's postconditions mention no result (#203).
            var isLemma = method.ReturnsVoid && VerifiableSymbolHelpers.IsGhostLemma(method, strippedAtRunTime: false);
            if (kind == "Ensures" && method.ReturnsVoid && !isConstructor && !isLemma)
            {
                return false;
            }

            var parameters = new List<string>();
            if (!method.IsStatic)
            {
                parameters.Add($"{StubType(method.ContainingType, renames)} {ThisPlaceholder}");
            }

            foreach (var p in method.Parameters)
            {
                if (!IsReadAsAValue(p))
                {
                    return false;
                }

                parameters.Add($"{StubType(p.Type, renames)} {EscapeIdentifier(p.Name)}");
            }

            if (kind == "Ensures" && !isLemma)
            {
                parameters.Add($"{StubType(isConstructor ? method.ContainingType : method.ReturnType, renames)} {ResultPlaceholder}");
            }

            sb.Append("    internal static ")
                .Append(returnType)
                .Append(' ')
                .Append(stubName)
                .Append(typeParameters)
                .Append('(')
                .Append(string.Join(", ", parameters))
                .Append(')')
                .Append(constraints)
                .Append(" => (")
                .Append(expression)
                .AppendLine(");");
            return true;
        }

        if (member is IPropertySymbol prop)
        {
            if (prop.IsStatic || prop.IsIndexer || prop.ContainingType is null ||
                !TryStubTypeParameters(prop, out var propTypeParameters, out var propConstraints, out var renames))
            {
                return false;
            }

            var returnType = kind == "Invariant"
                ? "bool"
                : StubType(prop.Type, renames);

            sb.Append("    internal static ")
                .Append(returnType)
                .Append(' ')
                .Append(stubName)
                .Append(propTypeParameters)
                .Append('(')
                .Append(StubType(prop.ContainingType, renames))
                .Append(' ')
                .Append(ThisPlaceholder)
                .Append(')')
                .Append(propConstraints)
                .Append(" => (")
                .Append(expression)
                .AppendLine(");");
            return true;
        }

        return false;
    }

    /// <summary>
    /// The type parameters a stub of <paramref name="member"/> declares (#203): those of its containing types, outermost
    /// first, then its own (<see cref="StubTypeParameters"/>), with their constraints, so that the contract compiles as it
    /// did in the library. The contract names them, so each keeps its name, except one an inner type parameter of the same
    /// name hides (`Box&lt;T&gt;.Map&lt;T&gt;`): the contract cannot name it, so it is renamed canonically, by its position
    /// (#228), in <paramref name="renames"/>. The analyzer reads a stub's type parameter by its position as the member's
    /// (see <see cref="SmtTypeSystem.Resolve"/>), never by name.
    /// </summary>
    private static bool TryStubTypeParameters(ISymbol member, out string typeParameters, out string constraints,
        out Dictionary<ITypeParameterSymbol, string> renames)
    {
        var all = StubTypeParameters(member);
        var renamed = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);
        renames = renamed;
        typeParameters = string.Empty;
        constraints = string.Empty;
        if (all.Count == 0)
        {
            return true;
        }

        for (var i = 0; i < all.Count; i++)
        {
            if (all.Skip(i + 1).Any(later => later.Name == all[i].Name))
            {
                renamed[all[i]] = $"__VerifiableTypeParameter{i}";
            }
        }

        string NameOf(ITypeParameterSymbol tp) => renamed.TryGetValue(tp, out var name) ? name : EscapeIdentifier(tp.Name);
        if (all.Select(NameOf).Distinct(StringComparer.Ordinal).Count() != all.Count)
        {
            return false;
        }

        typeParameters = "<" + string.Join(", ", all.Select(NameOf)) + ">";
        var clauses = new StringBuilder();
        foreach (var tp in all)
        {
            var parts = new List<string>();
            if (tp.HasUnmanagedTypeConstraint) parts.Add("unmanaged");
            else if (tp.HasValueTypeConstraint) parts.Add("struct");
            else if (tp.HasReferenceTypeConstraint) parts.Add("class");
            else if (tp.HasNotNullConstraint) parts.Add("notnull");
            parts.AddRange(tp.ConstraintTypes.Select(c => StubType(c, renamed)));
            if (tp.HasConstructorConstraint && !tp.HasValueTypeConstraint && !tp.HasUnmanagedTypeConstraint) parts.Add("new()");
            if (parts.Count > 0)
            {
                clauses.Append(" where ").Append(NameOf(tp)).Append(" : ").Append(string.Join(", ", parts));
            }
        }
        constraints = clauses.ToString();
        return true;
    }

    /// <summary>
    /// The type parameters in scope of <paramref name="member"/>, in the order its stubs declare them: those of its
    /// containing types, outermost first, then its own (definitions). A stub's type parameter at position i is the i-th.
    /// </summary>
    internal static List<ITypeParameterSymbol> StubTypeParameters(ISymbol member)
    {
        member = member.OriginalDefinition;
        var all = new List<ITypeParameterSymbol>();
        var containers = new List<INamedTypeSymbol>();
        for (var t = member.ContainingType; t is not null; t = t.ContainingType) containers.Insert(0, t);
        foreach (var t in containers) all.AddRange(t.OriginalDefinition.TypeParameters);
        if (member is IMethodSymbol method) all.AddRange(method.OriginalDefinition.TypeParameters);
        return all;
    }

    /// <summary><paramref name="type"/> as a stub writes it: fully qualified, with the renamed (hidden) type parameters by their new names.</summary>
    private static string StubType(ITypeSymbol type, IReadOnlyDictionary<ITypeParameterSymbol, string> renames)
    {
        if (renames.Count == 0 || !MentionsRenamed(type, renames))
        {
            return type.ToDisplayString(StubTypeFormat);
        }

        var annotation = type.NullableAnnotation == NullableAnnotation.Annotated && !type.IsValueType ? "?" : "";
        switch (type)
        {
            case ITypeParameterSymbol tp:
                return (renames.TryGetValue(tp, out var renamed) ? renamed : EscapeIdentifier(tp.Name)) + annotation;
            case IArrayTypeSymbol array:
                return StubType(array.ElementType, renames) + "[" + new string(',', array.Rank - 1) + "]" + annotation;
            case INamedTypeSymbol { IsTupleType: true } tuple:
                return "(" + string.Join(", ", tuple.TupleElements.Select(e => StubType(e.Type, renames))) + ")" + annotation;
            case INamedTypeSymbol nullable when nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T:
                return StubType(nullable.TypeArguments[0], renames) + "?";
            case INamedTypeSymbol named:
                var prefix = named.ContainingType is { } outer
                    ? StubType(outer, renames) + "."
                    : "global::" + (named.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : "");
                var arguments = named.TypeArguments.Length == 0
                    ? ""
                    : "<" + string.Join(", ", named.TypeArguments.Select(a => StubType(a, renames))) + ">";
                return prefix + EscapeIdentifier(named.Name) + arguments + annotation;
            default:
                return type.ToDisplayString(StubTypeFormat);
        }
    }

    private static bool MentionsRenamed(ITypeSymbol type, IReadOnlyDictionary<ITypeParameterSymbol, string> renames) => type switch
    {
        ITypeParameterSymbol tp => renames.ContainsKey(tp),
        IArrayTypeSymbol array => MentionsRenamed(array.ElementType, renames),
        INamedTypeSymbol named => named.TypeArguments.Any(a => MentionsRenamed(a, renames)) ||
                                  (named.ContainingType is { } outer && MentionsRenamed(outer, renames)),
        _ => false,
    };

    /// <summary>For each stub of a generic member: the member it stands for, whose type parameters it declares by position.</summary>
    private static readonly ConditionalWeakTable<IMethodSymbol, ISymbol> StubMembers = new();

    /// <summary>The member a contract stub of another assembly stands for (#228), or false when <paramref name="stub"/> is none.</summary>
    internal static bool TryGetStubMember(IMethodSymbol stub, out ISymbol member) => StubMembers.TryGetValue(stub, out member!);

    /// <summary>The prefix of the name of the class that holds the contract stubs of another assembly.</summary>
    internal const string StubClassPrefix = "__VerifiableCrossAssemblyStubs_";

    private static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
