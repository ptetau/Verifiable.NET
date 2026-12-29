using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// The run-time half of the cage entry contract (#323): the entry guards. A proved member that calls
/// <c>VerifiableEntry.&lt;Member&gt;(...)</c> gets that guard, written into a nested class of its (partial) type by
/// <see cref="EntryGuardGenerator"/>. The guard checks every fact the member's proof assumes where it starts, but its
/// <c>Spec.Requires</c> (each checks itself): of its receiver and its parameters, and of every part of them, the way
/// <see cref="CageEntryContract.Describe"/> lists them, less what a construction check has read (#366,
/// <c>EntryGuardEmitter.Covered.cs</c>): no other fact is taken to hold by construction. A fact that
/// does not hold throws <c>PreconditionViolationException</c>.
/// <para>
/// The guard is <c>[Conditional("VERIFIABLE_RUNTIME_CHECKS")]</c> and its body is compiled only under that symbol, so
/// without <c>VerifiableRuntimeBoundaryChecks</c> the calls are removed and nothing runs. The text written does not depend
/// on the setting. <see cref="EntryGuardAnalyzer"/> writes the same text again from what the analyzers see and fails the
/// build (<c>VER009</c>) when it differs, so a guard checks what the prover assumes in the compilation that is proved.
/// </para>
/// </summary>
internal static partial class EntryGuardEmitter
{
    /// <summary>The name of the nested class that holds a type's guards, and of the receiver of a guard call.</summary>
    internal const string ClassName = Verifiable.Shared.LeadingContractBlock.EntryGuardClass;

    /// <summary>The symbol under which the guards run.</summary>
    internal const string Symbol = "VERIFIABLE_RUNTIME_CHECKS";

    /// <summary>The end of the hint name of each guard file.</summary>
    internal const string HintSuffix = ".EntryGuard.g.cs";

    private const string CheckType = "global::Verifiable.Contracts.EntryCheck";
    private const string Axiom = "[global::Verifiable.Contracts.PureAxiom]";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The name of the construction check of a type with a rule (#366), in <see cref="ClassName"/>.</summary>
    internal const string BuiltName = "Built";

    /// <summary>One file: the guards of the members of <see cref="Type"/> that call one.</summary>
    internal sealed record GuardFile(INamedTypeSymbol Type, string Hint, string Text, IReadOnlyList<GuardPlan> Guards);

    /// <summary>
    /// The guard of <see cref="Member"/>: its name in <see cref="ClassName"/>, whether its first argument is the receiver,
    /// the parameters it takes (the member's, but its <see langword="out"/> ones), whether it checks anything, and why it cannot
    /// check every fact (empty when it can).
    /// </summary>
    internal sealed record GuardPlan(
        IMethodSymbol Member, string Name, bool WithReceiver, IReadOnlyList<IParameterSymbol> Parameters, bool ChecksAnything, IReadOnlyList<string> Gaps,
        CageEntrySettings Settings)
    {
        /// <summary>Whether another member of the type has a guard of the same name and parameter types, so this one has none.</summary>
        public bool Clashes { get; init; }
    }

    /// <summary>The name of the guard of <paramref name="member"/>: its own, with <c>Constructor</c> for a constructor.</summary>
    internal static string GuardName(IMethodSymbol member)
    {
        if (member.MethodKind == MethodKind.Constructor)
        {
            return "Constructor";
        }

        var name = new StringBuilder(member.Name.Length);
        foreach (var c in member.Name)
        {
            name.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        return name.ToString();
    }

    /// <summary>Whether a guard of <paramref name="member"/> takes its receiver first (an instance member that is not a constructor).</summary>
    internal static bool TakesReceiver(IMethodSymbol member) => !member.IsStatic && member.MethodKind != MethodKind.Constructor;

    /// <summary>The parameters a guard of <paramref name="member"/> takes after the receiver: every one but an <see langword="out"/> one.</summary>
    internal static List<IParameterSymbol> GuardParameters(IMethodSymbol member) =>
        member.Parameters.Where(p => p.RefKind != RefKind.Out).ToList();

    /// <summary>
    /// The member declarations of <paramref name="compilation"/> that call a guard, by the type that declares them, in the
    /// order of the compilation's files.
    /// </summary>
    internal static List<(INamedTypeSymbol Type, List<IMethodSymbol> Members)> MembersCallingGuards(Compilation compilation, CancellationToken cancellationToken)
    {
        var byType = new List<(INamedTypeSymbol Type, List<IMethodSymbol> Members)>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tree.GetText(cancellationToken).ToString().IndexOf(ClassName, StringComparison.Ordinal) < 0)
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            foreach (var declaration in tree.GetRoot(cancellationToken).DescendantNodes().Where(CallsGuard))
            {
                if (model.GetDeclaredSymbol(declaration, cancellationToken) is IMethodSymbol { ContainingType: { } type } member)
                {
                    AddMember(byType, type, member);
                }
            }
        }

        return byType;
    }

    private static void AddMember(List<(INamedTypeSymbol Type, List<IMethodSymbol> Members)> byType, INamedTypeSymbol type, IMethodSymbol member)
    {
        var index = byType.FindIndex(e => SymbolEqualityComparer.Default.Equals(e.Type, type));
        if (index < 0)
        {
            byType.Add((type, [member]));
        }
        else if (!byType[index].Members.Contains(member, SymbolEqualityComparer.Default))
        {
            byType[index].Members.Add(member);
        }
    }

    /// <summary>Whether <paramref name="node"/> is a member declaration whose body starts with a call shaped like a guard call.</summary>
    private static bool CallsGuard(SyntaxNode node)
    {
        var body = node switch
        {
            BaseMethodDeclarationSyntax m => m.Body,
            AccessorDeclarationSyntax a => a.Body,
            _ => null,
        };

        return body is not null && Verifiable.Shared.LeadingContractBlock.LeadingEntryGuard(body) is not null;
    }

    /// <summary>
    /// Why <paramref name="type"/> cannot hold a nested class of guards, or null when it can: it and every type it is
    /// nested in must be a partial class, struct or record, every declaration of it marked <see langword="partial"/>.
    /// </summary>
    internal static string? HolderProblem(INamedTypeSymbol type, bool requirePartial = true)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.IsFileLocal)
            {
                return $"`{cur.Name}` is file-local, so the generator cannot add the `{ClassName}` class to it from another file: remove `file`";
            }

            if (cur.GetMembers(ClassName).Any(m => m.Locations.Any(l => !VerifiableSymbolHelpers.IsEntryGuardOutput(l.SourceTree))))
            {
                return $"`{cur.Name}` has its own member named `{ClassName}`, so the generator cannot add its class of that name: rename that member";
            }

            if (cur.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                return $"`{cur.Name}` is not a class, struct or record, so it cannot hold the generated `{ClassName}` class: move the type out of it";
            }

            if (cur.DeclaringSyntaxReferences.IsDefaultOrEmpty ||
                requirePartial && cur.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not TypeDeclarationSyntax declaration || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                return $"`{cur.Name}` is not declared `partial`, so the generator cannot add the `{ClassName}` class to it";
            }
        }

        return null;
    }

    /// <summary>
    /// The guard files of <paramref name="compilation"/>: one for each type with a member that calls a guard and that can
    /// hold them (<see cref="HolderProblem"/>). <paramref name="settingsOf"/> gives the settings of a member's file.
    /// </summary>
    internal static List<GuardFile> Files(Compilation compilation, Func<SyntaxTree, CageEntrySettings> settingsOf, CancellationToken cancellationToken)
    {
        var files = new List<GuardFile>();
        var byType = MembersCallingGuards(compilation, cancellationToken);
        var asking = TypesAskingForACheck(compilation, cancellationToken);
        var uncalled = asking
            .Where(type => !byType.Exists(e => SymbolEqualityComparer.Default.Equals(e.Type, type)))
            .ToList();
        byType.AddRange(uncalled.Select(type => (type, new List<IMethodSymbol>())));

        foreach (var (type, members) in byType)
        {
            if (HolderProblem(type) is null)
            {
                files.Add(File(compilation, type, members, settingsOf, asking.Contains(type, SymbolEqualityComparer.Default)));
            }
        }

        return WithDistinctHints(files);
    }

    /// <summary>Roslyn takes hint names that differ only in case for one, and then writes none of the files.</summary>
    private static List<GuardFile> WithDistinctHints(List<GuardFile> files)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < files.Count; i++)
        {
            var stem = files[i].Hint.Substring(0, files[i].Hint.Length - HintSuffix.Length);
            var hint = files[i].Hint;
            var number = 1;
            while (!taken.Add(hint))
            {
                number++;
                hint = stem + "." + number.ToString(CultureInfo.InvariantCulture) + HintSuffix;
            }

            files[i] = files[i] with { Hint = hint };
        }

        return files;
    }

    /// <summary>
    /// The types with an <c>[Invariant]</c> member whose source calls <c>VerifiableEntry.Built</c>: each gets a construction
    /// check. A type that does not ask gets no code, and no problem of it is raised.
    /// </summary>
    private static List<INamedTypeSymbol> TypesAskingForACheck(Compilation compilation, CancellationToken cancellationToken)
    {
        var asking = new List<INamedTypeSymbol>();
        foreach (var tree in compilation.SyntaxTrees.Where(t => t.GetText(cancellationToken).ToString().IndexOf(ClassName, StringComparison.Ordinal) >= 0))
        {
            var model = compilation.GetSemanticModel(tree);
            var declarations = tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: BuiltName } && Verifiable.Shared.LeadingContractBlock.IsEntryGuardCallShape(c))
                .Select(c => c.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault())
                .OfType<TypeDeclarationSyntax>();
            foreach (var declaration in declarations)
            {
                if (model.GetDeclaredSymbol(declaration, cancellationToken) is INamedTypeSymbol { IsStatic: false } type &&
                    SmtTypeSystem.GetInvariantMembers(type).Count > 0 && !asking.Contains(type, SymbolEqualityComparer.Default))
                {
                    asking.Add(type);
                }
            }
        }

        return asking;
    }

    /// <summary>The guard file of <paramref name="type"/> for <paramref name="members"/>.</summary>
    internal static GuardFile File(Compilation compilation, INamedTypeSymbol type, IReadOnlyList<IMethodSymbol> members, Func<SyntaxTree, CageEntrySettings> settingsOf, bool built)
    {
        var writer = new GuardWriter(compilation, type, settingsOf);
        var plans = new List<GuardPlan>();
        var seen = new List<GuardPlan>();
        foreach (var member in members)
        {
            var plan = writer.Plan(member, SettingsOf(member, settingsOf));
            if (seen.Find(other => SameSignature(other, plan)) is { } clash)
            {
                plan = plan with { Clashes = true, Gaps = [.. plan.Gaps, $"its guard would have the same name and parameters as the guard of `{clash.Member.ToDisplayString()}`; rename one of them"] };
            }
            else
            {
                seen.Add(plan);
                writer.Guard(plan);
            }

            plans.Add(plan);
        }

        // A member whose guard would have the signature of the check keeps its guard: the type has no check then.
        if (built && !plans.Exists(p => string.Equals(p.Name, BuiltName, StringComparison.Ordinal) && GuardParameterTypes(p).SequenceEqual([type], SymbolEqualityComparer.Default)))
        {
            writer.Built(SettingsOfType(type, settingsOf));
        }

        return new GuardFile(type, HintName(type), writer.Text(), plans);
    }

    /// <summary>
    /// The guard <paramref name="member"/> needs, planned on its own: whether it checks anything, and what it cannot check.
    /// Used for a member that does not call one yet.
    /// </summary>
    internal static GuardPlan PlanFor(Compilation compilation, IMethodSymbol member, Func<SyntaxTree, CageEntrySettings> settingsOf) =>
        new GuardWriter(compilation, member.ContainingType, settingsOf).Plan(member, SettingsOf(member, settingsOf));

    private static CageEntrySettings SettingsOf(IMethodSymbol member, Func<SyntaxTree, CageEntrySettings> settingsOf) =>
        member.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree is { } tree ? settingsOf(tree) : default;

    private static CageEntrySettings SettingsOfType(INamedTypeSymbol type, Func<SyntaxTree, CageEntrySettings> settingsOf) =>
        type.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree is { } tree ? settingsOf(tree) : default;

    private static bool SameSignature(GuardPlan a, GuardPlan b) =>
        string.Equals(a.Name, b.Name, StringComparison.Ordinal) &&
        a.Member.TypeParameters.Length == b.Member.TypeParameters.Length &&
        GuardParameterTypes(a).SequenceEqual(GuardParameterTypes(b), SymbolEqualityComparer.Default);

    private static IEnumerable<ITypeSymbol> GuardParameterTypes(GuardPlan plan) =>
        (plan.WithReceiver ? [plan.Member.ContainingType] : Enumerable.Empty<ITypeSymbol>()).Concat(plan.Parameters.Select(p => p.Type));

    /// <summary>The hint name of the guard file of <paramref name="type"/>: its full metadata name, made a file name.</summary>
    internal static string HintName(INamedTypeSymbol type)
    {
        var parts = new List<string>();
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            parts.Insert(0, cur.MetadataName);
        }

        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            parts.Insert(0, type.ContainingNamespace.ToDisplayString());
        }

        var name = new StringBuilder();
        foreach (var c in string.Join(".", parts))
        {
            name.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        return name + HintSuffix;
    }

    /// <summary>Writes the guards of one type and the checkers they call.</summary>
    private sealed partial class GuardWriter(Compilation compilation, INamedTypeSymbol holder, Func<SyntaxTree, CageEntrySettings> settingsOf)
    {
        private readonly Dictionary<CheckerKey, Checker> _checkers = [];
        private readonly List<Checker> _order = [];
        private readonly StringBuilder _guards = new();

        private readonly StringBuilder _built = new();

        /// <summary>
        /// Writes the construction check (#366): each stored part of the type, one level down (not null where its type says
        /// so, not a <see langword="default"/> that breaks its type, a declared enum member), then the type's rules. It is compiled in
        /// every build, and throws what a broken alias throws, an <c>ArgumentOutOfRangeException</c>.
        /// </summary>
        public void Built(CageEntrySettings settings)
        {
            var type = holder.ToDisplayString(TypeFormat);
            var number = 0;
            _built.Append("        /// <summary>Checks the value a constructor of this type has just built (#366): its parts, then its rules. A string part is not\n")
                .Append("        /// checked for null: no proof assumes it (#268).</summary>\n")
                .Append("        ").Append(Axiom).Append('\n')
                .Append("        internal static void ").Append(BuiltName).Append('(').Append(type).Append(" v)\n        {\n");
            foreach (var part in BuiltChecks.Parts(holder, settings))
            {
                if (FieldRead(holder, (IFieldSymbol)part.Member) is { } read)
                {
                    BuiltPartCheck(part, read, "p" + number++.ToString(CultureInfo.InvariantCulture));
                }
            }

            foreach (var rule in SmtTypeSystem.GetInvariantMembers(holder))
            {
                var reason = SmtTypeSystem.GetInvariantDescription(rule)?.Trim();
                BuiltRule(InvariantCall(holder, rule, "v"), rule.Name,
                    "Invariant '" + rule.Name + "' failed on " + holder.Name + (string.IsNullOrEmpty(reason) ? "." : ": " + reason));
            }

            _built.Append("        }\n\n");
        }

        /// <summary>The checks of one stored part (<see cref="BuiltChecks"/>), read into the local <paramref name="local"/>.</summary>
        private void BuiltPartCheck(BuiltPart part, string read, string local)
        {
            var name = CageEntryContract.FieldName((IFieldSymbol)part.Member);
            var path = "`" + holder.Name + "." + name + "` ";
            _built.Append("            var ").Append(local).Append(" = ").Append(read).Append(";\n");
            if (part.NotNull)
            {
                Check(local + " is null", name, path + CageEntryContract.StatementTail(CageEntryFact.NonNull, part.Type));
            }

            if (part.Optional)
            {
                _built.Append("            if (").Append(local).Append(" is not null)\n            {\n");
            }

            var nullable = !SymbolEqualityComparer.Default.Equals(part.Type, part.Declared);
            var value = nullable ? local + ".GetValueOrDefault()" : local;
            ValueChecks(part, value, name, path);
            if (part.Optional)
            {
                _built.Append("            }\n");
            }
        }

        private void ValueChecks(BuiltPart part, string value, string name, string path)
        {
            var type = part.Type;
            if (part.DeclaredEnum)
            {
                Check("!global::System.Enum.IsDefined<" + type.ToDisplayString(TypeFormat) + ">(" + value + ")",
                    name, path + CageEntryContract.StatementTail(CageEntryFact.ClosedEnum, type));
            }

            if (part.InitializedArray)
            {
                Check(value + ".IsDefault", name, path + CageEntryContract.StatementTail(CageEntryFact.NonDefaultArray, type, fromMember: true));
            }

            if (!part.Rules)
            {
                return;
            }

            if (SmtTypeSystem.TryGetIsValidMethod(type, out _))
            {
                BuiltRule(IsValidCall(type, value), name, path + CageEntryContract.StatementTail(CageEntryFact.TypeRule, type));
                return;
            }

            foreach (var rule in SmtTypeSystem.GetInvariantMembers(type))
            {
                BuiltRule(InvariantCall(type, rule, value), name, path + CageEntryContract.StatementTail(CageEntryFact.Invariant, type));
            }
        }

        private static string Refused(string rule, string message, string inner) =>
            "global::Verifiable.Contracts.ConstructionCheck.Refused(" + Literal(rule) + ", " + Literal(message) + ", " + inner + ")";

        private void Check(string broken, string rule, string message) =>
            _built.Append("            if (").Append(broken).Append(") { throw ").Append(Refused(rule, message, "null")).Append("; }\n");

        /// <summary>A rule, which throws when it is false or cannot be evaluated.</summary>
        private void BuiltRule(string condition, string rule, string message) =>
            _built.Append("            {\n                bool ok;\n")
                .Append("                try { ok = ").Append(condition).Append("; }\n")
                .Append("                catch (global::System.Exception e) { throw ").Append(Refused(rule, message, "e")).Append("; }\n")
                .Append("                if (!ok) { throw ").Append(Refused(rule, message, "null")).Append("; }\n")
                .Append("            }\n");

        /// <summary>Plans the guard of <paramref name="member"/>: the checkers of its receiver and parameters.</summary>
        public GuardPlan Plan(IMethodSymbol member, CageEntrySettings settings)
        {
            var roots = new List<(Checker Checker, string Path)>();
            if (TakesReceiver(member))
            {
                roots.Add((ReceiverChecker(member, settings), "this"));
            }

            var parameters = GuardParameters(member);
            foreach (var parameter in parameters)
            {
                roots.Add((ParameterChecker(member, parameter, settings), parameter.Name));
            }

            Settle();
            var gaps = new List<string>();
            var visited = new HashSet<Checker>();
            foreach (var (root, path) in roots)
            {
                if (root.NonEmpty && !root.Nameable)
                {
                    gaps.Add($"`{path}`: its type `{root.Key.Type.ToDisplayString()}` cannot be named in the guard");
                }

                CollectGaps(root, path, visited, gaps);
            }

            if (TakesReceiver(member))
            {
                AddCapturedGaps(member, settings, gaps);
            }

            return new GuardPlan(member, GuardName(member), TakesReceiver(member), parameters, roots.Exists(r => r.Checker.NonEmpty), gaps, settings);
        }

        /// <summary>
        /// The checker of the receiver of <paramref name="member"/>. An <c>[Invariant]</c> member is one of the receiver's rules:
        /// its guard checks the receiver's parts, but not its rules, which call it.
        /// </summary>
        private Checker ReceiverChecker(IMethodSymbol member, CageEntrySettings settings) =>
            Get(new CheckerKey(member.ContainingType, NonNull: false, NonDefault: false, settings, OwnerOf(member.ContainingType, Generic(member)), IsInvariantMember(member)));

        private static bool IsInvariantMember(IMethodSymbol member) =>
            SmtTypeSystem.GetInvariantMembers(member.ContainingType).Any(m =>
                SymbolEqualityComparer.Default.Equals(m, member) || SymbolEqualityComparer.Default.Equals(m, member.AssociatedSymbol));

        private Checker ParameterChecker(IMethodSymbol member, IParameterSymbol parameter, CageEntrySettings settings)
        {
            var nonNull = !CageEntryContract.AllowsNull(parameter) && CageEntryContract.IsNonNull(parameter.Type, parameter.OriginalDefinition.Type);
            var nonDefault = !settings.NonDefaultArrays && VerifiableSymbolHelpers.IsNonDefaultParameter(parameter, globalNonDefault: false);
            return Get(new CheckerKey(parameter.Type, nonNull, nonDefault, settings, OwnerOf(parameter.Type, Generic(member))));
        }

        /// <summary>
        /// A primary-constructor parameter of the receiver's type (or a base type) that its members read: the receiver holds
        /// it in a field the compiler makes, which the prover reads like any other part, but which has no name a guard can read.
        /// </summary>
        private void AddCapturedGaps(IMethodSymbol member, CageEntrySettings settings, List<string> gaps)
        {
            for (INamedTypeSymbol? cur = member.ContainingType; cur is not null; cur = cur.BaseType)
            {
                foreach (var parameter in CapturedPrimaryParameters(cur))
                {
                    var checker = ParameterChecker(member, parameter, settings);
                    Settle();
                    if (checker.NonEmpty)
                    {
                        gaps.Add($"`this`: `{cur.Name}` keeps its primary constructor parameter `{parameter.Name}`, which a guard cannot read; store it in a field or property");
                    }
                }
            }
        }

        /// <summary>The primary-constructor parameters <paramref name="type"/> (not a record) may keep: those its members read, or all of them when that is not known.</summary>
        private static IEnumerable<IParameterSymbol> CapturedPrimaryParameters(INamedTypeSymbol type)
        {
            if (type.IsRecord || !type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null } or StructDeclarationSyntax { ParameterList: not null }))
            {
                return [];
            }

            if (InitializerProjection.PrimaryConstructorDeclaration(type) is not null)
            {
                return InitializerProjection.AnalyzePrimaryConstructor(type).Captured;
            }

            return type.InstanceConstructors.FirstOrDefault(InitializerProjection.IsPrimaryNonRecordConstructor)?.Parameters ?? [];
        }

        private static IMethodSymbol? Generic(IMethodSymbol member) => member.TypeParameters.IsEmpty ? null : member;

        /// <summary>Writes the guard of <paramref name="plan"/>.</summary>
        public void Guard(GuardPlan plan)
        {
            var member = plan.Member;
            var signature = new List<string>();
            var calls = new List<string>();
            if (plan.WithReceiver)
            {
                signature.Add(member.ContainingType.ToDisplayString(TypeFormat) + " @this");
                AddCall(calls, ReceiverChecker(member, plan.Settings), "@this", "this");
            }

            foreach (var parameter in plan.Parameters)
            {
                signature.Add(parameter.Type.ToDisplayString(TypeFormat) + " " + Identifier(parameter.Name));
                AddCall(calls, ParameterChecker(member, parameter, plan.Settings), Identifier(parameter.Name), parameter.Name);
            }

            var typeParameters = member.TypeParameters.IsEmpty ? string.Empty : "<" + string.Join(", ", member.TypeParameters.Select(t => Identifier(t.Name))) + ">";
            _guards.Append("        /// <summary>The entry guard of <c>").Append(System.Security.SecurityElement.Escape(member.ToDisplayString()))
                .Append("</c>: checks the facts its proof assumes where it starts.</summary>\n")
                .Append("        [global::System.Diagnostics.Conditional(\"").Append(Symbol).Append("\")]\n")
                .Append("        ").Append(Axiom).Append('\n')
                .Append("        internal static void ").Append(plan.Name).Append(typeParameters)
                .Append('(').Append(string.Join(", ", signature)).Append(')').Append(Constraints(member.TypeParameters)).Append('\n')
                .Append("        {\n");
            if (calls.Count > 0)
            {
                _guards.Append("#if ").Append(Symbol).Append('\n')
                    .Append("            var w = new ").Append(CheckType).Append('(').Append(Literal(MemberName(member))).Append(", typeof(").Append(ClassName).Append("));\n")
                    .Append("            try\n            {\n");
                foreach (var call in calls)
                {
                    _guards.Append("                ").Append(call).Append('\n');
                }

                _guards.Append("            }\n            finally\n            {\n                w.End();\n            }\n")
                    .Append("#endif\n");
            }

            _guards.Append("        }\n\n");
        }

        private static void AddCall(List<string> calls, Checker checker, string argument, string path)
        {
            if (checker.Emitted)
            {
                calls.Add(checker.Name + checker.TypeArguments + "(" + argument + ", " + Literal(path) + ", w);");
            }
        }

        private static string MemberName(IMethodSymbol member) =>
            member.ContainingType.Name + "." + (member.MethodKind == MethodKind.Constructor ? member.ContainingType.Name : member.Name);

        /// <summary>The checker of <paramref name="key"/>, planned when first asked for.</summary>
        private Checker Get(CheckerKey key)
        {
            if (_checkers.TryGetValue(key, out var found))
            {
                return found;
            }

            var checker = new Checker(key, _order.Count);
            _checkers.Add(key, checker);
            _order.Add(checker);
            FillUnlessItGrows(checker);
            return checker;
        }

        private readonly List<ITypeSymbol> _path = [];

        private int _larger;

        /// <summary>A type that holds an ever larger type of itself has no last checker: its guard is refused (#366).</summary>
        private void FillUnlessItGrows(Checker checker)
        {
            if (_path.Count == 0)
            {
                _larger = 0;
            }

            var type = checker.Key.Type;
            if (RuledShape.GrowsPastTheWalk(type, _path, ref _larger))
            {
                checker.Endless = RuledShape.ToldOfGrowth(type, _path);
                return;
            }

            _path.Add(type);
            Fill(checker);
            _path.RemoveAt(_path.Count - 1);
        }

        /// <summary>Plans what <paramref name="checker"/> checks: the facts of its place and its type, and its parts.</summary>
        private void Fill(Checker checker)
        {
            var key = checker.Key;
            var type = key.Type;
            if (key.Owner is { } owner)
            {
                checker.TypeArguments = "<" + string.Join(", ", owner.TypeParameters.Select(t => Identifier(t.Name))) + ">";
            }

            checker.Nameable = IsNameable(type);
            var shape = CageEntryContract.Describe(type, key.Settings);
            var covered = Covered(type);
            checker.Own.AddRange(shape.Own.Where(f => !(f == CageEntryFact.Invariant && (key.OmitInvariant || RulesAreDropped(type))) && !WasRead(f, type, key.Read)));
            foreach (var part in shape.Parts)
            {
                var read = ReadOfPart(part, key.Read, covered);
                var nonNull = !part.AllowsNull && !read.HasFlag(BuiltRead.NotNull) && CageEntryContract.IsNonNull(part.Type, part.Declared);
                var nonDefault = part.NonDefaultMember && !read.HasFlag(BuiltRead.Array);
                var child = Get(new CheckerKey(part.Type, nonNull, nonDefault, key.Settings, OwnerOf(part.Type, key.Owner), Read: read));
                checker.Parts.Add((part, child));
            }
        }

        /// <summary>The generic member whose type parameters <paramref name="type"/> mentions, if any: its checker is generic too.</summary>
        private static IMethodSymbol? OwnerOf(ITypeSymbol type, IMethodSymbol? owner) =>
            owner is not null && Mentions(type, owner) ? owner : null;

        private static bool Mentions(ITypeSymbol type, IMethodSymbol owner) => type switch
        {
            ITypeParameterSymbol parameter => SymbolEqualityComparer.Default.Equals(parameter.DeclaringMethod, owner),
            IArrayTypeSymbol array => Mentions(array.ElementType, owner),
            INamedTypeSymbol named => named.TypeArguments.Any(a => Mentions(a, owner)) || (named.ContainingType is { } outer && Mentions(outer, owner)),
            _ => false,
        };

        /// <summary>Works out which checkers check anything: a fact of their own, or a part whose checker does.</summary>
        private void Settle()
        {
            bool changed;
            do
            {
                changed = false;
                foreach (var checker in _order.Where(c => !c.NonEmpty && c.ChecksAnything()))
                {
                    checker.NonEmpty = true;
                    changed = true;
                }
            }
            while (changed);
        }

        /// <summary>The parts with facts the guard cannot reach from <paramref name="checker"/>'s value, at <paramref name="path"/>.</summary>
        private void CollectGaps(Checker checker, string path, HashSet<Checker> visited, List<string> gaps)
        {
            if (checker.Endless is { } endless && !gaps.Contains(endless))
            {
                gaps.Add(endless);
            }

            if (!checker.Emitted || !visited.Add(checker))
            {
                return;
            }

            foreach (var fact in checker.Own.Where(f => !IsWritten(f)))
            {
                gaps.Add($"`{path}`: the guard has no check of the fact `{fact}` of `{checker.Key.Type.ToDisplayString()}`");
            }

            foreach (var rule in checker.Own.Select(f => RuleProblem(checker.Key.Type, f)).OfType<string>())
            {
                gaps.Add($"`{path}`: {rule}");
            }

            foreach (var (part, child) in checker.Parts.Where(p => p.Child.NonEmpty))
            {
                var partPath = path + part.Suffix;
                if (ReadProblem(checker.Key.Type, part, child) is { } problem && !gaps.Exists(g => g.EndsWith(problem, StringComparison.Ordinal)))
                {
                    gaps.Add($"`{partPath}`: {problem}");
                }

                CollectGaps(child, partPath, visited, gaps);
            }
        }

        /// <summary>
        /// Why the guard may not run the rule of <paramref name="fact"/> of <paramref name="type"/>, or null when it may. A guard
        /// runs no code it does not own but proved rules: proved code writes no state (<c>VER001</c>) and calls nothing that is
        /// not proved (<c>VER006</c>), so a rule cannot change what the guard has checked. An <c>[Invariant]</c> member must be
        /// proved; an <c>IsValid</c> is checked as the type's rule unless it is marked as not proved.
        /// </summary>
        private static string? RuleProblem(ITypeSymbol type, CageEntryFact fact)
        {
            if (fact == CageEntryFact.Invariant && SmtTypeSystem.GetInvariantMembers(type).FirstOrDefault(m => !IsProvedRule(m)) is { } unproved)
            {
                return $"the guard would run `{type.Name}.{unproved.Name}`, an `[Invariant]` member that is not proved, which may change what the guard checked";
            }

            if (fact == CageEntryFact.Invariant && SmtTypeSystem.GetInvariantMembers(type).FirstOrDefault(m => MayBeOverridden(type, m)) is { } open)
            {
                return $"the guard would run `{type.Name}.{open.Name}`, an `[Invariant]` member a derived type may override with code that is not proved";
            }

            if (fact == CageEntryFact.Invariant && SmtTypeSystem.GetInvariantMembers(type).FirstOrDefault(m => !BindsTo(type, m)) is { } replaced)
            {
                return $"the guard would run the `{replaced.Name}` of `{type.Name}`, which overrides or hides the `[Invariant]` member `{replaced.ContainingType.Name}.{replaced.Name}`";
            }

            if (fact == CageEntryFact.TypeRule && SmtTypeSystem.TryGetIsValidMethod(type, out var isValid) && isValid is not null &&
                !VerifiableSymbolHelpers.IsProved(isValid))
            {
                return $"the guard would run `{type.Name}.IsValid`, which is not proved, and which may change what the guard checked";
            }

            return null;
        }

        /// <summary>Whether the rule <paramref name="member"/> is proved, the getter of a property included.</summary>
        private static bool IsProvedRule(ISymbol member) =>
            VerifiableSymbolHelpers.IsProved(member) && (member is not IPropertySymbol { GetMethod: { } getter } || VerifiableSymbolHelpers.IsProved(getter));

        /// <summary>
        /// Whether a call of <paramref name="member"/> by its name on a value of <paramref name="type"/> runs that member: the
        /// first member of that name from <paramref name="type"/> up its base types is <paramref name="member"/> itself, not
        /// an override (which a value of a sealed type runs) or a member of any kind that hides it (a field, a static member).
        /// </summary>
        private static bool BindsTo(ITypeSymbol type, ISymbol member)
        {
            for (var cur = type as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
            {
                var found = cur.GetMembers(member.Name).FirstOrDefault(m => m is not IMethodSymbol { Parameters.IsEmpty: false });
                if (found is not null)
                {
                    return SymbolEqualityComparer.Default.Equals(found.OriginalDefinition, member.OriginalDefinition);
                }
            }

            return false;
        }

        /// <summary>Whether a call of <paramref name="member"/> on a value of <paramref name="type"/> may run an override.</summary>
        private static bool MayBeOverridden(ITypeSymbol type, ISymbol member) =>
            (member.IsVirtual || member.IsAbstract || member.IsOverride) && !member.IsSealed && !type.IsSealed && !type.IsValueType;

        /// <summary>Whether the guard writes a check of <paramref name="fact"/> of a value's type (<see cref="WriteChecker"/>).</summary>
        private static bool IsWritten(CageEntryFact fact) =>
            fact is CageEntryFact.ClosedEnum or CageEntryFact.NonDefaultArray or CageEntryFact.TypeRule or CageEntryFact.Invariant;

        /// <summary>Why the guard cannot read <paramref name="part"/> of a value of <paramref name="type"/> and check it, or null when it can.</summary>
        private string? ReadProblem(ITypeSymbol type, ValuePart part, Checker child)
        {

            if (!child.Nameable)
            {
                return $"its type `{child.Key.Type.ToDisplayString()}` cannot be named in the guard";
            }

            if (part.Kind == ValuePartKind.FrameworkItem && FrameworkItemsOf((INamedTypeSymbol)type, part.Index) == FrameworkItemsRead.None)
            {
                return $"the guard cannot read the items of `{type.ToDisplayString()}` without running code that is not its own (an interface's or a wrapper's enumerator, a memory manager)";
            }

            if (part is { Kind: ValuePartKind.Field, Member: IFieldSymbol field } && FieldRead(type, field) is null)
            {
                return $"the guard cannot read `{field.ContainingType.Name}.{CageEntryContract.FieldName(field)}`";
            }

            return null;
        }

        /// <summary>Whether <paramref name="type"/> can be written in the guard class, nested in the holder.</summary>
        private bool IsNameable(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => IsNameable(array.ElementType),
            INamedTypeSymbol { IsAnonymousType: false } named when named.TypeKind != TypeKind.Error =>
                compilation.IsSymbolAccessibleWithin(named.OriginalDefinition, holder) && named.TypeArguments.All(IsNameable) &&
                (named.ContainingType is null || IsNameable(named.ContainingType)),
            _ => false,
        };

        /// <summary>The text of the file: the guards, and the checkers that check anything, in the holder's declarations.</summary>
        public string Text()
        {
            var body = new StringBuilder();
            body.Append(_guards).Append(_built);
            var checkers = _order.Where(c => c.Emitted).ToList();

            // The construction check is compiled in every build, so what it reads through the helpers is too.
            var built = _built.ToString();
            var helpersAlways = built.Contains("Rule(") && built.Contains(", typeof(") || built.Contains("Field<") || built.Contains("IsValid(typeof(");
            if (helpersAlways)
            {
                body.Append(Helpers);
            }

            if (checkers.Count > 0)
            {
                body.Append("#if ").Append(Symbol).Append('\n');
                foreach (var checker in checkers)
                {
                    WriteChecker(body, checker);
                }

                body.Append(helpersAlways ? string.Empty : Helpers).Append("#endif\n");
            }

            return Wrap(body.ToString());
        }

        /// <summary>The file around <paramref name="members"/>: the namespace, the holder's declarations and the guard class.</summary>
        private string Wrap(string members)
        {
            var chain = new List<INamedTypeSymbol>();
            for (INamedTypeSymbol? cur = holder; cur is not null; cur = cur.ContainingType)
            {
                chain.Insert(0, cur);
            }

            var text = new StringBuilder();
            text.Append("// <auto-generated />\n#nullable enable\n");
            if (!holder.ContainingNamespace.IsGlobalNamespace)
            {
                text.Append("namespace ").Append(holder.ContainingNamespace.ToDisplayString()).Append('\n').Append("{\n");
            }

            foreach (var type in chain)
            {
                text.Append(Declaration(type)).Append("\n{\n");
            }

            text.Append("    /// <summary>The entry guards of this type's members (#323), generated: see <c>VerifiableRuntimeBoundaryChecks</c>.</summary>\n")
                .Append("    private static class ").Append(ClassName).Append("\n    {\n")
                .Append(members)
                .Append("    }\n");
            foreach (var unused in chain)
            {
                text.Append("}\n");
            }

            if (!holder.ContainingNamespace.IsGlobalNamespace)
            {
                text.Append("}\n");
            }

            return text.ToString();
        }

        private static string RecordKeyword(INamedTypeSymbol type) => type.IsValueType ? "record struct" : "record";

        private static string Declaration(INamedTypeSymbol type)
        {
            var modifiers = new List<string>();
            if (type.IsStatic)
            {
                modifiers.Add("static");
            }

            if (type.TypeKind == TypeKind.Struct && type.IsReadOnly)
            {
                modifiers.Add("readonly");
            }

            if (type.IsRefLikeType)
            {
                modifiers.Add("ref");
            }

            modifiers.Add("partial");
            var kind = type.IsValueType ? "struct" : "class";
            var keyword = type.IsRecord ? RecordKeyword(type) : kind;
            var typeParameters = type.TypeParameters.IsEmpty ? string.Empty : "<" + string.Join(", ", type.TypeParameters.Select(t => Identifier(t.Name))) + ">";
            return string.Join(" ", modifiers) + " " + keyword + " " + Identifier(type.Name) + typeParameters;
        }

        /// <summary>Reflection for the parts and rules the guard class may not read directly (private members of other types).</summary>
        private const string Helpers =
            "        " + Axiom + "\n" +
            "        private static T Field<T>(object owner, global::System.Type declaring, string name) =>\n" +
            "            (T)declaring.GetField(name, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly)!.GetValue(owner)!;\n" +
            "        " + Axiom + "\n" +
            "        private static bool Rule(object owner, global::System.Type declaring, string name, bool property) =>\n" +
            "            property\n" +
            "                ? (bool)declaring.GetProperty(name, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly)!.GetValue(owner)!\n" +
            "                : (bool)declaring.GetMethod(name, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly, global::System.Type.EmptyTypes)!.Invoke(owner, null)!;\n" +
            "        " + Axiom + "\n" +
            "        private static bool IsValid(global::System.Type alias, global::System.Type underlying, object? value) =>\n" +
            "            (bool)alias.GetMethod(\"IsValid\", global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly, null, new[] { underlying }, null)!.Invoke(null, new[] { value })!;\n";

        /// <summary>Writes the checker method of <paramref name="checker"/>.</summary>
        private void WriteChecker(StringBuilder text, Checker checker)
        {
            var key = checker.Key;
            var type = key.Type;
            var display = type.ToDisplayString(TypeFormat);
            text.Append("        ").Append(Axiom).Append('\n')
                .Append("        private static void ").Append(checker.Name).Append(checker.TypeArguments)
                .Append('(').Append(display).Append(" v, string p, ").Append(CheckType).Append(" w)")
                .Append(key.Owner is { } owner ? Constraints(owner.TypeParameters) : string.Empty).Append('\n')
                .Append("        {\n");
            WritePlace(text, checker);
            foreach (var fact in checker.Own.Where(f => f is CageEntryFact.ClosedEnum or CageEntryFact.NonDefaultArray))
            {
                WriteOwnFact(text, fact, type);
            }

            foreach (var (part, child) in checker.Parts.Where(p => p.Child.Emitted && ReadProblem(type, p.Part, p.Child) is null))
            {
                WritePart(text, checker, part, child);
            }

            foreach (var fact in checker.Own.Where(f => f is CageEntryFact.TypeRule or CageEntryFact.Invariant))
            {
                WriteRule(text, fact, type);
            }

            if (key.Type.IsReferenceType)
            {
                text.Append("            w.Exit(v, ").Append(checker.Number.ToString(CultureInfo.InvariantCulture)).Append(");\n");
            }

            text.Append("        }\n\n");
        }

        /// <summary>The checks of the place: not null, not a default array, and, for an object, that it is checked once.</summary>
        private static void WritePlace(StringBuilder text, Checker checker)
        {
            var key = checker.Key;
            if (CanBeNull(key.Type))
            {
                text.Append(key.NonNull
                    ? "            if (v is null) { w.Fail(p, " + Literal(CageEntryContract.StatementTail(CageEntryFact.NonNull, key.Type)) + "); return; }\n"
                    : "            if (v is null) { return; }\n");
            }

            text.Append(key.Type.IsReferenceType
                ? "            if (!w.Enter(v, " + checker.Number.ToString(CultureInfo.InvariantCulture) + ")) { return; }\n"
                : "            w.Step();\n");

            if (key.NonDefault && VerifiableSymbolHelpers.IsImmutableArrayType(key.Type))
            {
                text.Append("            if (v.IsDefault) { w.Fail(p, ").Append(Literal(CageEntryContract.StatementTail(CageEntryFact.NonDefaultArray, key.Type, fromMember: true))).Append("); }\n");
            }
        }

        private static bool CanBeNull(ITypeSymbol type) =>
            type.IsReferenceType || type is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false };

        private static void WriteOwnFact(StringBuilder text, CageEntryFact fact, ITypeSymbol type)
        {
            var tail = Literal(CageEntryContract.StatementTail(fact, type));
            if (fact == CageEntryFact.NonDefaultArray)
            {
                text.Append("            if (v.IsDefault) { w.Fail(p, ").Append(tail).Append("); }\n");
                return;
            }

            text.Append("            if (!global::System.Enum.IsDefined<").Append(type.ToDisplayString(TypeFormat)).Append(">(v)) { w.Fail(p, ").Append(tail).Append("); }\n");
        }

        /// <summary>The checks of one part: its value, read from <c>v</c>, given to its checker.</summary>
        private void WritePart(StringBuilder text, Checker checker, ValuePart part, Checker child)
        {
            var type = checker.Key.Type;
            var call = child.Name + child.TypeArguments;
            var path = "p + " + Literal(part.Suffix);
            switch (part.Kind)
            {
                case ValuePartKind.Payload:
                    text.Append("            if (v.HasValue) { ").Append(call).Append("(v.GetValueOrDefault(), p, w); }\n");
                    break;
                case ValuePartKind.Element when VerifiableSymbolHelpers.IsImmutableArrayType(type):
                    var number = checker.Number.ToString(CultureInfo.InvariantCulture);
                    text.Append("            if (!v.IsDefault && w.Enter(global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsArray(v)!, ").Append(number).Append(")) { ")
                        .Append("var q = ").Append(path).Append("; foreach (var e in v) { ").Append(call).Append("(e, q, w); } ")
                        .Append("w.Exit(global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsArray(v)!, ").Append(number).Append("); }\n");
                    break;
                case ValuePartKind.Element:
                    text.Append("            { var q = ").Append(path).Append("; foreach (var e in v) { ").Append(call).Append("(e, q, w); } }\n");
                    break;
                case ValuePartKind.SuccessValue:
                    text.Append("            if (v.IsSuccess) { ").Append(call).Append("(v.Value, ").Append(path).Append(", w); }\n");
                    break;
                case ValuePartKind.TupleElement:
                    text.Append("            ").Append(call).Append("(v.Item").Append((part.Index + 1).ToString(CultureInfo.InvariantCulture)).Append(", ").Append(path).Append(", w);\n");
                    break;
                case ValuePartKind.AliasValue:
                    text.Append("            ").Append(call).Append("(v.Value, ").Append(path).Append(", w);\n");
                    break;
                case ValuePartKind.Case:
                    text.Append("            if (v is ").Append(part.Type.ToDisplayString(TypeFormat)).Append(" c").Append(child.Number.ToString(CultureInfo.InvariantCulture)).Append(") { ")
                        .Append(call).Append("(c").Append(child.Number.ToString(CultureInfo.InvariantCulture)).Append(", p, w); }\n");
                    break;
                case ValuePartKind.FrameworkItem:
                    text.Append(FrameworkItems((INamedTypeSymbol)type, part.Index, call, path));
                    break;
                default:
                    text.Append("            ").Append(call).Append('(').Append(FieldRead(type, (IFieldSymbol)part.Member!)!).Append(", ").Append(path).Append(", w);\n");
                    break;
            }
        }

        /// <summary>
        /// The code that gives each item of the framework collection <c>v</c> that is of its type argument
        /// <paramref name="index"/> to <paramref name="call"/>, or a comment when its items cannot be read (a gap, reported).
        /// </summary>
        private static string FrameworkItems(INamedTypeSymbol type, int index, string call, string path) => FrameworkItemsOf(type, index) switch
        {
            FrameworkItemsRead.PairPart => "            " + call + "(v." + (index == 0 ? "Key" : "Value") + ", " + path + ", w);\n",
            FrameworkItemsRead.EachPair => "            { var q = " + path + "; foreach (var e in v) { " + call + "(e." + (index == 0 ? "Key" : "Value") + ", q, w); } }\n",
            FrameworkItemsRead.Each => "            { var q = " + path + "; foreach (var e in v) { " + call + "(e, q, w); } }\n",
            _ => string.Empty,
        };

        /// <summary>The expression that reads <paramref name="field"/> of <c>v</c>, a value of <paramref name="type"/>, or null when it cannot be read.</summary>
        private string? FieldRead(ITypeSymbol type, IFieldSymbol field)
        {
            // Through the property only when its getter is the compiler's (it returns the field): a getter with a body is code
            // the guard does not own, so the field is read directly.
            if (field.AssociatedSymbol is IPropertySymbol { IsIndexer: false, IsVirtual: false, IsOverride: false, IsAbstract: false, GetMethod: { } getter } property &&
                !IsObsolete(property) &&
                IsCompilerGetter(getter) && compilation.IsSymbolAccessibleWithin(getter, holder, type))
            {
                return "v." + Identifier(property.Name);
            }

            if (field.AssociatedSymbol is null && !IsObsolete(field) && compilation.IsSymbolAccessibleWithin(field, holder, type))
            {
                return "v." + Identifier(field.Name);
            }

            return IsNameable(field.Type) && IsNameable(field.ContainingType) && !field.Type.IsRefLikeType
                ? "Field<" + field.Type.ToDisplayString(TypeFormat) + ">(v, typeof(" + field.ContainingType.ToDisplayString(TypeFormat) + "), " + Literal(field.MetadataName) + ")"
                : null;
        }

        /// <summary>Whether <paramref name="getter"/> is written by the compiler: an auto-property's <c>get;</c> or a record's positional property.</summary>
        private static bool IsCompilerGetter(IMethodSymbol getter) =>
            getter.DeclaringSyntaxReferences.Length > 0 &&
            getter.DeclaringSyntaxReferences.All(r => r.GetSyntax() is ParameterSyntax or AccessorDeclarationSyntax { Body: null, ExpressionBody: null });

        /// <summary>A rule of the type (its <c>IsValid</c>, its <c>[Invariant]</c> members), after its parts: a rule that throws does not hold.</summary>
        private void WriteRule(StringBuilder text, CageEntryFact fact, ITypeSymbol type)
        {
            var tail = Literal(CageEntryContract.StatementTail(fact, type));
            var condition = fact == CageEntryFact.TypeRule ? IsValidCall(type, "v") : string.Join(" && ", SmtTypeSystem.GetInvariantMembers(type).Select(m => InvariantCall(type, m, "v")));
            text.Append("            try { if (!(").Append(condition).Append(")) { w.Fail(p, ").Append(tail).Append("); } }\n")
                .Append("            catch (global::Verifiable.Contracts.PreconditionViolationException) { throw; }\n")
                .Append("            catch (global::System.Exception e) { w.Fail(p, ").Append(tail).Append(", e); }\n");
        }

        /// <summary>
        /// The call of the type rule of <paramref name="type"/>: its <c>IsValid</c> that takes the underlying value, directly, or
        /// through reflection by that exact signature (another <c>IsValid</c> may overload it) when the guard may not call it.
        /// </summary>
        private string IsValidCall(ITypeSymbol type, string v)
        {
            var display = type.ToDisplayString(TypeFormat);
            if (SmtTypeSystem.TryGetIsValidMethod(type, out var isValid) && isValid is not null && !IsObsolete(isValid) && compilation.IsSymbolAccessibleWithin(isValid, holder))
            {
                return display + ".IsValid(" + v + ".Value)";
            }

            SmtTypeSystem.TryGetConstrainedUnderlying(type, out var underlying);
            var signature = underlying is not null && IsNameable(underlying) ? "typeof(" + underlying.ToDisplayString(TypeFormat) + ")" : v + ".Value.GetType()";
            return "IsValid(typeof(" + display + "), " + signature + ", " + v + ".Value)";
        }

        private string InvariantCall(ITypeSymbol type, ISymbol member, string v)
        {
            if (!IsObsolete(member) && compilation.IsSymbolAccessibleWithin(member, holder, type))
            {
                return v + "." + Identifier(member.Name) + (member is IMethodSymbol ? "()" : string.Empty);
            }

            return "Rule(" + v + ", typeof(" + member.ContainingType.ToDisplayString(TypeFormat) + "), " + Literal(member.MetadataName) + ", " + (member is IPropertySymbol ? "true" : "false") + ")";
        }

        private static bool IsObsolete(ISymbol member) =>
            member.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "ObsoleteAttribute", StringComparison.Ordinal));

        /// <summary>A C# string literal of <paramref name="text"/>.</summary>
        private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

        /// <summary>A parameter name as C# code.</summary>
        private static string Identifier(string name) =>
            SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.UnderscoreToken ? "@" + name : name;

        /// <summary>The type-parameter constraint clauses of <paramref name="typeParameters"/>, as C# code.</summary>
        private static string Constraints(IEnumerable<ITypeParameterSymbol> typeParameters)
        {
            var text = new StringBuilder();
            foreach (var parameter in typeParameters)
            {
                var clauses = ConstraintClauses(parameter);
                if (clauses.Count > 0)
                {
                    text.Append(" where ").Append(Identifier(parameter.Name)).Append(" : ").Append(string.Join(", ", clauses));
                }
            }

            return text.ToString();
        }

        private static List<string> ConstraintClauses(ITypeParameterSymbol parameter)
        {
            var clauses = new List<string>();
            if (parameter.HasUnmanagedTypeConstraint)
            {
                clauses.Add("unmanaged");
            }
            else if (parameter.HasValueTypeConstraint)
            {
                clauses.Add("struct");
            }
            else if (parameter.HasReferenceTypeConstraint)
            {
                clauses.Add(parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
            }
            else if (parameter.HasNotNullConstraint)
            {
                clauses.Add("notnull");
            }

            clauses.AddRange(parameter.ConstraintTypes.Select(t => t.ToDisplayString(TypeFormat)));
            if (parameter.HasConstructorConstraint && !parameter.HasValueTypeConstraint)
            {
                clauses.Add("new()");
            }

            return clauses;
        }

        /// <summary>How the items of a framework collection that are of one of its type arguments are read.</summary>
        private enum FrameworkItemsRead
        {
            /// <summary>They cannot be.</summary>
            None,

            /// <summary>The <c>Key</c> or <c>Value</c> of a <c>KeyValuePair</c>.</summary>
            PairPart,

            /// <summary>The <c>Key</c> or <c>Value</c> of each pair a dictionary enumerates.</summary>
            EachPair,

            /// <summary>Each item the collection enumerates (a span, a list, a set, a stack, a queue).</summary>
            Each,
        }

        private static FrameworkItemsRead FrameworkItemsOf(INamedTypeSymbol type, int index)
        {
            var definition = Verifiable.Shared.CheckedCodeRules.FrameworkName(type.OriginalDefinition);
            if (definition is "System.Collections.Generic.KeyValuePair<TKey, TValue>")
            {
                return FrameworkItemsRead.PairPart;
            }

            // Only collections whose enumeration runs no code of the program: a guard must not call a user's GetEnumerator
            // (an interface, a wrapper over a user's list) or a memory manager's GetSpan (Memory<T>.Span), which could change
            // what it has checked. Other collections are gaps.
            if (definition is null || !OwnedEnumerations.Contains(definition))
            {
                return FrameworkItemsRead.None;
            }

            if (type.TypeArguments.Length == 2 && Enumerates(type, PairOf(type)))
            {
                return FrameworkItemsRead.EachPair;
            }

            return type.TypeArguments.Length == 1 && index == 0 && (definition is "System.ReadOnlySpan<T>" or "System.Span<T>" || Enumerates(type, type.TypeArguments[0]))
                ? FrameworkItemsRead.Each
                : FrameworkItemsRead.None;
        }

        /// <summary>
        /// The framework collections whose own non-virtual <c>GetEnumerator</c> reads their storage and runs no code of the
        /// program (no comparer, no user collection under them), so a guard may enumerate them.
        /// </summary>
        private static readonly ImmutableHashSet<string> OwnedEnumerations = ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "System.ReadOnlySpan<T>",
            "System.Span<T>",
            "System.ArraySegment<T>",
            "System.Collections.Generic.List<T>",
            "System.Collections.Generic.HashSet<T>",
            "System.Collections.Generic.Queue<T>",
            "System.Collections.Generic.Stack<T>",
            "System.Collections.Generic.Dictionary<TKey, TValue>",
            "System.Collections.Immutable.ImmutableList<T>",
            "System.Collections.Immutable.ImmutableHashSet<T>",
            "System.Collections.Immutable.ImmutableSortedSet<T>",
            "System.Collections.Immutable.ImmutableQueue<T>",
            "System.Collections.Immutable.ImmutableStack<T>",
            "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>",
            "System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>");

        /// <summary>The <c>KeyValuePair</c> of the two type arguments of <paramref name="type"/>, as a dictionary enumerates them.</summary>
        private static ITypeSymbol? PairOf(INamedTypeSymbol type) =>
            type.AllInterfaces.Concat([type])
                .Select(i => i is { Name: "IEnumerable", TypeArguments.Length: 1 } ? i.TypeArguments[0] : null)
                .OfType<INamedTypeSymbol>()
                .FirstOrDefault(p => p.Name == "KeyValuePair" && p.TypeArguments.Length == 2 &&
                                     SymbolEqualityComparer.Default.Equals(p.TypeArguments[0], type.TypeArguments[0]) &&
                                     SymbolEqualityComparer.Default.Equals(p.TypeArguments[1], type.TypeArguments[1]));

        /// <summary>Whether <paramref name="type"/> is or implements <c>IEnumerable&lt;<paramref name="item"/>&gt;</c>.</summary>
        private static bool Enumerates(INamedTypeSymbol type, ITypeSymbol? item) =>
            item is not null &&
            type.AllInterfaces.Concat([type]).Any(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
                SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], item));
    }

    /// <summary>The checker of a place: a value of a type, whether it is assumed not null and not a default array, under settings.</summary>
    private readonly record struct CheckerKey(ITypeSymbol Type, bool NonNull, bool NonDefault, CageEntrySettings Settings, IMethodSymbol? Owner, bool OmitInvariant = false, BuiltRead Read = BuiltRead.None)
    {
        public bool Equals(CheckerKey other) =>
            SymbolEqualityComparer.IncludeNullability.Equals(Type, other.Type) && NonNull == other.NonNull && NonDefault == other.NonDefault &&
            Settings == other.Settings && SymbolEqualityComparer.Default.Equals(Owner, other.Owner) && OmitInvariant == other.OmitInvariant && Read == other.Read;

        public override int GetHashCode() =>
            (SymbolEqualityComparer.Default.GetHashCode(Type) * 31 + (NonNull ? 1 : 0) * 7 + (NonDefault ? 1 : 0)) ^ Settings.GetHashCode();
    }

    /// <summary>What one checker checks.</summary>
    private sealed class Checker(CheckerKey key, int number)
    {
        public CheckerKey Key { get; } = key;

        /// <summary>Its number in the file, which names it and tells its visits apart at run time.</summary>
        public int Number { get; } = number;

        public string Name { get; } = "C" + number.ToString(CultureInfo.InvariantCulture);

        public string TypeArguments { get; set; } = string.Empty;

        public List<CageEntryFact> Own { get; } = [];

        public List<(ValuePart Part, Checker Child)> Parts { get; } = [];

        public bool NonEmpty { get; set; }

        /// <summary>Why its parts are not planned: its type grows as it nests.</summary>
        public string? Endless { get; set; }

        /// <summary>Whether its type can be written in the guard class.</summary>
        public bool Nameable { get; set; }

        /// <summary>Whether it is written: it checks something, and its type can be named.</summary>
        public bool Emitted => NonEmpty && Nameable;

        /// <summary>Whether it checks a fact of its own, or a part whose checker does.</summary>
        public bool ChecksAnything() => Endless is not null || ChecksItsPlace() || Own.Count > 0 || Parts.Exists(p => p.Child.NonEmpty);

        /// <summary>Whether it checks that its value is not null, or not a default array.</summary>
        private bool ChecksItsPlace() =>
            (Key.NonNull && CanBeNullType(Key.Type)) || (Key.NonDefault && VerifiableSymbolHelpers.IsImmutableArrayType(Key.Type));

        private static bool CanBeNullType(ITypeSymbol type) =>
            type.IsReferenceType || type is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false };
    }
}
