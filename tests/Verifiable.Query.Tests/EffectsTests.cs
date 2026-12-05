using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Requirement R10: the domain returns effects as values, and the shell must handle every one. A
/// generator turns declared effects into a union type and a shell interface; an unhandled effect fails
/// the build.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class EffectsTests
{
    private const string Source = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        [Effects]
        public partial interface IBookingEffects
        {
            void SendConfirmation(string email, int bookingId);
            void ChargeCard(int bookingId, decimal amount);
        }

        [Verifiable]
        public static class Bookings
        {
            public static ImmutableList<BookingEffect> Confirm(int bookingId, string email, decimal amount)
            {
                Spec.Requires(bookingId > 0 && amount >= 0m && amount <= 100000m, "A valid booking.");
                return ImmutableList.Create(
                    BookingEffects.ChargeCard(bookingId, amount),
                    BookingEffects.SendConfirmation(email, bookingId));
            }
        }

        public sealed class Shell : IBookingEffects
        {
            public List<string> Log { get; } = new();
            public void SendConfirmation(string email, int bookingId) => Log.Add($"mail {email} #{bookingId}");
            public void ChargeCard(int bookingId, decimal amount) => Log.Add($"charge #{bookingId} {amount}");
        }
        """;

    private static string Write(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-effects-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "Booking.cs");
        File.WriteAllText(file, source);
        return file;
    }

    private static (int Code, JsonElement[] Diags) Check(string source)
    {
        using var o = new StringWriter();
        var code = Program.Run(["check", "--file", Write(source), "--format", "json"], null, o, new StringWriter());
        return (code, JsonDocument.Parse(o.ToString()).RootElement.GetProperty("diagnostics").EnumerateArray().Select(d => d.Clone()).ToArray());
    }

    [Fact]
    public void DomainCodeReturningEffects_IsProved()
    {
        var (code, diags) = Check(Source);
        Assert.True(code == 0, string.Join("\n", diags.Select(d => d.GetRawText())));
    }

    [Fact]
    public void AShellThatDoesNotHandleAnEffect_FailsTheBuild()
    {
        var (code, diags) = Check(Source.Replace("\r\n", "\n").Replace("    public void ChargeCard(int bookingId, decimal amount) => Log.Add($\"charge #{bookingId} {amount}\");\n", string.Empty));
        Assert.Equal(3, code);
        Assert.Contains(diags, d => d.GetProperty("rule").GetString() == "CS0535" && d.GetProperty("summary").GetString()!.Contains("ChargeCard"));

        // Adding an effect to the declaration breaks every shell that does not handle it yet.
        var (added, addedDiags) = Check(Source.Replace("    void ChargeCard(int bookingId, decimal amount);", "    void ChargeCard(int bookingId, decimal amount);\n    void Refund(int bookingId);"));
        Assert.Equal(3, added);
        Assert.Contains(addedDiags, d => d.GetProperty("summary").GetString()!.Contains("Refund"));
    }

    [Fact]
    public void TheShellPerformsEveryEffectInOrder()
    {
        var loaded = WorkspaceLoader.Load(null, new[] { Write(Source) }, null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);

        var effects = assembly!.GetType("Bookings")!.GetMethod("Confirm")!.Invoke(null, [7, "a@b.c", 120m])!;
        var shell = Activator.CreateInstance(assembly.GetType("Shell")!)!;
        assembly.GetType("BookingEffectDispatch")!.GetMethod("HandleAll")!.Invoke(null, [shell, effects]);

        var log = ((IEnumerable)shell.GetType().GetProperty("Log")!.GetValue(shell)!).Cast<string>().ToArray();
        Assert.Equal(new[] { "charge #7 120", "mail a@b.c #7" }, log);

        var union = assembly.GetType("BookingEffect")!;
        Assert.True(union.IsAbstract);
        Assert.Equal(new[] { "ChargeCard", "SendConfirmation" }, union.GetNestedTypes().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.All(union.GetNestedTypes(), t => Assert.True(t.IsSealed));
        Assert.Empty(union.GetConstructors()); // no public constructor
        // C# requires the copy constructor to be protected; it is the only non-private one, and it refuses other types.
        var family = Assert.Single(union.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic), c => !c.IsPrivate);
        Assert.Equal(new[] { union }, family.GetParameters().Select(p => p.ParameterType).ToArray());
    }

    [Fact]
    public void WithOnAGeneratedCase_StillWorks()
    {
        var source = Source.Replace("public sealed class Shell", """
            public static class Retry
            {
                public static BookingEffect.ChargeCard Double(BookingEffect.ChargeCard c) => c with { Amount = c.Amount * 2 };
            }

            public sealed class Shell
            """);
        var loaded = WorkspaceLoader.Load(null, new[] { Write(source) }, null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);
        var charge = assembly!.GetType("BookingEffects")!.GetMethod("ChargeCard")!.Invoke(null, [7, 60m])!;
        var doubled = assembly.GetType("Retry")!.GetMethod("Double")!.Invoke(null, [charge])!;
        Assert.Equal("ChargeCard { BookingId = 7, Amount = 120 }", doubled.ToString());
        Assert.Equal(charge.GetType(), doubled.GetType());
    }

    [Fact]
    public void ARecordDerivingFromTheUnion_DoesNotBuild_AndAnotherAssemblyCannotDeriveAtAll()
    {
        var rogue = """

            public sealed record Rogue : BookingEffect
            {
                public Rogue() : base(BookingEffects.ChargeCard(1, 1m)) { }
            }
            """.ReplaceLineEndings("\n");
        var (code, diags) = Check(Source + rogue);
        Assert.Equal(3, code);
        Assert.Contains(diags, d => d.GetProperty("rule").GetString() == "CS0534" && d.GetProperty("summary").GetString()!.Contains("OnlyTheGeneratedCasesMayDeriveFromThisUnion"));

        // Overriding the member on purpose builds, but is reported.
        var overriding = rogue.Replace("{ }\n}", "{ }\n    private protected override void OnlyTheGeneratedCasesMayDeriveFromThisUnion() { }\n}");
        (code, diags) = Check(Source + overriding);
        Assert.Equal(1, code);
        var hit = Assert.Single(diags);
        Assert.Equal("VER209", hit.GetProperty("rule").GetString());
        Assert.Contains("closed", hit.GetProperty("summary").GetString());

        // In another assembly the union's private protected member cannot even be overridden.
        var loaded = WorkspaceLoader.Load(null, new[] { Write(Source) }, null);
        using var image = new MemoryStream();
        Assert.True(loaded.Compilation!.Emit(image).Success);
        var outside = CSharpCompilation.Create("Outside",
            [CSharpSyntaxTree.ParseText(overriding)],
            loaded.Compilation.References.Append(MetadataReference.CreateFromImage(image.ToArray())),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Contains(outside.GetDiagnostics(), d => d.Id is "CS0115" or "CS0534" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task AsyncEffectsUnderAssemblyVerifiable_ProveCleanly_AndDispatchAsynchronously()
    {
        const string asyncSource = """
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Threading;
            using System.Threading.Tasks;
            using Verifiable.Contracts;

            [assembly: Verifiable]

            [Effects]
            public partial interface IAsyncBookingEffects
            {
                Task SendConfirmationAsync(string email, int bookingId, CancellationToken cancellationToken = default);
                ValueTask ChargeCardAsync(int bookingId, decimal amount, CancellationToken ct);
                void Audit(string message);
                Task PingAsync(CancellationToken ct);
            }

            public static class AsyncBookings
            {
                public static ImmutableList<AsyncBookingEffect> Confirm(int bookingId, string email, decimal amount)
                {
                    Spec.Requires(bookingId > 0 && amount >= 0m && amount <= 100000m, "A valid booking.");
                    return ImmutableList.Create(
                        AsyncBookingEffects.ChargeCardAsync(bookingId, amount),
                        AsyncBookingEffects.SendConfirmationAsync(email, bookingId),
                        AsyncBookingEffects.Audit("ok"),
                        AsyncBookingEffects.PingAsync());
                }
            }

            [Unverifiable]
            public sealed class AsyncShell : IAsyncBookingEffects
            {
                public List<string> Log { get; } = new();

                public async Task SendConfirmationAsync(string email, int bookingId, CancellationToken cancellationToken = default)
                {
                    await Task.Yield();
                    Log.Add($"mail {email} #{bookingId}");
                }

                public ValueTask ChargeCardAsync(int bookingId, decimal amount, CancellationToken ct)
                {
                    Log.Add($"charge #{bookingId} {amount}");
                    return ValueTask.CompletedTask;
                }

                public void Audit(string message) => Log.Add($"audit {message}");

                public Task PingAsync(CancellationToken ct)
                {
                    Log.Add("ping");
                    return Task.CompletedTask;
                }
            }
            """;

        var (code, diags) = Check(asyncSource);
        Assert.True(code == 0, string.Join("\n", diags.Select(d => d.GetRawText())));

        var loaded = WorkspaceLoader.Load(null, new[] { Write(asyncSource) }, null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);

        var effects = assembly!.GetType("AsyncBookings")!.GetMethod("Confirm")!.Invoke(null, [7, "a@b.c", 120m])!;
        var shell = Activator.CreateInstance(assembly.GetType("AsyncShell")!)!;
        var vt = (System.Threading.Tasks.ValueTask)assembly.GetType("AsyncBookingEffectDispatch")!
            .GetMethod("HandleAllAsync")!
            .Invoke(null, [shell, effects, default(System.Threading.CancellationToken)])!;
        await vt;

        var log = ((IEnumerable)shell.GetType().GetProperty("Log")!.GetValue(shell)!).Cast<string>().ToArray();
        Assert.Equal(new[] { "charge #7 120", "mail a@b.c #7", "audit ok", "ping" }, log);

        // Manual subtype of an async effects union is still blocked by VER209.
        var rogue = """

            public sealed record RogueAsync : AsyncBookingEffect
            {
                public RogueAsync() : base(AsyncBookingEffects.PingAsync()) { }
                private protected override void OnlyTheGeneratedCasesMayDeriveFromThisUnion() { }
            }
            """;
        (code, diags) = Check(asyncSource + rogue);
        Assert.Equal(1, code);
        Assert.Contains(diags, d => d.GetProperty("rule").GetString() == "VER209");
    }

    [Theory]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    int ChargeCard(int bookingId, decimal amount);", "must return void")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    System.Threading.Tasks.Task<int> ChargeCard(int bookingId, decimal amount);", "must return void, Task, or ValueTask")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    System.Threading.Tasks.ValueTask<string> ChargeCard(int bookingId, decimal amount);", "must return void, Task, or ValueTask")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    System.Threading.Tasks.Task ChargeCard(System.Threading.CancellationToken ct, int bookingId);", "only as its final parameter")]
    [InlineData("public partial interface IBookingEffects", "public interface IBookingEffects", "must be partial")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    void ChargeCard(int bookingId, decimal amount);\n    void ChargeCard(int bookingId);", "declared more than once")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    void ChargeCard(int bookingId, decimal amount) { }", "must not have a body")]
    [InlineData("    void ChargeCard(int bookingId, decimal amount);", "    void ChargeCard(int bookingId, decimal amount);\n    static void Audit(int bookingId) { }", "must not be static")]
    public void BadDeclarations_AreReported(string from, string to, string message)
    {
        var (_, diags) = Check(Source.Replace(from, to));
        Assert.Contains(diags, d => d.GetProperty("rule").GetString() == "VER208" && d.GetProperty("summary").GetString()!.Contains(message));
    }
}
