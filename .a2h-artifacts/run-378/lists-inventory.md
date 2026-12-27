# Hand-kept lists on origin/main a129666 (26 Dec)

Paths are under src/ or tests/ unless given. "Forced" = a test fails when the list is incomplete. A row can be a family of copies of one list. "not run" / "read" = concluded from code only.

## Group 1: Same question answered more than once

| # | List (file:line) | Decides | Entries | Read by | When an entry is missing | Forced |
|---|---|---|---|---|---|---|
| 1 | .NET mutable types: VerifiableSymbolHelpers.cs:698 (~33 names + System.Collections.Concurrent); VerifiableDescriptors.cs:814 (9 fix suggestions); FreezeMutableStateCodeFixProvider.cs:237 (3 rewrites); InvariantViewCheck.cs:33 (5 views) | VER002; fix text; code fix; invariant reading a view | 33/9/3/5 | gatekeeper, code fix | Missing: VER002 not reported. PROVED: ArraySegment, OrderedDictionary, ImmutableList.Builder, ReadOnlyCollection, IEnumerator accepted as record members; only List refused (program mut.cs). Writes are still refused (mut2.cs); no false proof found (inv.cs). Code fix rewrites 3 of the 9 it suggests | no |
| 2 | Nondeterministic/impure names: VerifiableSymbolHelpers.cs:1159 (member), VerifiableGatekeeperAnalyzer.cs:1014 (type), :756 IsSharedStateType, :1002 IsTaskLike | VER004/VER005/VER006; static initialization | ~14 / 4 / 3 / 4 | gatekeeper, StaticInitialization | Copies differ (type list lacks RandomNumberGenerator, Environment, Thread). Read only; members not on a list are refused as unmodelled, so expected effect is message only (not run) | no |
| 3 | Immutable collection names: TypeRefHelper.cs:277 (10); SmtTypeSystem.cs:455-539 (12); StructuralModel.cs:302-340 (4 + namespace prefix); OneAnswerCheck.cs:285-291 (4+4); BclTrust.cs:306-319 (3 + 4); EntryGuardEmitter.cs:1165 (15); InitializerProjection.cs:33 (prefix); InboundPortGenerator.cs:1319-1377 (kinds) | sort, equality, wire types, argument gate, runtime entry guard | 3 to 15 | generators, prover, analyzers | Differ by design or not: BclTrust modelled-argument list lacks both Sorted collections; StructuralModel equality lacks them; generator lacks none of the BCL ones but takes IReadOnlyList. All read as fail closed or reported gap (not run) | no |
| 4 | Spec method names: ClauseIds.cs:19, ContractExport.cs:45, OneAnswerCheck.cs:316, SpecCallArguments.cs:15 and more inline sets (30 lines in 15 files match) | which call is a contract, argument position of because/clause | 4 to 6 each | all assemblies | Silent wrong answer possible if a Spec method is added. The sets agree for today's Spec class (some sites want a subset) | no |
| 5 | Clause attribute names: ClauseIds.cs:29, ContractExport.cs:46, ContractFingerprint.cs:42 and :48; ContractDependencies.cs:42 (scope attrs); metadata-name literals of TypeAlias/Refined repeated 6 times | clause ids, contract lock hash | 3/3/4/4/6 | analyzers, query | Missing: lock does not see a contract change (silent). Fingerprint also has Clause, others not (by design, unverified) | no |
| 6 | Format specifiers: BclTrust.cs:265-295 (parse, format), :243 and :258 (Guid), InvariantText.cs:305, lowerer handlers Formatting.cs:187-270 | which constant formats are modelled | 5 to 20 | manifest gate, lowerer | Gate lists it but lowerer does not: refusal expected (not checked entry by entry) | no |
| 7 | Which underlying types: GeneratedCodeExemptions.cs:325,330 (15+5); CheckedCodeRules.cs:1038 (12); RefinedStructEmitter.cs:295, :380 (9), :397 (8); TypeRefHelper.cs:360 (11); DatedRulesGenerator.cs:44 (6); StaticInitialization.cs:16 | template trust, operators, JSON converter, wire kind | 6 to 20 | generators, analyzers | Differ: JSON dictionary-key parse lacks ushort, sbyte, float, double (which the numeric list at :295 has), so no ReadAsPropertyName is written: expected run-time NotSupportedException for such a key (read, not run) | partly |

## Group 2: Replaceable by a rule, the symbol, or generated output

| # | List (file:line) | Decides | Entries | Read by | When an entry is missing | Forced |
|---|---|---|---|---|---|---|
| 8 | Numeric SpecialType patterns (int widths, signed/unsigned) in CfgSsaLowerer*, SmtTypeSystem, code fixes, e.g. cs:1987, Calls.cs:416, Calendar.cs:1434, BclTrust.cs:663, AddDecreasesCodeFixProvider.cs:180 | which types have a model | about 25 patterns | prover, code fixes | Mostly fail closed. Replace with one width table (ClrIntKind already exists) | no |
| 9 | Trust predicates: tests/Architecture/TrustClassifierTests.cs Remaining (shrink-only) over 21 old predicates | "can the prover rely on this code" | 93 rows | architecture test | Extra call fails; #363 open. Ends as one classifier | yes (exact counts) |
| 10 | OperationKind tables: OperationKindCoverageTests.cs:40 (~130), UserCodeChannelTests.Table.cs (kinds + symbol properties), ConstructionRouteTests.cs:140 + OtherOperations string; InboundBoundaryAnalyzer.cs:32 CrossingKinds (22); ExecutedCalls.Of switch | how each kind runs user code or makes values | ~130 x3, 22 | tests, VER008 | Three tables total and forced. CrossingKinds = the Routed kinds + EventAssignment today (compared by hand), not forced: a new routed kind would skip the boundary rule silently | 3 yes, CrossingKinds no |
| 11 | BCL serializer and option names: RuledFormRewrite.Safety.cs:20,22 | whether the VER010 code fix may rewrite the type | 5 / 8 + 'DataContract' rule | code fix | Missing: fix changes serialized shape silently (MessagePack, YamlDotNet, protobuf not listed; not run). Rule: refuse when any attribute or serializer type outside System.Text.Json sees the type; would refuse more than today, e.g. a type passed to a logger's serializer | no |
| 12 | CheckedCodeRules.cs:40-115 CheckedBuildFormat '31' and its 30-entry history; docs/guides/cross-assembly.md:40,60 cite formats 11, 14, 15 | whether a library's record is believed | 1 number | VerifiedBuildGenerator, readers | Forgotten bump: two local builds with one version trust each other (silent). Rule: hash of the analyzer assembly instead. Differs: two builds with equal rules but different bytes refuse each other. Docs numbers are stale | no |
| 13 | FrameworkMember names compared one by one: TotalUnmodelledFrameworkMembers VerifiableSymbolHelpers.cs:1024 (33) | .NET members accepted with no model | 33 | gatekeeper, prover | Missing: refusal (fail closed). A second manifest; make them manifest rows (BclModel.Opaque) | no |
| 14 | Program.cs/CommandCatalog vs Program.Commands.cs:16-60 (5 tables), McpServer.cs:20,23 | CLI dispatch, MCP exposure | ~30 | query | Missing: command unknown. Put the handler in CommandCatalog | KnownCommands derived and tested; dispatch tables not checked |
| 15 | AttestCommand.cs:57 CheckingPropertyNames (5) vs Verifiable.NET.props CompilerVisibleProperty (26) vs VerifiedBuildGenerator.cs:144 (9) | which project properties attest proves with | 5 | attest | Lacks VerifiableRuntimeBoundaryChecks: attest may not report what the build reports (read, not run). Rule: forward every Verifiable* property. Differs: solver limits would also be forwarded | no (RequiredProperties yes) |
| 16 | llms.txt rule table (38 ids), docs/reference/diagnostics.md (46), RuleCatalog.cs:31 (46), Analyzer descriptors (46) | documentation of rules | 46 | users, explain | llms.txt lacks VER110,113,202,205,206,402,403,406. No test forces catalog or docs to be complete (none found). Generate from descriptors | no |
| 17 | docs/reference/supported.md Supported/Refused tables; llms.txt:110-125; README.md:123; AGENTS.md rules | what C# is accepted | ~30 rows | users | Drift is silent. Generate from one subset table (#368) | no |

## Group 3: Can be deleted

| # | List (file:line) | Decides | Entries | Read by | When an entry is missing | Forced |
|---|---|---|---|---|---|---|
| 18 | ConstructionRouteTests.cs:136 OpenCells: empty shrink-only dictionary and its test | cells nothing stops | 0 | one test | Delete; assert no cell is Open | yes |

## Group 4: Right as it is

| # | List (file:line) | Decides | Entries | Read by | When an entry is missing | Forced |
|---|---|---|---|---|---|---|
| 19 | BclManifest.*.cs (about 1350 entries) and BclTrust.KnownGates | .NET members verified code may use | ~1350 | prover | Fails closed; tests, edge sweep, generated docs/framework-members.md | yes |
| 20 | PremiseLedger.cs:24 and Justification tables JustificationTests.Table.cs | why each premise may be assumed | 34 rows | AddAssertion | Fails closed, total by test | yes |
| 21 | JustificationTests.Sources.cs:19 ValueSources; .Table.cs Proofs, Backed, NeverInABuild | each value source refused without proof | ~45 sources | test | A new source is not forced in (#364 open case). The issue's 'not listed yet' examples are now listed | kinds yes, sources no |
| 22 | GeneratedCodeExemptions.cs:76,89 and GeneratorHintEnds VerifiableSymbolHelpers.cs:496 | generator output not proved | 5 + 3; 6 generators | analyzers | Missing: analysed, so fails closed; reviewed-list test | yes |
| 23 | CheckedCodeRules.cs:296 FrameworkKeyTokens | whether an assembly is .NET's | 6 | DotNetIdentity | Missing: refusal. Public keys cannot be derived | no |
| 24 | Refusal-by-name sets: BigInteger (Gatekeeper.cs:462), reflection prefix :1026, FlagsAttribute, IsPassingOn CheckedCodeRules.cs:1005 | extra refusals | 1 to 3 | gatekeeper | Only stricter when matched | no |
| 25 | VerifiedBuildGenerator.cs:144 RequiredProperties | which hidden properties withhold the build | 9 | checked build | Test runs each | yes |
| 26 | TrustClassifierTests IdentityCallers; SmtTextTests Remaining; UserCodeFunnelTests Outside/Omissions/FunnelOnly; ScopeTests Justified/Banned; PremiseTests | architecture ratchets | 6; ~60; 25; 2 | architecture tests | Exact or shrink-only | yes |
| 27 | MetadataGateTests MayName; LayerTests Allowed; ShapeTests bases | layering and metadata access | 5; 7; 5 | architecture tests | MayName has no stale-entry check | Layer yes, MayName no |
| 28 | UserCodeChannelTests.cs:30 MemberCarriers, Refusals | which IOperation properties carry a member | 5 | test | Missing carrier type goes unnoticed; Roslyn-bounded | no |
| 29 | SuppressionMeansTests means and Places; CageEntryPosition, TrustClassifierTests matrix; ConstructionRouteTests Table | ways to hide a rule; symbol kinds; routes | many | tests | Forced by enum or syntax reflection | yes (Places, routes) |
| 30 | Calendar tables: Calendar.cs:1550,1595; CalendarArithmetic.cs:122; LinqOperators.cs:26,41,173; ContractTree.cs:167; EntryGuardAnalyzer.cs:32,40; RuledFormRewrite.Receiver.cs:78; Bcl.cs:62 Handlers; ChangeImpact.cs:205; ContractDependencies; NativeTools; DatedRules | local model tables | 2 to 30 | their file | Fail closed or local; LinqOperators line 41 and 173 repeat one list (trivial merge) | no |

## Open PRs

- #455 changes VerifiableSymbolHelpers.cs, ContractMetadataGenerator*.cs, InvariantViewCheck.cs and adds RuledShape/StorageAnalysis.Parts (new name lists; not reviewed here). Affects rows 1, 3, 4, 29.
- #456 changes CfgSsaLowerer Calls/Equality/cs: rows 8, 9 (counts in the Remaining table may move).

## Programs (scratchpad/lists-probe, run with the verifiable-query built at a129666)

- mut.cs: only `List<int>` gets VER002; ArraySegment, OrderedDictionary, ImmutableList.Builder, ReadOnlyCollection, IEnumerator members do not.
- mut2.cs: writes through ArraySegment, OrderedDictionary and Builder are refused.
- inv.cs: Builder.Count is a fresh unknown on each read, so nothing is proved from it (both claims refuted).
- sorted2.cs: == on ImmutableHashSet and ImmutableSortedSet are both refused in a contract: no visible disagreement.

## Not verified

- No search of samples/, external/, .github workflows or build/quality/*.json baselines (gate configuration, ratcheted).
- Entry counts are read from source and are approximate where marked ~ or 'about'.
- Rows 2, 3, 6, 7, 11, 15: effects concluded from code, not run.
