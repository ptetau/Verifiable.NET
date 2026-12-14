using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;

using Verifiable.Generators;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Requirement R10: effects for the outer shell. A partial interface marked <c>[Effects]</c> lists the
/// effects as <c>void</c> methods. The generator emits a closed union of effect values — an abstract
/// record with one sealed record per method — that pure code returns instead of performing I/O, and a
/// <c>Handle</c> / <c>HandleAll</c> dispatcher. The shell implements the interface, so every effect must
/// have a handler or the build fails (CS0535), which is why an effect may not have a default body. The union is
/// closed: its own constructor is private, a <c>private protected abstract</c> member stops other assemblies from
/// deriving, its copy constructor (which C# requires to be protected) refuses any type but the generated cases, and
/// <c>EffectsUnionAnalyzer</c> reports a type in the same project that derives from it (VER209).
/// </summary>
#if VERIFIABLE_ANALYZERS
// The analyzers compile this file too, to replay the generator on the whole compilation (#354, #355): there it is no
// generator the compiler loads, only one ContractMetadataAuthorAnalyzer runs.
internal sealed class EffectsGenerator : IIncrementalGenerator
#else
[Generator(LanguageNames.CSharp)]
public sealed class EffectsGenerator : IIncrementalGenerator
#endif
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var declarations = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Verifiable.Contracts.EffectsAttribute",
            static (node, _) => node is InterfaceDeclarationSyntax,
            static (ctx, _) => (Symbol: (INamedTypeSymbol)ctx.TargetSymbol, Syntax: (InterfaceDeclarationSyntax)ctx.TargetNode,
                // Only the Verifiable.Contracts assembly's attribute: a look-alike declared elsewhere generates nothing (#250).
                Contracts: ctx.Attributes.Any(a => Verifiable.Shared.CheckedCodeRules.IsContracts(a.AttributeClass))))
            .Where(static d => d.Contracts);
        context.RegisterSourceOutput(declarations, static (spc, d) => Emit(spc, d.Symbol, d.Syntax));
    }

    /// <summary>The <c>GeneratedCode</c> tool name on a union, which <c>EffectsUnionAnalyzer</c> looks for.</summary>
    internal const string ToolName = "Verifiable.Generators.EffectsGenerator";

    private const string SealMember = "OnlyTheGeneratedCasesMayDeriveFromThisUnion";

    /// <summary><c>IBookingEffects</c> → <c>BookingEffect</c>.</summary>
    internal static string UnionName(string interfaceName)
    {
        var name = interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsUpper(interfaceName[1]) ? interfaceName.Substring(1) : interfaceName;
        if (name.EndsWith("Effects", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 1);
        return name == interfaceName ? name + "Effect" : name;
    }

    private static string Pascal(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name.Substring(1);

    private static bool IsAllowedEffectReturn(IMethodSymbol m)
    {
        if (m.ReturnsVoid) return true;
        var ret = m.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return ret is "global::System.Threading.Tasks.Task" or "global::System.Threading.Tasks.ValueTask";
    }

    private static bool IsCancellationToken(IParameterSymbol p) =>
        p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == "global::System.Threading.CancellationToken";

    private static bool HasTrailingCancellationToken(IMethodSymbol m) =>
        m.Parameters.Length > 0 && IsCancellationToken(m.Parameters[m.Parameters.Length - 1]);

    private static IReadOnlyList<IParameterSymbol> DataParameters(IMethodSymbol m) =>
        HasTrailingCancellationToken(m)
            ? m.Parameters.Take(m.Parameters.Length - 1).ToList()
            : m.Parameters;

    private static void Emit(SourceProductionContext spc, INamedTypeSymbol iface, InterfaceDeclarationSyntax syntax)
    {
        var loc = syntax.Identifier.GetLocation();
        void Fail(string message) => spc.ReportDiagnostic(Diagnostic.Create(GeneratorDescriptors.InvalidEffects, loc, message));

        if (!syntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword))) { Fail($"Effects interface `{iface.Name}` must be partial."); return; }
        if (iface.ContainingType is not null) { Fail($"Effects interface `{iface.Name}` must not be nested."); return; }

        var methods = iface.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary).ToList();
        if (methods.Count == 0) { Fail($"Effects interface `{iface.Name}` declares no effects."); return; }
        var ok = true;
        foreach (var m in methods)
        {
            if (!IsAllowedEffectReturn(m)) { Fail($"Effect `{iface.Name}.{m.Name}` must return void, Task, or ValueTask: the shell performs it, the domain does not wait for an answer."); ok = false; }
            if (m.IsGenericMethod) { Fail($"Effect `{iface.Name}.{m.Name}` must not be generic."); ok = false; }
            if (m.Parameters.Any(p => p.RefKind != RefKind.None)) { Fail($"Effect `{iface.Name}.{m.Name}` must not have ref or out parameters."); ok = false; }
            for (var i = 0; i < m.Parameters.Length - 1; i++)
            {
                if (IsCancellationToken(m.Parameters[i]))
                {
                    Fail($"Effect `{iface.Name}.{m.Name}` may declare at most one CancellationToken, and only as its final parameter.");
                    ok = false;
                    break;
                }
            }
            if (m.IsStatic) { Fail($"Effect `{iface.Name}.{m.Name}` must not be static: the shell performs it, so it must be an instance method every shell implements."); ok = false; }
            else if (!m.IsAbstract) { Fail($"Effect `{iface.Name}.{m.Name}` must not have a body: a default body lets a shell that does not handle the effect compile, and the effect would silently do nothing. Declare it without a body, so every shell must handle it (CS0535)."); ok = false; }
        }
        var dup = methods.GroupBy(m => m.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) { Fail($"Effect `{iface.Name}.{dup.Key}` is declared more than once; give each effect its own name."); ok = false; }
        if (!ok) return;

        var union = UnionName(iface.Name);
        var ns = iface.ContainingNamespace.IsGlobalNamespace ? null : iface.ContainingNamespace.ToDisplayString();
        var access = iface.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";
        string T(ITypeSymbol t) => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        var hasAsyncMethods = methods.Any(m => !m.ReturnsVoid);
        var hasAsyncOrToken = hasAsyncMethods || methods.Any(HasTrailingCancellationToken);

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        if (ns is not null) sb.AppendLine($"namespace {ns};");
        sb.AppendLine();
        sb.AppendLine($"/// <summary>The effects of <see cref=\"{iface.Name}\"/> as values: pure code returns them, the shell performs them.</summary>");
        sb.AppendLine($"[global::System.CodeDom.Compiler.GeneratedCode(\"{ToolName}\", \"1.0\")]");
        sb.AppendLine($"{access} abstract record {union}");
        sb.AppendLine("{");
        sb.AppendLine($"    // Closed: only the cases below can derive from {union}.");
        sb.AppendLine($"    private {union}() {{ }}");
        sb.AppendLine();
        sb.AppendLine("    // C# makes a record's copy constructor protected; this one refuses any type but the cases below.");
        sb.AppendLine($"    protected {union}({union} original)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if (GetType().DeclaringType != typeof({union}))");
        sb.AppendLine($"            throw new global::System.InvalidOperationException(\"Only the generated cases of {union} may derive from it.\");");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    // Other assemblies cannot override this, so they cannot derive from the union at all.");
        sb.AppendLine($"    private protected abstract void {SealMember}();");
        foreach (var m in methods)
        {
            var dataParams = DataParameters(m);
            var fields = string.Join(", ", dataParams.Select(p => $"{T(p.Type)} {Pascal(p.Name)}"));
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>Asks the shell to perform <see cref=\"{iface.Name}.{m.Name}\"/>.</summary>");
            sb.AppendLine($"    public sealed record {m.Name}({fields}) : {union}");
            sb.AppendLine("    {");
            sb.AppendLine($"        private protected override void {SealMember}() {{ }}");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        sb.AppendLine();
        // Factories for verified code: the prover does not lower constructors of records that derive from a
        // record, so pure code calls these instead of `new`. They are trusted constructors with no logic.
        sb.AppendLine($"/// <summary>Creates <see cref=\"{union}\"/> values in verified code.</summary>");
        sb.AppendLine($"{access} static class {union}s");
        sb.AppendLine("{");
        foreach (var m in methods)
        {
            var dataParams = DataParameters(m);
            var ps = string.Join(", ", dataParams.Select(p => $"{T(p.Type)} {p.Name}"));
            var args = string.Join(", ", dataParams.Select(p => p.Name));
            sb.AppendLine($"    /// <summary>Asks the shell to perform <see cref=\"{iface.Name}.{m.Name}\"/>.</summary>");
            sb.AppendLine("    [global::Verifiable.Contracts.PureAxiom]");
            sb.AppendLine($"    public static {union} {m.Name}({ps}) => new {union}.{m.Name}({args});");
        }
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"/// <summary>Runs <see cref=\"{union}\"/> values against a shell that implements <see cref=\"{iface.Name}\"/>.</summary>");
        sb.AppendLine($"{access} static class {union}Dispatch");
        sb.AppendLine("{");
        if (!hasAsyncOrToken)
        {
            sb.AppendLine($"    /// <summary>Performs one effect.</summary>");
            sb.AppendLine($"    public static void Handle(this {iface.Name} shell, {union} effect)");
            sb.AppendLine("    {");
            sb.AppendLine("        switch (effect)");
            sb.AppendLine("        {");
            foreach (var m in methods)
            {
                var args = string.Join(", ", DataParameters(m).Select(p => $"e.{Pascal(p.Name)}"));
                sb.AppendLine($"            case {union}.{m.Name} e: shell.{m.Name}({args}); return;");
            }
            sb.AppendLine($"            default: throw new global::System.ArgumentOutOfRangeException(nameof(effect), effect, \"Unknown {union}.\");");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>Performs effects in order.</summary>");
            sb.AppendLine($"    public static void HandleAll(this {iface.Name} shell, global::System.Collections.Generic.IEnumerable<{union}> effects)");
            sb.AppendLine("    {");
            sb.AppendLine("        foreach (var effect in effects) shell.Handle(effect);");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        sb.AppendLine($"    /// <summary>Asynchronously performs one effect.</summary>");
        if (hasAsyncMethods)
        {
            sb.AppendLine($"    public static async global::System.Threading.Tasks.ValueTask HandleAsync(this {iface.Name} shell, {union} effect, global::System.Threading.CancellationToken cancellationToken = default)");
            sb.AppendLine("    {");
            sb.AppendLine("        cancellationToken.ThrowIfCancellationRequested();");
            sb.AppendLine("        switch (effect)");
            sb.AppendLine("        {");
            foreach (var m in methods)
            {
                var argParts = DataParameters(m).Select(p => $"e.{Pascal(p.Name)}").ToList();
                if (HasTrailingCancellationToken(m)) argParts.Add("cancellationToken");
                var args = string.Join(", ", argParts);
                if (m.ReturnsVoid)
                {
                    sb.AppendLine($"            case {union}.{m.Name} e: shell.{m.Name}({args}); return;");
                }
                else
                {
                    sb.AppendLine($"            case {union}.{m.Name} e: await shell.{m.Name}({args}).ConfigureAwait(false); return;");
                }
            }
            sb.AppendLine($"            default: throw new global::System.ArgumentOutOfRangeException(nameof(effect), effect, \"Unknown {union}.\");");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>Asynchronously performs effects in order.</summary>");
            sb.AppendLine($"    public static async global::System.Threading.Tasks.ValueTask HandleAllAsync(this {iface.Name} shell, global::System.Collections.Generic.IEnumerable<{union}> effects, global::System.Threading.CancellationToken cancellationToken = default)");
            sb.AppendLine("    {");
            sb.AppendLine("        foreach (var effect in effects)");
            sb.AppendLine("        {");
            sb.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
            sb.AppendLine("            await shell.HandleAsync(effect, cancellationToken).ConfigureAwait(false);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine($"    public static global::System.Threading.Tasks.ValueTask HandleAsync(this {iface.Name} shell, {union} effect, global::System.Threading.CancellationToken cancellationToken = default)");
            sb.AppendLine("    {");
            sb.AppendLine("        if (cancellationToken.IsCancellationRequested)");
            sb.AppendLine("        {");
            sb.AppendLine("            return new global::System.Threading.Tasks.ValueTask(global::System.Threading.Tasks.Task.FromCanceled(cancellationToken));");
            sb.AppendLine("        }");
            sb.AppendLine("        switch (effect)");
            sb.AppendLine("        {");
            foreach (var m in methods)
            {
                var argParts = DataParameters(m).Select(p => $"e.{Pascal(p.Name)}").ToList();
                if (HasTrailingCancellationToken(m)) argParts.Add("cancellationToken");
                var args = string.Join(", ", argParts);
                sb.AppendLine($"            case {union}.{m.Name} e: shell.{m.Name}({args}); return default;");
            }
            sb.AppendLine($"            default: throw new global::System.ArgumentOutOfRangeException(nameof(effect), effect, \"Unknown {union}.\");");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    /// <summary>Asynchronously performs effects in order.</summary>");
            sb.AppendLine($"    public static global::System.Threading.Tasks.ValueTask HandleAllAsync(this {iface.Name} shell, global::System.Collections.Generic.IEnumerable<{union}> effects, global::System.Threading.CancellationToken cancellationToken = default)");
            sb.AppendLine("    {");
            sb.AppendLine("        foreach (var effect in effects)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (cancellationToken.IsCancellationRequested)");
            sb.AppendLine("            {");
            sb.AppendLine("                return new global::System.Threading.Tasks.ValueTask(global::System.Threading.Tasks.Task.FromCanceled(cancellationToken));");
            sb.AppendLine("            }");
            sb.AppendLine("            _ = shell.HandleAsync(effect, cancellationToken);");
            sb.AppendLine("        }");
            sb.AppendLine("        return default;");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        spc.AddSource($"{iface.Name}.Effects.g.cs", Verifiable.Shared.GeneratorOutputMarker.Stamp(sb.ToString()));
    }
}
