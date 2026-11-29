using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Break-it round 3: tool results that are wrong today, for effects (R10), the data check (R9), change impact (R7)
/// and clause coverage (R1). Each test asserts the current behaviour; a test marked <c>// BUG:</c> pins down a wrong
/// result, so it fails once the bug is fixed, and then its assertion is turned around.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class RedTeam3Tests
{
    private static string Dir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-rt3-" + prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (int Code, JsonElement Root) Run(params string[] args)
    {
        using var o = new StringWriter();
        var code = Program.Run(args.Append("--format").Append("json").ToArray(), null, o, new StringWriter());
        return (code, JsonDocument.Parse(o.ToString()).RootElement.Clone());
    }

    // ---- R10: effects ----------------------------------------------------------------------------------------------

    private const string Effects = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        [Effects]
        public partial interface IBookingEffects
        {
            void SendConfirmation(string email, int bookingId);
            void ChargeCard(int bookingId, decimal amount);
            // Added later, with a default body so existing shells keep compiling.
            void RefundCard(int bookingId, decimal amount) { }
        }

        // Not one of the generated cases: it derives through the union's protected copy constructor.
        public sealed record Rogue : BookingEffect
        {
            public Rogue() : base(BookingEffects.ChargeCard(1, 1m)) { }
        }

        [Verifiable]
        public static class Bookings
        {
            public static ImmutableList<BookingEffect> Cancel(int bookingId)
            {
                Spec.Requires(bookingId > 0, "A booking.");
                return ImmutableList.Create(BookingEffects.RefundCard(bookingId, 10m));
            }
        }

        // Written before RefundCard existed: it handles the other two effects only.
        public sealed class Shell : IBookingEffects
        {
            public List<string> Log { get; } = new();
            public void SendConfirmation(string email, int bookingId) => Log.Add($"mail {email} #{bookingId}");
            public void ChargeCard(int bookingId, decimal amount) => Log.Add($"charge #{bookingId} {amount}");
        }
        """;

    private static string Write(string source)
    {
        var file = Path.Combine(Dir("effects"), "Booking.cs");
        File.WriteAllText(file, source);
        return file;
    }

    [Fact]
    public void Effects_ANewEffectWithADefaultBody_IsVER208()
    {
        // Fixed (#90): an effect declared with a default body would let every old shell compile, and the effect would
        // do nothing when handled. It is now VER208, so the shells must be updated (CS0535 once the body is removed).
        var (code, root) = Run("check", "--file", Write(Effects));
        Assert.NotEqual(0, code);
        Assert.Contains(root.GetProperty("diagnostics").EnumerateArray(), d =>
            d.GetProperty("rule").GetString() == "VER208" &&
            d.GetProperty("summary").GetString()!.Contains("RefundCard") &&
            d.GetProperty("summary").GetString()!.Contains("must not have a body"));
    }

    [Fact]
    public void Effects_TheUnionIsClosed_ARecordDerivingThroughTheCopyConstructorDoesNotBuild()
    {
        // Fixed (#90): a record's synthesized copy constructor is protected, so any record could derive from the union,
        // and Handle then threw for it. The union now has an abstract member only its own cases override, so `Rogue`
        // is a compile error (CS0534); in another assembly it cannot be overridden at all.
        var handled = Effects.Replace("    void RefundCard(int bookingId, decimal amount) { }", "    void RefundCard(int bookingId, decimal amount);")
            .Replace("    public void ChargeCard(int bookingId, decimal amount) => Log.Add($\"charge #{bookingId} {amount}\");",
                "    public void ChargeCard(int bookingId, decimal amount) => Log.Add($\"charge #{bookingId} {amount}\");\n    public void RefundCard(int bookingId, decimal amount) => Log.Add($\"refund #{bookingId} {amount}\");");
        var (code, root) = Run("check", "--file", Write(handled));
        Assert.Equal(3, code);
        var cs = Assert.Single(root.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("CS0534", cs.GetProperty("rule").GetString());
        Assert.Contains("Rogue", cs.GetProperty("summary").GetString());

        // Overriding that member on purpose is VER209, and the copy constructor refuses every type but the generated
        // cases, so such a value cannot even be made.
        var file = Write(handled.Replace("    public Rogue() : base(BookingEffects.ChargeCard(1, 1m)) { }",
            "    public Rogue() : base(BookingEffects.ChargeCard(1, 1m)) { }\n    private protected override void OnlyTheGeneratedCasesMayDeriveFromThisUnion() { }"));
        (code, root) = Run("check", "--file", file);
        Assert.Equal(1, code);
        var hit = Assert.Single(root.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("VER209", hit.GetProperty("rule").GetString());
        Assert.Contains("Rogue", hit.GetProperty("summary").GetString());

        var loaded = WorkspaceLoader.Load(null, new[] { file }, null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);
        var thrown = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(assembly!.GetType("Rogue")!));
        Assert.IsType<InvalidOperationException>(thrown.InnerException);

        // The generated cases still work, refunds included.
        var effects = assembly!.GetType("Bookings")!.GetMethod("Cancel")!.Invoke(null, [7])!;
        var shell = Activator.CreateInstance(assembly.GetType("Shell")!)!;
        assembly.GetType("BookingEffectDispatch")!.GetMethod("HandleAll")!.Invoke(null, [shell, effects]);
        var log = ((IEnumerable)shell.GetType().GetProperty("Log")!.GetValue(shell)!).Cast<string>().ToArray();
        Assert.Equal(new[] { "refund #7 10" }, log);
    }

    // ---- R9: data check --------------------------------------------------------------------------------------------

    private const string DataDomain = """
        using Verifiable.Contracts;

        [Verifiable]
        public enum Status { Open, Closed }

        public sealed record Booking(int Nights, Status Status)
        {
            public int Guests { get; init; }

            [Invariant("Stays are 1 to 30 nights.")]
            public bool ShortStay => Nights >= 1 && Nights <= 30;

            [Invariant("At most 4 guests.")]
            public bool FewGuests => Guests <= 4;
        }
        """;

    private static (int Code, JsonElement Root) Data(string csv)
    {
        var dir = Dir("data");
        File.WriteAllText(Path.Combine(dir, "Domain.cs"), DataDomain);
        File.WriteAllText(Path.Combine(dir, "rows.csv"), csv);
        return Run("data", "--file", Path.Combine(dir, "Domain.cs"), "--type", "Booking", "--rows", Path.Combine(dir, "rows.csv"));
    }

    [Fact]
    public void Data_AnInitPropertyColumnIsBound_SoItsInvariantSeesTheValue()
    {
        // `Guests` is an init-only property, not a constructor parameter. Its column is bound after construction, so the
        // invariant sees 99 guests and the row fails.
        var (code, root) = Data("nights,status,guests\n3,Open,99\n");
        Assert.Equal(1, code);
        Assert.Equal(1, root.GetProperty("failedRows").GetInt32());
        Assert.Contains(root.GetProperty("rules").EnumerateArray(), r => r.GetProperty("rule").GetString() == "Booking.FewGuests");
        var (okCode, ok) = Data("nights,status,guests\n3,Open,4\n");
        Assert.Equal(0, okCode);
        Assert.Equal(0, ok.GetProperty("failedRows").GetInt32());
    }

    [Fact]
    public void Data_AColumnThatBindsToNothing_IsAnInputError()
    {
        var (code, _) = Data("nights,status,guests,nope\n3,Open,1,x\n");
        Assert.Equal(3, code);
    }

    [Fact]
    public void Data_AnUndeclaredValueOfAClosedEnum_FailsTheRow()
    {
        // `Status` is a closed enum ([Verifiable] enum), so proofs assume it is Open or Closed: "7" fails the row.
        var (code, root) = Data("nights,status,guests\n3,7,1\n");
        Assert.Equal(1, code);
        Assert.Equal(1, root.GetProperty("failedRows").GetInt32());
        Assert.Contains("not a declared value", root.GetProperty("rules")[0].GetProperty("reason").GetString());
    }

    // ---- R7: change impact -----------------------------------------------------------------------------------------

    private const string ImpactV1 = """
        using System;
        using Verifiable.Contracts;

        public static class Limits
        {
            public const int MaxNights = 30;
        }

        [ValueTable("2026-01-01", 30)]
        public static partial class TableMax { }

        [Verifiable]
        public static class Rules
        {
            public static bool ShortStay(int nights) => nights >= 1 && nights <= 30;

            public static int Price(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= Limits.MaxNights, "Stays are 1 to 30 nights.");
                Spec.Ensures<int>(r => r >= 0, "Prices are never negative.");
                return nights * 10;
            }

            public static int Fee(int nights)
            {
                Spec.Requires(ShortStay(nights), "A short stay.");
                Spec.Ensures<int>(r => r >= 0, "Fees are never negative.");
                return nights * 2;
            }

            public static bool Allowed(DateOnly day, int nights)
            {
                Spec.Requires(day.DayNumber >= TableMax.FirstDayNumber, "Dates the table covers.");
                Spec.Ensures<bool>(r => r == (nights <= TableMax.For(day)), "Stays up to the limit in force.");
                return nights <= TableMax.For(day);
            }
        }
        """;

    private static (int Code, JsonElement Root) Impact(string v2)
    {
        var dir = Dir("impact");
        Directory.CreateDirectory(Path.Combine(dir, "v1"));
        Directory.CreateDirectory(Path.Combine(dir, "v2"));
        File.WriteAllText(Path.Combine(dir, "v1", "A.cs"), ImpactV1);
        File.WriteAllText(Path.Combine(dir, "v2", "A.cs"), v2);
        var (exportCode, _) = Run("export", Path.Combine(dir, "v1"), "--out", Path.Combine(dir, "v1.json"));
        Assert.Equal(0, exportCode);
        return Run("impact", "--old", Path.Combine(dir, "v1.json"), "--project", Path.Combine(dir, "v2"));
    }

    [Theory]
    [InlineData("public const int MaxNights = 30;", "public const int MaxNights = 14;")]
    [InlineData("nights >= 1 && nights <= 30;", "nights >= 1 && nights <= 7;")]
    [InlineData("[ValueTable(\"2026-01-01\", 30)]", "[ValueTable(\"2026-01-01\", 14)]")]
    public void Impact_ANarrowingThroughAConstantHelperOrValueTable_IsReported(string from, string to)
    {
        // Each edit narrows a precondition or postcondition (30 nights -> 14 or 7) while the contract's text is
        // unchanged. Impact compares what the contract depends on (constant values, helper bodies, value-table rows),
        // so the change is reported, and for a constant or helper Z3 says `narrowed`.
        var v2 = ImpactV1.Replace(from, to);
        Assert.NotEqual(ImpactV1, v2);
        var (_, root) = Impact(v2);
        var changes = root.GetProperty("changes").EnumerateArray().ToList();
        Assert.NotEmpty(changes);
        if (!from.Contains("ValueTable"))
        {
            Assert.Contains(changes, c => c.GetProperty("change").GetString() == "narrowed");
        }
        else
        {
            Assert.Contains(changes, c => c.GetProperty("note").GetString()!.Contains("TableMax.For"));
        }
    }

    [Fact]
    public void Impact_RenamingTheResultParameter_IsEquivalent()
    {
        // `r => r >= 0` and `price => price >= 0` are the same postcondition: the result is one variable whatever the
        // lambda parameter is called, so the change is `equivalent`, not `changed`.
        var (_, root) = Impact(ImpactV1.Replace("Spec.Ensures<int>(r => r >= 0, \"Prices", "Spec.Ensures<int>(price => price >= 0, \"Prices"));
        var change = Assert.Single(root.GetProperty("changes").EnumerateArray());
        Assert.Equal("equivalent", change.GetProperty("change").GetString());
    }

    // ---- R1: clause report -----------------------------------------------------------------------------------------

    [Fact]
    public void Clauses_TheReportDoesNotCountContractsThatAreNeverProved()
    {
        // Both clauses are named only by contracts that are never proved (outside [Verifiable], and [Unverifiable]),
        // so neither is covered; the contracts are listed under `unchecked`.
        var dir = Dir("clauses");
        File.WriteAllText(Path.Combine(dir, "verifiable.clauses.json"),
            """{ "clauses": [ { "id": "C1", "text": "Fees are never negative." }, { "id": "C2", "text": "Discounts never exceed the price." } ] }""");
        File.WriteAllText(Path.Combine(dir, "A.cs"), """
            using Verifiable.Contracts;

            public static class Legacy
            {
                public static int Fee(int x)
                {
                    Spec.Ensures<int>(r => r >= 0, "Fees are never negative.", clause: "C1");
                    return x;
                }
            }

            [Verifiable]
            public static class Domain
            {
                [Unverifiable]
                public static int Discount(int price, int pct)
                {
                    Spec.Ensures<int>(r => r <= price, "Discounts never exceed the price.", clause: "C2");
                    return price * pct;
                }
            }
            """);
        using var o = new StringWriter();
        var code = Program.Run(["clauses", dir], null, o, new StringWriter());
        var root = JsonDocument.Parse(o.ToString()).RootElement;
        Assert.Equal(1, code);
        Assert.Equal(["C1", "C2"], root.GetProperty("uncoveredClauses").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(2, root.GetProperty("unchecked").GetArrayLength());
    }
}
