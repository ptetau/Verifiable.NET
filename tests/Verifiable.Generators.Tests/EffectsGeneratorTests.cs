using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

public class EffectsGeneratorTests
{
    private static (string Source, Compilation Output, ImmutableArray<Diagnostic> Diagnostics) Run(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "EffectsGeneratorTest_" + Guid.NewGuid().ToString("N"),
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new EffectsGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var generated = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
        return (generated, output, diagnostics.AddRange(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)));
    }

    private static (string Generated, Assembly Assembly) CompileAndLoad(string source)
    {
        var (generated, output, diagnostics) = Run(source);
        Assert.True(diagnostics.IsEmpty, string.Join("\n", diagnostics) + "\n" + generated);

        using var ms = new MemoryStream();
        var emit = output.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        ms.Position = 0;
        var alc = new AssemblyLoadContext(null, isCollectible: true);
        return (generated, alc.LoadFromStream(ms));
    }

    [Fact]
    public void SyncEffects_PreserveHandleAndHandleAll_AndEmitHandleAsyncWithoutWarnings()
    {
        var source = """
            using System.Threading;
            using Verifiable.Contracts;

            namespace Shop;

            [Effects]
            public partial interface IAuditEffects
            {
                void Record(string message);
            }
            """;

        var (generated, _) = CompileAndLoad(source);
        Assert.Contains("public static void Handle(this IAuditEffects shell, AuditEffect effect)", generated);
        Assert.Contains("public static void HandleAll(this IAuditEffects shell, global::System.Collections.Generic.IEnumerable<AuditEffect> effects)", generated);
        Assert.Contains("public static global::System.Threading.Tasks.ValueTask HandleAsync(this IAuditEffects shell, AuditEffect effect, global::System.Threading.CancellationToken cancellationToken = default)", generated);
        Assert.Contains("public static global::System.Threading.Tasks.ValueTask HandleAllAsync(this IAuditEffects shell, global::System.Collections.Generic.IEnumerable<AuditEffect> effects, global::System.Threading.CancellationToken cancellationToken = default)", generated);
    }

    [Fact]
    public async Task AsyncEffects_WithTaskValueTaskMixedAndTrailingCancellationToken_ExecuteInOrder()
    {
        var source = """
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Threading;
            using System.Threading.Tasks;
            using Verifiable.Contracts;

            namespace Shop;

            [Effects]
            public partial interface IPaymentEffects
            {
                Task ChargeAsync(int orderId, decimal amount, CancellationToken cancellationToken = default);
                ValueTask SendReceiptAsync(string email, CancellationToken ct);
                void LogSync(string note, CancellationToken ct);
                Task FlushAsync(CancellationToken ct);
                Task PingAsync();
            }

            public static class Workflows
            {
                public static ImmutableList<PaymentEffect> Run(int orderId, string email, decimal amount) =>
                    ImmutableList.Create(
                        PaymentEffects.ChargeAsync(orderId, amount),
                        PaymentEffects.LogSync("charged"),
                        PaymentEffects.SendReceiptAsync(email),
                        PaymentEffects.PingAsync(),
                        PaymentEffects.FlushAsync());
            }

            public sealed class FakeShell : IPaymentEffects
            {
                public List<string> Events { get; } = new();
                public CancellationToken LastToken { get; private set; }

                public async Task ChargeAsync(int orderId, decimal amount, CancellationToken cancellationToken = default)
                {
                    LastToken = cancellationToken;
                    await Task.Yield();
                    Events.Add($"charge:{orderId}:{amount}:canceled={cancellationToken.IsCancellationRequested}");
                }

                public ValueTask SendReceiptAsync(string email, CancellationToken ct)
                {
                    LastToken = ct;
                    Events.Add($"receipt:{email}");
                    return ValueTask.CompletedTask;
                }

                public void LogSync(string note, CancellationToken ct)
                {
                    LastToken = ct;
                    Events.Add($"log:{note}");
                }

                public Task FlushAsync(CancellationToken ct)
                {
                    LastToken = ct;
                    Events.Add("flush");
                    return Task.CompletedTask;
                }

                public Task PingAsync()
                {
                    Events.Add("ping");
                    return Task.CompletedTask;
                }
            }
            """;

        var (generated, asm) = CompileAndLoad(source);
        Assert.DoesNotContain("public static void Handle(", generated);
        Assert.DoesNotContain("public static void HandleAll(", generated);
        Assert.Contains("public sealed record FlushAsync() : PaymentEffect", generated);
        Assert.Contains("public static PaymentEffect ChargeAsync(int orderId, decimal amount) => new PaymentEffect.ChargeAsync(orderId, amount);", generated);

        var effects = asm.GetType("Shop.Workflows")!.GetMethod("Run")!.Invoke(null, [42, "a@b.c", 19.5m])!;
        var shell = Activator.CreateInstance(asm.GetType("Shop.FakeShell")!)!;
        var dispatch = asm.GetType("Shop.PaymentEffectDispatch")!;
        using var cts = new CancellationTokenSource();

        var vt = (ValueTask)dispatch.GetMethod("HandleAllAsync")!.Invoke(null, [shell, effects, cts.Token])!;
        await vt;

        var events = (List<string>)shell.GetType().GetProperty("Events")!.GetValue(shell)!;
        Assert.Equal(
            ["charge:42:19.5:canceled=False", "log:charged", "receipt:a@b.c", "ping", "flush"],
            events);
        Assert.Equal(cts.Token, (CancellationToken)shell.GetType().GetProperty("LastToken")!.GetValue(shell)!);

        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var canceledTask = (ValueTask)dispatch.GetMethod("HandleAllAsync")!.Invoke(null, [shell, effects, canceledCts.Token])!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceledTask);
    }

    [Theory]
    [InlineData("Task<int> Bad(int x);", "must return void, Task, or ValueTask")]
    [InlineData("ValueTask<string> Bad(int x);", "must return void, Task, or ValueTask")]
    [InlineData("Task Bad(CancellationToken ct, int x);", "only as its final parameter")]
    [InlineData("Task Bad(CancellationToken a, CancellationToken b);", "only as its final parameter")]
    public void InvalidAsyncEffects_ReportVER208(string signature, string expectedText)
    {
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Verifiable.Contracts;

            [Effects]
            public partial interface IBadEffects
            {
                {{signature}}
            }
            """;

        var (_, _, diags) = Run(source);
        Assert.Contains(diags, d => d.Id == "VER208" && d.GetMessage().Contains(expectedText));
    }
}
