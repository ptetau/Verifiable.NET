# Breaks that no test noticed (mutation sample, 27 Dec 2026)

76 of 154 hand-picked breaks in the analyzers and generators passed every test. 8 more sat on lines that no test runs. The breaks were picked for risk, so this is no score for the suite. Line numbers are about those of `main` at a20186d.

#462 deals with 28 of these 84; its body lists each one. The rest is the second batch.

| Id | File | Line | What was broken | The code, before |
|---|---|---|---|---|
| 4 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 294 | hand-written metadata never found when no generated tree | `generatedTree is null` |
| 6 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 308 | a source assembly named System.* may be framework | `assembly is ISourceAssemblySymbol` |
| 8 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 337 | any signed System.* assembly is framework | `return FrameworkKeyTokens.Contains(` |
| 10 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 393 | regex: no declaration accepted | `declarations.Count > 0` |
| 11 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 241 | stamp with more parts still explained | `if (parts.Length > 2 \|\| !int.TryParse` |
| 13 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 698 | unsealed record Equals accepted | `if (!type.IsValueType && !type.IsSealed)` |
| 14 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 709 | unsealed record clone accepted | `if (!type.IsSealed)` |
| 15 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 995 | open (interface/unsealed) value type counted closed | `named.TypeKind is TypeKind.Interface \|\| !named.IsValueType && !named.IsSealed && named.Spe` |
| 16 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 1107 | entry with value other than true believed | `return string.Equals(value, "true", StringComparison.Ordinal) && string.Equals(entryKind` |
| 17 | `Verifiable.Analyzers/CheckedCodeRules.cs` | 1070 | generic method believed Generated | `!method.IsGenericMethod &&` |
| 18 | `Verifiable.Analyzers/CageEntryContract.cs` | 119 | RequiresWhen is not a precondition | `\|\| VerifiableSymbolHelpers.IsSpecCall(target, "RequiresWhen")` |
| 22 | `Verifiable.Analyzers/CageEntryContract.cs` | 163 | framework type falls to proved checks | `if (Bcl.BclTrust.IsFrameworkType(cur) &&` |
| 24 | `Verifiable.Analyzers/CageEntryContract.cs` | 187 | extern member: entry relied on | `target.IsExtern` |
| 25 | `Verifiable.Analyzers/CageEntryContract.cs` | 187 | PureAxiom member: entry relied on | `VerifiableSymbolHelpers.HasAttribute(target, VerifiableSymbolHelpers.PureAxiomAttr)` |
| 26 | `Verifiable.Analyzers/CageEntryContract.cs` | 192 | generated constrained member: entry relied on | `!VerifiableSymbolHelpers.IsGeneratedConstrainedMember(target)` |
| 28 | `Verifiable.Analyzers/CageEntryContract.cs` | 238 | receiver part facts never asked | `!IsEnforcedByConstruction(receiverType, settings)` |
| 30 | `Verifiable.Analyzers/CageEntryContract.cs` | 507 | AllowNull ignored (asks more) | `if (!allowsNull && IsNonNull(type, declared))` |
| 31 | `Verifiable.Analyzers/ConstructionSets.cs` | 60 | entry of any kind read as Unset set | `arguments[1].Value is Kind` |
| 33 | `Verifiable.Analyzers/ConstructionSets.cs` | 77 | unknown base leaves nothing unset | `(chained.Count == 0 && !toThis && HasUnknownBase(constructor.ContainingType, compilation))` |
| 34 | `Verifiable.Analyzers/ConstructionSets.cs` | 87 | unknown chained set ignored | `return null;` |
| 36 | `Verifiable.Analyzers/ConstructionSets.cs` | 97 | own unset added though this(...) chains (refuses more) | `own && !toThis` |
| 38 | `Verifiable.Analyzers/ConstructionSets.cs` | 115 | required with initializer still unset (refuses more) | `!StorageAnalysis.HasInitializer(member, cancellationToken)` |
| 39 | `Verifiable.Analyzers/ConstructionSets.cs` | 127 | required skipped although SetsRequiredMembers | `&& !StorageAnalysis.SetsRequiredMembers(constructor)` |
| 40 | `Verifiable.Analyzers/ConstructionSets.cs` | 135 | initializer counts where it does not run | `runsInitializers` |
| 41 | `Verifiable.Analyzers/ConstructionSets.cs` | 144 | T? member listed (refuses more) | `type.NullableAnnotation != NullableAnnotation.Annotated` |
| 44 | `Verifiable.Analyzers/ConstructionSets.cs` | 196 | all bindable base ctors counted (refuses more) | `parameterless.Count > 0 ? parameterless : bound` |
| 45 | `Verifiable.Analyzers/ConstructionSets.cs` | 204 | trusted base counted unknown (refuses more) | `&& !IsTrusted(type.BaseType!, compilation)` |
| 47 | `Verifiable.Analyzers/RuledShape.cs` | 71 | [DataContract] accepted | `HasAttribute(type, DataContract)` |
| 53 | `Verifiable.Analyzers/RuledShape.cs` | 192 | Unverifiable alias stands | `!HasAttribute(alias, Unverifiable) && !HasAttribute(alias, Effects)` |
| 59 | `Verifiable.Analyzers/RuledShape.Content.cs` | 271 | primary-ctor captured state accepted | `!type.IsRecord && type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclaratio` |
| 60 | `Verifiable.Analyzers/RuledShape.Reads.cs` | 103 | virtual call followed statically | `!IsChosenAtRunTime(definition) &&` |
| 61 | `Verifiable.Analyzers/RuledShape.Reads.cs` | 149 | unsealed virtual not run-time chosen | `&& method.ContainingType is { IsSealed: false, IsValueType: false }` |
| 63 | `Verifiable.Analyzers/RuledShape.Reads.cs` | 246 | settable static property read not reported | `(property.SetMethod is not null \|\| ChangesInside` |
| 65 | `Verifiable.Analyzers/BuiltChecks.cs` | 19 | ref-like field checked | `\|\| field.Type.IsRefLikeType` |
| 66 | `Verifiable.Analyzers/BuiltChecks.cs` | 70 | nullable member checked non-null (refuses more) | `!allowsNull` |
| 68 | `Verifiable.Analyzers/BuiltChecks.cs` | 74 | [NonDefault] member not checked at construction | `nonDefaultMember` |
| 71 | `Verifiable.Analyzers/BuiltChecks.cs` | 41 | inherited member not found | `member is null; type = type.BaseType` |
| 72 | `Verifiable.Analyzers/CertainValues.cs` | 85 | conditional: false branch not judged | `Holds(conditional.WhenTrue) && Holds(whenFalse)` |
| 74 | `Verifiable.Analyzers/CertainValues.cs` | 102 | spread accepted | `e is not ISpreadOperation &&` |
| 75 | `Verifiable.Analyzers/CertainValues.cs` | 104 | virtual call result trusted | `exactly: !invocation.IsVirtual` |
| 76 | `Verifiable.Analyzers/CertainValues.cs` | 105 | modelled call: arguments not judged | `ArgumentsHold(invocation.Arguments, depth)` |
| 79 | `Verifiable.Analyzers/CertainValues.cs` | 204 | hand-written alias ctor trusted | `\|\| VerifiableSymbolHelpers.IsGeneratedConstrainedMember(constructor)` |
| 80 | `Verifiable.Analyzers/CertainValues.cs` | 265 | local declared twice | `initial is not null \|\|` |
| 83 | `Verifiable.Analyzers/CertainValues.cs` | 361 | nonnull: false branch not judged | `&& Holds(CageEntryFact.NonNull, aboutAPart: false, whenFalse, depth)` |
| 84 | `Verifiable.Analyzers/CertainValues.cs` | 386 | overridable result trusted | `\|\| (!exactly && CfgSsaLowerer.IsOverridable(method))` |
| 85 | `Verifiable.Analyzers/CertainValues.cs` | 421 | enum: false branch not judged | `IsDeclaredMember(conditional.WhenTrue) && IsDeclaredMember(whenFalse)` |
| 88 | `Verifiable.Analyzers/TrustClassifier.cs` | 54 | axiom on accessor/impl ignored | `resolved is not null && Has(resolved, PureAxiom)` |
| 90 | `Verifiable.Analyzers/TrustClassifier.cs` | 86 | DllImport has a body | `method.GetDllImportData() is not null` |
| 93 | `Verifiable.Analyzers/TrustClassifier.cs` | 145 | non-abstract NoBody upgraded | `&& definition.IsAbstract &&` |
| 99 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 95 | base static init not required | `pending.Push(baseType);` |
| 103 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 274 | outer foreign type not checked | `cur = cur.ContainingType?.OriginalDefinition` |
| 106 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 372 | boundary generated code relied on | `return UncheckedBoundaryCodeReason(method) ??` |
| 107 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 494 | foreign callee of synthesized member judged locally | `CrossAssemblyContractCache.IsForeign(compilation, callee) \|\|` |
| 109 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 559 | primary ctor: member initializers ignored | `InitializerProjection.HasInstanceMemberInitializers(type) \|\|` |
| 110 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 578 | primary ctor: base args may run code | `a.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax id && parameters` |
| 111 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 605 | storing ctor with base class accepted | `type.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_Value` |
| 112 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 650 | stored value: element conversions run code | `!ExecutedCalls.ElementConversions(compilation, conversion.Operand.Type, conversion.Type).A` |
| 113 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.Unchecked.cs` | 674 | exempt generated callee counted checked | `!method.IsAbstract && VerifiableSymbolHelpers.IsProved(method) && !VerifiableSymbolHelpers` |
| 117 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.NonNullHandOff.cs` | 148 | ! on declared nullable not seen | `IsDeclaredNullable(suppressed.Operand, model)` |
| 118 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.NonNullHandOff.cs` | 148 | ! on null-carrying local not seen | `CarriesNull(suppressed.Operand, model)` |
| 124 | `Verifiable.Analyzers/Smt/CfgSsaLowerer.NonNullHandOff.cs` | 363 | goal dedup inside quantifier | `_inQuantifierDepth == 0 && _nonNullHandOffGoals.Contains(key)` |
| 128 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 62 | posing-as-generated does not withhold entries | `context.IsPosingAsGenerated(type)` |
| 129 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 74 | partial type static init recorded from one tree | `(onlyIn is null \|\| type.DeclaringSyntaxReferences.All(r => r.SyntaxTree == onlyIn))` |
| 130 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 174 | generated entry despite posing | `!context.IsPosingAsGenerated(type)` |
| 131 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 175 | hand-written part counted generated | `r => r.SyntaxTree == tree` |
| 132 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 159 | hand-written equality still modelled by Value | `method.Name is "Equals"` |
| 133 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 308 | PureAxiom callee not trusted (refuses more) | `\|\| HasAttribute(method, TypeRefHelper.PureAxiomAttributeMetadataName)` |
| 138 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 410 | regex partial recorded checked | `HasAttribute(method, TypeRefHelper.GeneratedRegexAttributeMetadataName)` |
| 140 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 444 | RequiresWhen not a precondition | `?.Identifier.ValueText is "Requires" or "RequiresWhen"` |
| 145 | `Verifiable.Generators/ContractMetadataGenerator.Checked.cs` | 505 | generated code in assembly scope | `!IsInGeneratedCode(symbol)` |
| 146 | `Verifiable.Generators/InboundPortGenerator.cs` | 200 | look-alike attribute generates a port | `!context.Attributes.Any(` |
| 147 | `Verifiable.Generators/InboundPortGenerator.cs` | 522 | [NonDefault] nullable collection not required | `isNonDefault \|\| !isNullableRef` |
| 148 | `Verifiable.Generators/InboundPortGenerator.cs` | 528 | [NonDefault] ignored for nullable collection | `isNullableRef && !isNonDefault` |
| 150 | `Verifiable.Generators/InboundPortGenerator.cs` | 1323 | port emits no Requires check | `.Append("if (!(")` |
| 151 | `Verifiable.Generators/InboundPortGenerator.cs` | 1568 | port emits no enum check | `.Append("if (!global::System.Enum.IsDefined(typeof(")` |
| 154 | `Verifiable.Generators/InboundPortGenerator.cs` | 684 | ghost property marshalled | `!TypeRefHelper.HasGhostAttribute(p) &&` |
