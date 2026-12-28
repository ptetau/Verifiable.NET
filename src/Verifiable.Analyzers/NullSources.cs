using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER008</c>, under the boundary opt-in (#364), where code that is not proved makes a <see langword="null"/> into a place
/// whose type says it cannot be null. Decided by types and by the closed list of places registered here, never by what a
/// body does with the value.
/// <para>
/// A string counts like any reference.
/// A value is <em>made null</em> when it is the constant <see langword="null"/>, or is written with <c>!</c> and is not
/// non-null by its form. In a <em>part</em> (a field, property, element, or what a constructor or a .NET collection stores)
/// any value C# does not know to be not null counts, which takes in values from code with nullable annotations off.
/// </para>
/// </summary>
internal static class NullSources
{
    private const string Attributes = "System.Diagnostics.CodeAnalysis.";

    /// <summary>Registers the places. <paramref name="reportsCrossing"/> says an argument is already reported at its call.</summary>
    internal static void Register(CompilationStartAnalysisContext context, Func<IMethodSymbol, IParameterSymbol, bool> reportsCrossing)
    {
        Held(context, AnalyzeAssignment, OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment);
        Held(context, AnalyzeDeconstruction, OperationKind.DeconstructionAssignment);
        Held(context, AnalyzeMemberInitializer, OperationKind.FieldInitializer, OperationKind.PropertyInitializer);
        Held(context, ctx => AnalyzeArgument(ctx, reportsCrossing), OperationKind.Argument);
        Held(context, AnalyzeArrayInitializer, OperationKind.ArrayInitializer);
        Held(context, AnalyzeCollectionExpression, OperationKind.CollectionExpression);
        Held(context, AnalyzeArrayCreation, OperationKind.ArrayCreation);
        Held(context, AnalyzeTuple, OperationKind.Tuple);
        Held(context, AnalyzeReturn, OperationKind.Return, OperationKind.YieldReturn);
    }

    /// <summary>What a report of these rules says, why, and the way forward (decision 0003).</summary>
    internal static (string Intro, string Spirit, string Fix) Explain(string fixKind, string subject, string detail) =>
        string.Equals(fixKind, "VER008_NullElements", StringComparison.Ordinal)
            ? ($"Unverified code makes an array of non-nullable `{subject}` whose elements start as `null`.",
               "Verified code takes what a non-nullable type says: the value is never `null`. An array made with a size alone holds only `null` until each element is written, and nothing checks that they all are.",
               detail)
            : ($"Unverified code puts a value that may be `null` into {subject}.",
               "Verified code takes what a non-nullable type says: the value is never `null`. `!`, a `null` literal and code with nullable annotations off get past C#, and nothing checks the value later.",
               detail);

    private static void Held(CompilationStartAnalysisContext context, Action<OperationAnalysisContext> analyze, params OperationKind[] kinds) =>
        context.RegisterOperationAction(
            ctx =>
            {
                if (InboundBoundaryAnalyzer.IsUncheckedCaller(ctx.ContainingSymbol))
                {
                    analyze(ctx);
                }
            },
            kinds);

    private static void AnalyzeAssignment(OperationAnalysisContext ctx)
    {
        var (target, value) = ctx.Operation switch
        {
            ISimpleAssignmentOperation simple => (simple.Target, simple.Value),
            var other => (((ICoalesceAssignmentOperation)other).Target, ((ICoalesceAssignmentOperation)other).Value),
        };
        CheckWrite(ctx, target, value);
    }

    private static void AnalyzeDeconstruction(OperationAnalysisContext ctx)
    {
        var deconstruction = (IDeconstructionAssignmentOperation)ctx.Operation;
        CheckPairs(ctx, deconstruction.Target, deconstruction.Value);
    }

    /// <summary>A tuple written element by element into a tuple of targets; a value that is not a tuple literal is not seen.</summary>
    private static void CheckPairs(OperationAnalysisContext ctx, IOperation target, IOperation value)
    {
        value = Unconverted(value);
        if (target is ITupleOperation targets && value is ITupleOperation values && targets.Elements.Length == values.Elements.Length)
        {
            for (var i = 0; i < targets.Elements.Length; i++)
            {
                CheckPairs(ctx, targets.Elements[i], values.Elements[i]);
            }
        }
        else
        {
            CheckWrite(ctx, target, value);
        }
    }

    /// <summary>A write of a member, an indexer or an array element. A local or a parameter is not a part.</summary>
    private static void CheckWrite(OperationAnalysisContext ctx, IOperation target, IOperation value)
    {
        switch (target)
        {
            case IArrayElementReferenceOperation element when element.Type is { } type:
                Check(ctx, value, type, IsClaimedOfElement(type, value), strict: type.NullableAnnotation == NullableAnnotation.NotAnnotated, "an array element");
                break;
            case IPropertyReferenceOperation { Property: var property }:
                CheckMember(ctx, property, property.Type, property.OriginalDefinition.Type, target, value);
                break;
            case IFieldReferenceOperation { Field: var field }:
                CheckMember(ctx, field, field.Type, field.OriginalDefinition.Type, target, value);
                break;
        }
    }

    private static void CheckMember(OperationAnalysisContext ctx, ISymbol member, ITypeSymbol type, ITypeSymbol declared, IOperation target, IOperation value)
    {
        if (VerifiableSymbolHelpers.IsExemptGeneratedCode(member) || TakesNull(member, ctx.Compilation))
        {
            return;
        }

        // What .NET declares with a type of its own takes a null as .NET decides; what it declares by a type parameter stores it.
        var stores = member is not IPropertySymbol { SetMethod: { } setter } || !IsDotNets(setter, ctx.Compilation) || declared is ITypeParameterSymbol;
        Check(ctx, value, type, IsClaimed(type), stores, $"`{member.ContainingType?.Name}.{member.Name}`", SetterWay(target, value, type));
    }

    /// <summary>
    /// Where a lambda writes back what it is given, as the setter of Razor's <c>@bind</c> does: what to write instead. It only
    /// words the report; it exempts nothing.
    /// </summary>
    private static string? SetterWay(IOperation target, IOperation value, ITypeSymbol type)
    {
        if (Unconverted(value) is not IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } })
        {
            return null;
        }

        var name = target.Syntax.ToString();
        var instead = type.SpecialType == SpecialType.System_String
            ? "string.Empty"
            : "throw new System.InvalidOperationException()";
        var given = UnusedName(target.Syntax);
        return $" A Razor `@bind` writes such a setter: write `@bind:get=\"{name}\" @bind:set=\"{given} => {name} = {given} ?? {instead}\"`, " +
               $"or declare `{name}` as `{Shown(type)}?`.";
    }

    /// <summary>A name for the parameter of the suggested lambda that hides nothing <paramref name="target"/> names.</summary>
    private static string UnusedName(SyntaxNode target)
    {
        var used = new HashSet<string>(target.DescendantTokens().Select(t => t.ValueText), StringComparer.Ordinal);
        return Enumerable.Range(2, used.Count)
            .Select(i => "v" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Prepend("v")
            .First(name => !used.Contains(name));
    }

    /// <summary>
    /// What to write instead of the initializer of a property with .NET's own <c>[Inject]</c>, which Razor writes for
    /// <c>@inject</c>. It only words the report; it exempts nothing.
    /// </summary>
    private static string? InjectWay(ISymbol member, ITypeSymbol type, Compilation compilation) =>
        member is IPropertySymbol { IsStatic: false } &&
        HasAttribute(member.GetAttributes(), "Microsoft.AspNetCore.Components.InjectAttribute", compilation)
            ? $" Blazor sets an `[Inject]` property: write `[Inject] public required {Shown(type)} {member.Name} {{ get; set; }}`. " +
              $"Where Razor's `@inject {Shown(type)} {member.Name}` wrote it, delete that line and put this in the component's `@code`; " +
              "`_Imports.razor` cannot hold `@code`, so for a line there put it in a base class that `_Imports.razor` names with `@inherits`."
            : null;

    private static void AnalyzeMemberInitializer(OperationAnalysisContext ctx)
    {
        var initializer = (ISymbolInitializerOperation)ctx.Operation;
        var members = initializer switch
        {
            IFieldInitializerOperation field => field.InitializedFields.CastArray<ISymbol>(),
            IPropertyInitializerOperation property => property.InitializedProperties.CastArray<ISymbol>(),
            _ => ImmutableArray<ISymbol>.Empty,
        };
        foreach (var member in members)
        {
            var type = member is IFieldSymbol f ? f.Type : ((IPropertySymbol)member).Type;
            // An initializer writes what the member holds, past any setter: only [MaybeNull] says it may give that out.
            if (member is not IFieldSymbol { IsConst: true } && !GivesNull(member, ctx.Compilation))
            {
                Check(ctx, initializer.Value, type, IsClaimed(type), strict: true, $"`{member.ContainingType.Name}.{member.Name}`", InjectWay(member, type, ctx.Compilation));
            }
        }
    }

    private static void AnalyzeArgument(OperationAnalysisContext ctx, Func<IMethodSymbol, IParameterSymbol, bool> reportsCrossing)
    {
        var argument = (IArgumentOperation)ctx.Operation;
        // The array or collection of a `params` argument is read element by element; an omitted argument is written nowhere.
        if (argument.ArgumentKind != ArgumentKind.Explicit || argument.Parameter is not { RefKind: not RefKind.Out } parameter ||
            parameter.ContainingSymbol is not { } owner)
        {
            return;
        }

        var method = owner as IMethodSymbol ?? (owner as IPropertySymbol)?.GetMethod;
        if (method is null || VerifiableSymbolHelpers.IsExemptGeneratedCode(method) || TakesNull(parameter, ctx.Compilation) || reportsCrossing(method, parameter))
        {
            return;
        }

        var framework = IsDotNets(method, ctx.Compilation);
        var declared = parameter.OriginalDefinition.Type;
        // A method of .NET with a parameter of its own type takes a null as .NET decides; one by type parameter stores it.
        if (framework && declared is not ITypeParameterSymbol)
        {
            return;
        }

        var taken = NullableParts.Taken(parameter, ctx.Compilation);
        // A constructor and a .NET collection keep what they are given, and a proved member's proof reads it: a part.
        var stores = (framework || method.MethodKind == MethodKind.Constructor || CageEntryContract.ProofReliesOnEntry(method)) &&
                     parameter.Type.NullableAnnotation == NullableAnnotation.NotAnnotated;
        var name = method.MethodKind == MethodKind.Constructor ? $"new {method.ContainingType.Name}" : $"{method.ContainingType.Name}.{method.Name}";
        Check(ctx, argument.Value, taken, IsClaimed(taken), stores, $"parameter `{parameter.Name}` of `{name}`");
    }

    /// <summary>Whether .NET declares <paramref name="method"/>, modelled or not.</summary>
    private static bool IsDotNets(IMethodSymbol method, Compilation compilation) =>
        TrustClassifier.Classify(method, TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false)) switch
        {
            TrustClass.ModelledFramework or TrustClass.UnlistedDotNet => true,
            _ => false,
        };

    private static void AnalyzeArrayInitializer(OperationAnalysisContext ctx)
    {
        var initializer = (IArrayInitializerOperation)ctx.Operation;
        var parent = initializer.Parent;
        while (parent is IArrayInitializerOperation outer)
        {
            parent = outer.Parent;
        }

        if (parent is IArrayCreationOperation { Type: IArrayTypeSymbol { ElementType: var element } } creation)
        {
            // The array made for `params` takes what the parameter says, whatever the caller's file says.
            if (creation.Parent is IArgumentOperation { Parameter.Type: IArrayTypeSymbol taken })
            {
                element = taken.ElementType;
            }

            foreach (var value in initializer.ElementValues.Where(v => v is not IArrayInitializerOperation))
            {
                Check(ctx, value, element, IsClaimedOfElement(element, value), element.NullableAnnotation == NullableAnnotation.NotAnnotated, "an array element");
            }
        }
    }

    private static void AnalyzeCollectionExpression(OperationAnalysisContext ctx)
    {
        var collection = (ICollectionExpressionOperation)ctx.Operation;
        var element = collection.Type switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { TypeArguments.Length: 1 } named => named.TypeArguments[0],
            _ => null,
        };
        if (element is null)
        {
            return;
        }

        foreach (var value in collection.Elements.Where(e => e is not ISpreadOperation))
        {
            Check(ctx, value, element, IsClaimedOfElement(element, value), element.NullableAnnotation == NullableAnnotation.NotAnnotated, "a collection element");
        }
    }

    private static void AnalyzeArrayCreation(OperationAnalysisContext ctx)
    {
        var creation = (IArrayCreationOperation)ctx.Operation;
        if (creation is not { Initializer: null, Type: IArrayTypeSymbol { ElementType: var element } } || element is ITypeParameterSymbol ||
            !IsClaimed(element) || creation.DimensionSizes.Any(d => d.ConstantValue is { HasValue: true, Value: 0 }))
        {
            return;
        }

        var name = Shown(element);
        var nullable = element is IArrayTypeSymbol
            ? "declare the elements nullable"
            : $"write `new {name}?[n]` where an element may be `null`";
        Report(ctx, creation.Syntax.GetLocation(), "VER008_NullElements", name,
            $"Give an initializer (`new {name}[] {{ ... }}`), fill it as it is made (`System.Linq.Enumerable.Range(0, n).Select(i => ...).ToArray()`), or {nullable}.");
    }

    private static void AnalyzeTuple(OperationAnalysisContext ctx)
    {
        var tuple = (ITupleOperation)ctx.Operation;
        if ((tuple.Parent is IConversionOperation conversion ? conversion.Type : tuple.Type) is not INamedTypeSymbol { IsTupleType: true } type ||
            type.TupleElements.Length != tuple.Elements.Length || IsDeconstructed(tuple))
        {
            return;
        }

        for (var i = 0; i < tuple.Elements.Length; i++)
        {
            var element = type.TupleElements[i].Type;
            Check(ctx, tuple.Elements[i], element, IsClaimed(element), strict: false, "a tuple element");
        }
    }

    /// <summary>A side of a deconstruction, which <see cref="AnalyzeDeconstruction"/> reads.</summary>
    private static bool IsDeconstructed(IOperation op)
    {
        while (op.Parent is ITupleOperation or IConversionOperation)
        {
            op = op.Parent;
        }

        return op.Parent is IDeconstructionAssignmentOperation;
    }

    private static void AnalyzeReturn(OperationAnalysisContext ctx)
    {
        var returned = (IReturnOperation)ctx.Operation;
        if (returned.ReturnedValue is not { } value || ReturningMethod(ctx) is not { } method || MayReturnNull(method, ctx.Compilation))
        {
            return;
        }

        var type = method.ReturnType;
        // An async method returns its task's value, and `yield return` an item of the sequence.
        if ((method.IsAsync || returned.Kind == OperationKind.YieldReturn) && type is INamedTypeSymbol { TypeArguments.Length: 1 } wrapper)
        {
            type = wrapper.TypeArguments[0];
        }

        var name = method.MethodKind == MethodKind.AnonymousFunction ? "what a lambda returns" : $"what `{method.ContainingType.Name}.{method.AssociatedSymbol?.Name ?? method.Name}` returns";
        // [AllowNull] lets a property be given null on the word that its getter never gives it back.
        var strict = method.AssociatedSymbol is IPropertySymbol property && IsAllowedIn(property, ctx.Compilation);
        Check(ctx, value, type, IsClaimed(type), strict, name);
    }

    private static bool MayReturnNull(IMethodSymbol method, Compilation compilation) =>
        HasAttribute(method.GetReturnTypeAttributes(), Attributes + "MaybeNullAttribute", compilation) ||
        (method.AssociatedSymbol is { } property && GivesNull(property, compilation));

    private static IMethodSymbol? ReturningMethod(OperationAnalysisContext ctx)
    {
        for (var op = ctx.Operation.Parent; op is not null; op = op.Parent)
        {
            switch (op)
            {
                case IAnonymousFunctionOperation lambda:
                    return lambda.Symbol;
                case ILocalFunctionOperation local:
                    return local.Symbol;
            }
        }

        return ctx.ContainingSymbol as IMethodSymbol;
    }

    /// <summary>Whether a place of <paramref name="type"/> says it is not null.</summary>
    private static bool IsClaimed(ITypeSymbol type) => type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.NotAnnotated;

    /// <summary>
    /// As <see cref="IsClaimed"/>, for an element: an array or collection made where annotations are off says nothing, and is
    /// taken as not null by the proved code it is handed to.
    /// </summary>
    private static bool IsClaimedOfElement(ITypeSymbol element, IOperation value) =>
        IsClaimed(element) || (element is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.None } && IsAnnotationsOff(value));

    private static bool IsAnnotationsOff(IOperation op) =>
        op.SemanticModel is { } model && !model.GetNullableContext(op.Syntax.SpanStart).AnnotationsEnabled();

    private static void Check(OperationAnalysisContext ctx, IOperation value, ITypeSymbol type, bool claimed, bool strict, string place, string? way = null)
    {
        var mayBeNull = IsMadeNull(value, 0) || (strict && !CertainValues.IsStatedNotNull(value));
        if (!claimed || !mayBeNull)
        {
            return;
        }

        var shown = Shown(type);
        Report(ctx, (CertainValues.Suppression(value.Syntax) ?? value.Syntax).GetLocation(), "VER008_NullPart",
            $"{place}, which is declared non-nullable `{shown}`",
            $"Give a value that is not `null` (`?? throw new System.InvalidOperationException(\"missing value\")`), take off a `!` that is not needed, declare the place `{shown}?`, or make a member `required` instead of starting it with `null!`." + way);
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a null this code makes: the constant, an arm of <c>?:</c>, <c>??</c> or a switch
    /// that is one, a value under <c>!</c> that is not non-null by its form (after <c>!</c> C# says nothing), or a local that only ever holds one of these.
    /// </summary>
    private static bool IsMadeNull(IOperation value, int depth)
    {
        value = Unconverted(value);
        if (IsWrittenNull(value))
        {
            return true;
        }

        return depth <= 4 && (CertainValues.SoleValue(value) is { } initial ? IsMadeNull(initial, depth + 1) : IsMadeNullInAnArm(value, depth + 1));
    }

    /// <summary>The constant <see langword="null"/>, or a value under <c>!</c> that is not non-null by its form.</summary>
    private static bool IsWrittenNull(IOperation value) =>
        value.ConstantValue is { HasValue: true, Value: null } ||
        (CertainValues.Suppression(value.Syntax) is not null && !CertainValues.IsStatedNotNull(value));

    private static bool IsMadeNullInAnArm(IOperation value, int depth) => value switch
    {
        IConditionalOperation { WhenFalse: { } whenFalse } conditional => IsMadeNull(conditional.WhenTrue, depth) || IsMadeNull(whenFalse, depth),
        ICoalesceOperation coalesce => IsMadeNull(coalesce.WhenNull, depth),
        ISwitchExpressionOperation choice => choice.Arms.Any(a => IsMadeNull(a.Value, depth)),
        _ => false,
    };

    private static IOperation Unconverted(IOperation value)
    {
        while (value is IConversionOperation { Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            value = value is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)value).Operand;
        }

        return value;
    }

    /// <summary>
    /// Whether <paramref name="place"/> may be given a null: whoever reads it is told so (<c>[MaybeNull]</c> on a member),
    /// or it is an input (<c>[AllowNull]</c>) that does not come out again. <c>[MaybeNull]</c> says nothing of a parameter's input.
    /// </summary>
    private static bool TakesNull(ISymbol place, Compilation compilation) => place switch
    {
        IParameterSymbol parameter => Has(parameter, "AllowNullAttribute", compilation) && !IsKeptByRecord(parameter, compilation),
        IPropertySymbol property => GivesNull(property, compilation) ||
                                    (IsAllowedIn(property, compilation) && NeverGivesBackNull(property, compilation)),
        _ => GivesNull(place, compilation),
    };

    private static bool GivesNull(ISymbol member, Compilation compilation) =>
        Has(member, "MaybeNullAttribute", compilation) ||
        (member is IPropertySymbol { GetMethod: { } getter } && HasAttribute(getter.GetReturnTypeAttributes(), Attributes + "MaybeNullAttribute", compilation));

    /// <summary><c>[AllowNull]</c> of a property: of a referenced assembly, it is read from the setter's value.</summary>
    private static bool IsAllowedIn(IPropertySymbol property, Compilation compilation) =>
        Has(property, "AllowNullAttribute", compilation) ||
        (property.SetMethod?.Parameters.LastOrDefault() is { } value && Has(value, "AllowNullAttribute", compilation));

    /// <summary>A positional parameter of a record is kept by the property of its name, which gives it back.</summary>
    private static bool IsKeptByRecord(IParameterSymbol parameter, Compilation compilation) =>
        parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { IsRecord: true } record } &&
        record.GetMembers(parameter.Name).OfType<IPropertySymbol>().Any(p => !NeverGivesBackNull(p, compilation));

    /// <summary>
    /// Whether an <c>[AllowNull]</c> property cannot give back the null it is given: .NET's own, or one whose setter is
    /// written out, so that what it stores and what the getter returns are checked. An auto setter stores the null as it is.
    /// </summary>
    private static bool NeverGivesBackNull(IPropertySymbol property, Compilation compilation) =>
        property.SetMethod is { } setter &&
        (IsDotNets(setter, compilation) ||
         setter.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null }));

    /// <summary>.NET's own attribute of <c>System.Diagnostics.CodeAnalysis</c>: one of the same name, made by hand, says nothing here.</summary>
    private static bool Has(ISymbol place, string attribute, Compilation compilation) =>
        HasAttribute(place.GetAttributes(), Attributes + attribute, compilation);

    private static bool HasAttribute(ImmutableArray<AttributeData> attributes, string fullName, Compilation compilation) =>
        attributes.Any(a => IsDotNetAttribute(a, fullName, compilation));

    private static bool IsDotNetAttribute(AttributeData attribute, string fullName, Compilation compilation) =>
        attribute.AttributeConstructor is { } constructor &&
        string.Equals(attribute.AttributeClass?.ToDisplayString(), fullName, StringComparison.Ordinal) &&
        IsDotNets(constructor, compilation);

    private static string Shown(ITypeSymbol type) =>
        type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static void Report(OperationAnalysisContext ctx, Location location, string fixKind, string subject, string detail) =>
        ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UncheckedBoundaryCall,
            location,
            isCandidate: false,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", fixKind),
            relatedLocation: null,
            relatedHeading: null,
            subject,
            detail));
}
