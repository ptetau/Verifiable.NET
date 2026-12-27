using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Query;

/// <summary>What <c>explain</c> says about one rule.</summary>
internal sealed record RuleInfo(
    string Id,
    string Title,
    string Category,
    string Severity,
    string Why,
    string Fix,
    string? Bad,
    string? Good,
    IReadOnlyList<string> CodeFixes);

/// <summary>
/// The rule catalogue behind <c>explain</c> (requirement R15). Titles, categories and severities come
/// from the analyzers' own descriptors; this adds why each rule exists, how to fix it, and a worked example.
/// </summary>
internal static class RuleCatalog
{
    private sealed record Text(string Why, string Fix, string? Bad, string? Good);

    private static readonly Dictionary<string, Text> Texts = new(StringComparer.Ordinal)
    {
        ["VER001"] = new(
            "A proof is about values. Mutable fields and shared mutable objects let other code change what the proof relied on, so it would no longer mean what it says.",
            "Make the type immutable: a readonly record struct or record with init-only members, and `with` expressions for changes. A type with an [Invariant] rule has an explicit constructor instead (VER010).",
            "[Verifiable]\npublic class Counter\n{\n    public int Count;\n    public void Increment() => Count++;\n}",
            "[Verifiable]\npublic readonly record struct Counter(int Count)\n{\n    public Counter Increment()\n    {\n        Spec.Requires(Count >= 0 && Count < 1000, \"Counters stay small.\");\n        return this with { Count = Count + 1 };\n    }\n}"),
        ["VER002"] = new(
            "Mutable collections can change behind a proof's back, and the prover models only immutable collections.",
            "Use ImmutableList, ImmutableArray or ImmutableDictionary.",
            "[Verifiable]\npublic static class Cart\n{\n    public static int Count(List<int> items) => items.Count;\n}",
            "[Verifiable]\npublic static class Cart\n{\n    public static int Count(ImmutableList<int> items) => items.Count;\n}"),
        ["VER003"] = new(
            "A constrained type is only trustworthy if every value of it passed IsValid. Building one any other way skips the check.",
            "Create values with the generated From or TryFrom, never `new` or `default`.",
            "var price = new Price();",
            "var price = Price.From(100m);"),
        ["VER004"] = new(
            "A proof must hold every time. Reading the clock, random numbers, GUIDs or the environment gives different answers on different runs.",
            "Pass the value in as a parameter, read in the calling shell (the code fix can hoist eligible reads).",
            "[Verifiable]\npublic static class Orders\n{\n    public static long Stamp() => DateTime.UtcNow.Ticks;\n}",
            "[Verifiable]\npublic static class Orders\n{\n    public static long Stamp(long nowTicks) => nowTicks;\n}"),
        ["VER005"] = new(
            "A throw is a hidden exit the prover cannot follow, so a proof about the result would not cover it. The same holds for try/catch, async code, lock, goto and local functions, and for a while, do or foreach loop with no Spec.LoopInvariant or Spec.Decreases, whose effect the prover cannot summarise.",
            "Return a Result<T, TError> (or another union) and let the caller decide. Annotate loops with Spec.LoopInvariant and Spec.Decreases, use a static method instead of a local function, and keep async and I/O in the shell. For a body not written yet, use Spec.Hole instead of throwing.",
            "[Verifiable]\npublic static class Accounts\n{\n    public static int Withdraw(int balance, int amount)\n    {\n        if (amount > balance) throw new InvalidOperationException();\n        return balance - amount;\n    }\n}",
            "[Verifiable]\npublic static class Accounts\n{\n    public static Result<int, string> Withdraw(int balance, int amount)\n    {\n        Spec.Requires(balance >= 0 && amount >= 0, \"Balances and amounts are not negative.\");\n        return amount > balance ? Result<int, string>.Fail(\"Insufficient funds.\") : Result<int, string>.Ok(balance - amount);\n    }\n}"),
        ["VER006"] = new(
            "A call into unverified code, or a virtual, dynamic, reflection or delegate call, has no contract the prover can rely on, so anything could happen there. A call into another assembly is refused too when that assembly could not export the callee's preconditions (it reported VER211), because proving the call against a weaker contract would be unsound.",
            "Mark the callee [Verifiable] (with contracts), call a verified method instead, or move the call to the shell around the pure core (the Sandwich split code fix). Pass data instead of delegates. For a callee in another assembly, make the helpers its precondition uses public there, or write the condition inline.",
            "public static class Helpers\n{\n    public static int Twice(int x) => x * 2;\n}\n\n[Verifiable]\npublic static class Calc\n{\n    public static int F(int x) => Helpers.Twice(x);\n}",
            "[Verifiable]\npublic static class Helpers\n{\n    public static int Twice(int x)\n    {\n        Spec.Requires(x >= -1000 && x <= 1000, \"Small inputs.\");\n        return x * 2;\n    }\n}\n\n[Verifiable]\npublic static class Calc\n{\n    public static int F(int x)\n    {\n        Spec.Requires(x >= -1000 && x <= 1000, \"Small inputs.\");\n        return Helpers.Twice(x);\n    }\n}"),
        ["VER007"] = new(
            "Some values stand for work that must happen exactly once, such as a command that must reach the database. Dropping or reusing one loses or repeats that work.",
            "Consume every [MustConsume] value exactly once on every path, or pass it to a method marked [ConsumesObligation].",
            null, null),
        ["VER008"] = new(
            "A proved member is proved as if its inputs keep the cage entry contract (its preconditions, non-null references, valid aliased and [Invariant] values, closed enums, non-default arrays). Unproved code that may break it lets invalid input reach proved code. In proved code, a default of a [TypeAlias]/[Refined] value skips IsValid and is refused in every build.",
            "Route external calls through a generated [InboundPort] wrapper (`*Port`) or validate payloads with `*Gate.TryMarshal(...)`, and pass values that certainly keep the contract.",
            null, null),
        ["VER009"] = new(
            "With VerifiableRuntimeBoundaryChecks, the build promises that the facts a proof assumes where a proved member starts (non-null references, declared enum members, non-default [NonDefault] arrays, valid aliased values and [Invariant] rules, of every part) are checked there at run time, by the member's generated entry guard. A member without its guard, or with a call that is not the generated guard, would run on facts nobody checked.",
            "Make the type partial and start the member with the call the message gives (`VerifiableEntry.Member(this, a, b);`); give an expression-bodied member a block body. The guard is generated, and its calls are removed from builds without the property.",
            Bad: null, Good: null),
        ["VER010"] = new(
            "A rule that only proved code is held to does not hold for a value unproved code builds or changes: `new`, `with`, JSON or an initializer make it without running the rule. An explicit constructor that ends with VerifiableEntry.Built(this) runs it every time. An error (a warning in [VerifiableCandidate] code) where the type's own declaration or code lets a value skip the check; information where the type only keeps the full check at entry, as for a member no rule reads.",
            "Do what each reason of the message says: most often make the type partial, give it a constructor that ends with `VerifiableEntry.Built(this);`, and make the members the rule reads get-only. `verifiable-query fix --rule VER010` writes it where that keeps what the code does.",
            Bad: null, Good: null),
        ["VER101"] = new(
            "A contract the prover cannot translate would be silently ignored, so it is reported instead.",
            "Rewrite the contract with supported pure expressions, move a misplaced Spec.Requires to the top of the method, or split it into helpers.",
            "public static int F(int x)\n{\n    var y = x + 1;\n    Spec.Requires(x > 0 && x < 1000, \"Small and positive.\");\n    return y;\n}",
            "public static int F(int x)\n{\n    Spec.Requires(x > 0 && x < 1000, \"Small and positive.\");\n    var y = x + 1;\n    return y;\n}"),
        ["VER102"] = new(
            "Z3 found concrete inputs that break a contract, an invariant, or a safety check such as overflow. The counterexample shows them.",
            "Strengthen the preconditions or correct the body so the contract holds on every path.",
            "public static int Discount(int price)\n{\n    Spec.Requires(price >= 0 && price <= 1000, \"Small prices.\");\n    Spec.Ensures<int>(r => r < price, \"Always cheaper.\");\n    return price - price / 10;\n}",
            "public static int Discount(int price)\n{\n    Spec.Requires(price >= 0 && price <= 1000, \"Small prices.\");\n    Spec.Ensures<int>(r => r <= price, \"Never dearer.\");\n    return price - price / 10;\n}"),
        ["VER103"] = new(
            "The solver gave up (unknown or timeout). That is never counted as a proof.",
            "Split the obligation named in the diagnostic, add a helper with its own contract, add loop invariants, or raise --timeout.",
            null, null),
        ["VER104"] = new(
            "Without Z3 nothing can be proved, and unchecked code must not pass as verified.",
            "Reference Verifiable.NET (which includes Verifiable.Z3), run `verifiable-query tools install z3`, or set VERIFIABLE_Z3_PATH. To build without proofs on purpose, set <VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>.",
            null, null),
        ["VER105"] = new(
            "When a method's assumptions (its Spec.Requires and the rules of its parameter types) contradict each other, it can never be called and every goal is trivially true, so its proofs would mean nothing. The same holds for a type whose own rules (IsValid, [Invariant]) admit no value. Checked even when there is nothing else to prove, and for a Spec.Hole body.",
            "Fix the contradictory rules the diagnostic names (by clause ID where they have one): a Spec.Requires, a type's IsValid or [Invariant], or a callee guarantee.",
            "public static int F(int x)\n{\n    Spec.Requires(x > 5 && x < 3, \"Impossible.\");\n    Spec.Ensures<int>(r => r == x, \"Returns its input.\");\n    return x;\n}",
            "public static int F(int x)\n{\n    Spec.Requires(x > 3 && x < 5, \"Possible.\");\n    Spec.Ensures<int>(r => r == x, \"Returns its input.\");\n    return x;\n}"),
        ["VER106"] = new(
            "Z3 could not tell whether the assumptions of a method (or the rules of a type) can all hold, so the proofs might be vacuous.",
            "Simplify the contracts the method relies on (or the type's rules), or split it into helpers.",
            null, null),
        ["VER107"] = new(
            "A project or file lowered a proof diagnostic (VER101-VER106) or another Verifiable error (a hole, a changed locked contract, a gatekeeper rule) below an error, with <NoWarn>, a ruleset, an .editorconfig or .globalconfig severity, #pragma warning disable or [SuppressMessage]. Unproved code would then build as if it were proved.",
            "Remove the setting the message names. Use [Unverifiable] to leave code out of verification on purpose. A project that must weaken a check for a while (during a migration, say) sets <VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>, which makes VER107 a warning that still lists every weakening.",
            null, null),
        ["VER108"] = new(
            "Other assemblies believe a library's [VerifiableContractMetadata] entries: its contracts, and which members its build checked. Only the Verifiable generators write them; one written in source, or a file in source at a generator's output path posing as generated code, could say anything, so it is refused, and a build with one records none of its members as checked and tells other assemblies to believe none of its entries. An assembly named Verifiable.Contracts is refused too: its own types would pass for the contracts library's.",
            "Remove the attribute, move or rename the file, or rename the assembly. The generators write the entries from the code's own Spec.Requires and Spec.Ensures.",
            Bad: null, Good: null),
        ["VER109"] = new(
            "The library's own build wrote a withheld CheckedBuild entry (withheld:<reason>), so projects that use it believe nothing its metadata records about its members and report VER101 at each use. This warning is the library's only notice: the weakening may be in a file with no [Verifiable] code (a vendored file's #pragma warning disable, an .editorconfig severity, a [SuppressMessage]), where VER107 stays silent.",
            "Remove the setting, file or property the message names, so the build is a checked build again.",
            Bad: null, Good: null),
        ["VER110"] = new(
            "A Verifiable error is switched off or lowered somewhere in the compilation, in any file (also one another source generator added), by a [SuppressMessage], a #pragma warning disable, <NoWarn>, or an .editorconfig, .globalconfig or ruleset severity. A build in which a Verifiable error can be hidden is not checked. Settings, pragmas and diagnostic suppressors cannot hide this error.",
            "Remove the suppression the message names, and keep any source generator from adding one.",
            Bad: null, Good: null),
        ["VER112"] = new(
            "A migration must give every valid old value a new value, or some old records would be lost; the prover can only show that for a static, verified mapping that always returns and assumes nothing but the old types' rules. A precondition would be assumed, so old values outside it would have no proved mapping.",
            "Make the migration static, keep it in [Verifiable] code, return the new type itself (not nullable, not Result), and remove any Spec.Requires / Spec.RequiresWhen or [NonDefault]: handle every old value in the mapping.",
            null, null),
        ["VER113"] = new(
            "A field the mapping never reads is lost in the new type. Losing data must be a decision, not an accident. Reads inside contracts do not count, and passing the whole old value to a helper counts only the fields that helper (a non-virtual method in the same project) reads.",
            "Map the field to the new type, or name it: [Migration(Drops = new[] { \"Notes\" })].",
            "[Verifiable]\npublic static class Migrations\n{\n    [Migration]\n    public static NewStay Migrate(OldStay old) => new NewStay(old.Nights);\n}\n\npublic sealed record OldStay(int Nights, string Notes);\npublic sealed record NewStay(int Nights);",
            "[Verifiable]\npublic static class Migrations\n{\n    [Migration(Drops = new[] { \"Notes\" })]\n    public static NewStay Migrate(OldStay old) => new NewStay(old.Nights);\n}\n\npublic sealed record OldStay(int Nights, string Notes);\npublic sealed record NewStay(int Nights);"),
        ["VER114"] = new(
            "A Drops entry for a field that is read, or does not exist, means the list no longer says what is lost.",
            "Remove the entry, or fix its name (`parameter.Field` when the migration merges several types).",
            null, null),
        ["VER201"] = new(
            "The generator can only make a safe constrained type from a readonly partial record struct.",
            "Declare it as `public readonly partial record struct Name { public static bool IsValid(T value) => ...; }`.",
            null, null),
        ["VER202"] = new(
            "A constrained type is defined by its IsValid method; without a valid one there is no rule to check.",
            "Add `public static bool IsValid(T value)` returning the rule as a pure expression.",
            null, null),
        ["VER203"] = new(
            "A [MapTo] projection must map every target member from a source member, or values would be lost silently.",
            "Fix the projection so each target member has a matching source member.",
            null, null),
        ["VER204"] = new(
            "A date with no value in a dated table would leave the rule undefined on that day.",
            "Make each row's `To` the day before the next row's start, or leave `To` out so a row runs until the next one starts.",
            "[ValueTable<decimal>(\"2026-01-01\", 100, To = \"2026-06-30\")]\n[ValueTable<decimal>(\"2026-07-05\", 120)]\npublic static partial class NightlyRate { }",
            "[ValueTable<decimal>(\"2026-01-01\", 100, To = \"2026-06-30\")]\n[ValueTable<decimal>(\"2026-07-01\", 120)]\npublic static partial class NightlyRate { }"),
        ["VER205"] = new(
            "Two values for one date make the rule ambiguous.",
            "Shorten one range so no two rows cover the same day.",
            "[ValueTable<decimal>(\"2026-01-01\", 100, To = \"2026-07-03\")]\n[ValueTable<decimal>(\"2026-07-01\", 120)]\npublic static partial class NightlyRate { }",
            "[ValueTable<decimal>(\"2026-01-01\", 100, To = \"2026-06-30\")]\n[ValueTable<decimal>(\"2026-07-01\", 120)]\npublic static partial class NightlyRate { }"),
        ["VER206"] = new(
            "A table that cannot be read generates no lookup.",
            "Put the [ValueTable] rows on a non-nested static partial class, use yyyy-MM-dd dates, one value type throughout (int, long, decimal, double, bool or string; [ValueTable<decimal>] for decimal), and a `To` no earlier than its start.",
            null, null),
        ["VER207"] = new(
            "Versions of a dated rule must be interchangeable, and only one may start on a given day.",
            "Give each version a distinct date and the same signature, set `Rule = \"Name\"`, and put them in a static partial class.",
            null, null),
        ["VER208"] = new(
            "Effects are requests the domain hands to the shell. Each needs a name of its own and plain inputs, and the domain must not wait on a result, or it would be doing I/O itself. Every shell must handle every effect: a default body would let an old shell compile and the effect would silently do nothing.",
            "Declare the effects as void, Task, or ValueTask non-generic instance methods without a body (with at most one optional trailing CancellationToken), with distinct names, on a non-nested partial interface marked [Effects].",
            null, null),
        ["VER209"] = new(
            "The effects union is closed, so the shell's Handle covers every case. A type that derives from it would compile but fail when handled.",
            "Add the effect to the [Effects] interface instead; the generator makes its case.",
            null, null),
        ["VER210"] = new(
            "A port is the way into proved code, so what it takes must arrive whole and checked. For a type it sees it cannot carry, it would lose part of the input, or pass it on unchecked.",
            "Take a type a port carries: a primitive, an enum, a string, a type alias, a Result, an immutable collection, a closed record union, or a record whose public constructor and settable properties hold all of it. The message names the part and what to write instead.",
            "[Verifiable]\npublic static class Api\n{\n    [InboundPort]\n    public static int Count(int[] rows) => rows.Length;\n}",
            "[Verifiable]\npublic static class Api\n{\n    [InboundPort]\n    public static int Count(ImmutableArray<int> rows) => rows.Length;\n}"),
        ["VER211"] = new(
            "Callers in other assemblies are proved against the contract metadata. A precondition, a type rule (IsValid, [Invariant]) or a computed property's value that cannot be written there (it uses a private helper, for example) cannot bind them, so their calls, constructions of the type, or reads are refused (VER006) rather than proved against a weaker contract.",
            "Make every helper the contract uses public (or internal, with [InternalsVisibleTo] for the calling assembly), or write the condition inline with public members. For a property accessor, or a method with ref, in or out parameters, put the precondition on a plain public [Verifiable] method instead.",
            "[Verifiable]\npublic static class Api\n{\n    public static int F(int x)\n    {\n        Spec.Requires(Ok(x), \"x is positive.\");\n        return 100 / x;\n    }\n\n    private static bool Ok(int x) => x > 0;\n}",
            "[Verifiable]\npublic static class Api\n{\n    public static int F(int x)\n    {\n        Spec.Requires(Ok(x), \"x is positive.\");\n        return 100 / x;\n    }\n\n    public static bool Ok(int x) => x > 0;\n}"),
        ["VER212"] = new(
            "A postcondition, or a rule of a type other assemblies cannot construct, that cannot be written into the contract metadata is left out, so callers in other assemblies cannot rely on it. That is safe, but they may fail to prove what they expect.",
            "Make every helper the postcondition uses public (or internal, with [InternalsVisibleTo]), or write the condition inline with public members.",
            null, null),
        ["VER301"] = new(
            "One long contract is hard to read and gives one vague failure. Separate clauses fail separately and say which part broke.",
            "Split the conjunction into several Spec calls (the code fix does this).",
            null, null),
        ["VER302"] = new(
            "The `because` string is what a person reads when a contract fails, and what traces it back to the spec.",
            "Add a plain-English `because` argument.",
            "Spec.Requires(x > 0);",
            "Spec.Requires(x > 0, \"Quantities are positive.\");"),
        ["VER401"] = new(
            "A clause ID the spec does not have is a typo or a stale reference, so the contract traces to nothing a person signed off.",
            "Fix the ID, or add the clause to verifiable.clauses.json.",
            null, null),
        ["VER402"] = new(
            "A clause the spec signed off with no code behind it is a requirement nobody built.",
            "Add `clause: \"C...\"` to the contract or type that implements it, put `[Clause(\"C...\")]` on the record that carries it, or remove the clause from the manifest.",
            null, null),
        ["VER403"] = new(
            "A contract with no clause traces to no sentence a person signed off, so a spec change cannot find it.",
            "Add `clause: \"C...\"` (or `Clause = \"C...\"` on an attribute). If no spec sentence asks for the contract (a proof helper such as a range guard), mark it technical with `clause: Spec.Technical`: it is still proved, only left out of this check. `Spec.LoopInvariant` and `Spec.Decreases` are never reported.",
            "Spec.Requires(nights >= 1, \"At least one night.\");",
            "Spec.Requires(nights >= 1, \"At least one night.\", clause: \"C4\");"),
        ["VER404"] = new(
            "A clause ID must be a constant string and the manifest must be readable, or the drift gate cannot work.",
            "Use a constant string for the clause ID (a literal or a const field), and write verifiable.clauses.json as {\"clauses\":[{\"id\":\"C1\",\"text\":\"...\"}]}. Spec.Technical is reserved for technical Requires/Ensures; it is not allowed on Spec.Hole or [Clause].",
            null, null),
        ["VER405"] = new(
            "A locked contract is one a person signed off. If its hash changes, the code now promises something different from what was approved. The hash covers the contract block and signature, the attributes that change whether and how the member is checked ([PureAxiom], [Unverifiable], [AnyValidResult], [GeneratedCode], arithmetic and scope attributes), the helper bodies, constants and enums the contract reaches, and the rules of the types it uses, because editing any of them changes what the contract means.",
            "If the change is intended, review it and refresh the lock with `verifiable-query lock <project>`; otherwise restore the contract, the attribute, or the helper or constant it uses. `verifiable-query lock --check` lists every changed member.",
            null, null),
        ["VER406"] = new(
            "A lock entry for a member that is gone means a locked contract was deleted or renamed, so its promise silently disappeared.",
            "Restore or rename the member back, or refresh the lock with `verifiable-query lock <project>` once the removal is approved.",
            null, null),
        ["VER407"] = new(
            "A lock file the tool cannot read cannot protect anything, so a malformed one fails the build instead of being ignored. A lock of an older format (1 or 2) is rejected too: its hashes covered less, so they cannot be compared with format 3 hashes.",
            "Regenerate it with `verifiable-query lock <project>` (for an older format, review the locked contracts first, and rewrite the whole file, without --symbols); do not edit hashes by hand.",
            null, null),
        ["VER408"] = new(
            "Spec.Hole marks a body nobody has written yet. The method is never proved, so letting it through would ship an unproved method.",
            "Write the body so it meets the contracts (`verifiable-query holes` lists each hole with its contracts and clause text, and `pack` gives the context), then remove the Spec.Hole call.",
            "public static int Twice(int x)\n{\n    Spec.Requires(x >= 0 && x <= 1000, \"Small inputs.\");\n    Spec.Ensures<int>(r => r == x * 2, \"Twice the input.\");\n    return Spec.Hole<int>();\n}",
            "public static int Twice(int x)\n{\n    Spec.Requires(x >= 0 && x <= 1000, \"Small inputs.\");\n    Spec.Ensures<int>(r => r == x * 2, \"Twice the input.\");\n    return x * 2;\n}"),
        ["VER410"] = new(
            "When two different results both satisfy the contract, a body that passes the proof may still not be the one the spec meant. The message gives an input and both results.",
            "Strengthen the Spec.Ensures until one result is possible for every allowed input, or mark the method [AnyValidResult(\"why\")] when several answers are really acceptable. Only checked with VerifiableRequireOneAnswer or `verifiable-query one-answer`.",
            "public static int Price(int nights)\n{\n    Spec.Requires(nights >= 1 && nights <= 30, \"Stays are short.\");\n    Spec.Ensures<int>(r => r >= nights * 90 && r <= nights * 100, \"Within the band.\");\n    return nights * 100;\n}",
            "public static int Price(int nights)\n{\n    Spec.Requires(nights >= 1 && nights <= 30, \"Stays are short.\");\n    Spec.Ensures<int>(r => r == nights * 100, \"A night costs 100.\");\n    return nights * 100;\n}"),
        ["VER411"] = new(
            "The solver could not decide whether the contract allows two results, the result type cannot be compared, or the result holds a collection. That is never counted as fixed.",
            "Simplify the contract or split the method, raise --timeout, or state the result more exactly (for a collection, give its length and elements).",
            null, null),
    };

    private static readonly Dictionary<string, (string Title, string Category, string Severity)> Extra = new(StringComparer.Ordinal)
    {
    };

    /// <summary>Every rule, in ID order.</summary>
    public static IReadOnlyList<RuleInfo> All()
    {
        var descriptors = typeof(Verifiable.Analyzers.VerifiableDescriptors)
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
            .Select(f => (DiagnosticDescriptor)f.GetValue(null)!)
            .Concat(new Verifiable.Analyzers.ProofSuppressionAuditor().SupportedDiagnostics)
            .Concat(typeof(Verifiable.Generators.DatedRulesGenerator).Assembly.GetType("Verifiable.Generators.GeneratorDescriptors")!
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
                .Select(f => (DiagnosticDescriptor)f.GetValue(null)!))
            .GroupBy(d => d.Id)
            .Select(g => g.First())
            .ToDictionary(d => d.Id, StringComparer.Ordinal);

        var fixes = CodeFixProviders()
            .SelectMany(p => p.FixableDiagnosticIds.Select(id => (id, p.GetType().Name)))
            .GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList());

        return descriptors.Keys.Concat(Extra.Keys).Distinct().OrderBy(id => id, StringComparer.Ordinal)
            .Select(id =>
            {
                var (title, category, severity) = descriptors.TryGetValue(id, out var d)
                    ? (d.Title.ToString(), d.Category, d.DefaultSeverity.ToString())
                    : Extra[id];
                var text = Texts.TryGetValue(id, out var t) ? t : new Text("(not documented yet)", "(not documented yet)", null, null);
                return new RuleInfo(id, title, category, severity, text.Why, text.Fix, text.Bad, text.Good,
                    fixes.TryGetValue(id, out var f) ? f : Array.Empty<string>());
            })
            .ToList();
    }

    public static IReadOnlyList<string> DocumentedIds => Texts.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>Every code fix the Verifiable.CodeFixes assembly ships.</summary>
    public static IReadOnlyList<CodeFixProvider> CodeFixProviders() =>
        typeof(Verifiable.CodeFixes.FreezeMutableStateCodeFixProvider).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(CodeFixProvider).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (CodeFixProvider)Activator.CreateInstance(t)!)
            .ToList();
}
