using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>VER007</c> on the paths and shapes it used to miss (issue #34): catch and finally blocks, a second
/// consumption after a partial one, tokens handed to methods that are not sinks, tokens put in tuples, arrays and
/// nullables, out parameters, captured tokens, and the correct programs it used to reject.
/// </summary>
public class LinearObligationPathTests
{
    private const string Preamble = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Verifiable.Contracts;

        namespace PathDomain;

        [MustConsume]
        public readonly record struct Token(int Id);

        public static class Flow
        {
            public static Token Make(int id) => new(id);
            public static (Token, int) MakePair() => (new Token(1), 2);
            public static void Work() { }
            public static bool Check() => true;

            [ConsumesObligation]
            public static void Sink(Token t) { _ = t.Id; }

            [ConsumesObligation]
            public static async Task SinkAsync(Token t) { await Task.Yield(); _ = t.Id; }

            public static void Make2(out Token made) { made = Make(1); }

        """;

    private const string Postamble = "\n    }\n";

    private static async Task<string[]> Run(string members)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Preamble + members + Postamble, new LinearObligationAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        return diags
            .Where(d => d.Id == "VER007")
            .Select(d => d.GetMessage().Split('\n')[0].TrimEnd('\r'))
            .ToArray();
    }

    public static TheoryData<string> CorrectPrograms => new()
    {
        // Reassigning a variable after its token was consumed (was reported as a dropped temporary).
        "static void P() { var t = Make(1); Sink(t); t = Make(2); Sink(t); }",
        // Tuples: a swap keeps both tokens live; a deconstruction hands one out.
        "static void P() { var a = Make(1); var b = Make(2); (a, b) = (b, a); Sink(a); Sink(b); }",
        "static int P() { var (a, b) = (Make(1), 1); Sink(a); return b; }",
        "static void P() { var (a, b) = MakePair(); Sink(a); Work(); _ = b; }",
        "static (Token, int) P() { var t = Make(1); return (t, 3); }",
        // A conditional in a later argument spills the token into a flow capture.
        "static void P(bool c) { var t = Make(1); Obligation.Discard(t, c ? \"x\" : \"y\"); }",
        // Both branches consume once each.
        "static void P(bool c) { var a = Make(1); var b = Make(2); if (c) { Sink(a); Sink(b); } else { Obligation.Discard(a, \"d\"); Obligation.Discard(b, \"d\"); } }",
        // try / catch / finally.
        "static int P(int x) { var t = Make(1); try { if (x > 1) return 1; x++; } finally { Sink(t); } return x; }",
        "static void P() { var t = Make(1); try { Work(); } finally { Sink(t); } }",
        "static void P() { var t = Make(1); try { Sink(t); } catch (Exception) { Work(); } }",
        "static void P() { try { var t = Make(1); Sink(t); } catch (Exception) { Work(); } }",
        "static void P() { var t = Make(1); try { Sink(t); } finally { Work(); } }",
        "static void P() { var t = Make(1); try { Work(); } catch (Exception) { Obligation.Discard(t, \"x\"); throw; } Sink(t); }",
        "static void P() { var t = Make(1); try { Work(); } catch (Exception) { Sink(t); return; } Sink(t); }",
        "static void P() { var t = Make(1); try { try { Work(); } finally { Sink(t); } } finally { Work(); } }",
        "static int P() { var a = Make(1); var b = Make(2); try { try { return 1; } finally { Sink(a); } } finally { Sink(b); } }",
        "static void P() { var t = Make(1); try { Work(); } catch (InvalidOperationException) { Work(); } finally { Sink(t); } }",
        "static void P(int n) { for (var i = 0; i < n; i++) { var t = Make(i); try { if (Check()) continue; if (Check()) break; Work(); } finally { Sink(t); } } }",
        "static void P(int n) { for (var i = 0; i < n; i++) { try { var t = Make(i); Sink(t); } catch (Exception) { Work(); } } }",
        "static async Task P() { var t = Make(1); try { await Task.Delay(1); } finally { Sink(t); } }",
        // Out parameters hand a token to the caller.
        "static void P() { Make2(out var t); Sink(t); }",
        "static void P(out Token made) { made = Make(1); }",
        // A local function that consumes a captured token, called once or on exclusive branches.
        "static void P() { var t = Make(1); Finish(); void Finish() => Sink(t); }",
        "static void P(bool c) { var t = Make(1); if (c) { Finish(); } else { Sink(t); } void Finish() => Sink(t); }",
        "static int P() { var t = Make(1); var id = Peek(); Sink(t); return id; int Peek() => t.Id; }",
        // Async sinks that are awaited, returned or waited for.
        "static async Task P() { var t = Make(1); await SinkAsync(t); }",
        "static Task P() { var t = Make(1); return SinkAsync(t); }",
        "static async Task P() { var t = Make(1); await SinkAsync(t).ConfigureAwait(false); }",
        "static async Task P() { var a = Make(1); var b = Make(2); await Task.WhenAll(SinkAsync(a), SinkAsync(b)); }",
        // Fresh tokens each pass of a loop.
        "static void P(int n) { for (var i = 0; i < n; i++) { var t = Make(i); Sink(t); } }",
        // A sink that hands its own parameter on exactly once, on each branch.
        "[ConsumesObligation] static void P(Token t, bool c) { if (c) { Sink(t); } else { Obligation.Discard(t, \"d\"); } }",
        // Reading a token is not consuming it.
        "static int P() { var t = Make(1); var id = t.Id; Sink(t); return id; }",
        // Unboxing makes a fresh token, which is then consumed once (#148).
        "static void P(object o) { Sink((Token)o); }",
        // A wrapper of a token can be returned, which hands the token inside to the caller, and awaited (#148).
        "static Result<Token, string> P() => Result<Token, string>.Ok(Make(1));",
        "static async Task<Token> W() { await Task.Yield(); return Make(1); } static async Task P() { var t = await W(); Sink(t); }",
        "static async Task<Token> W() { await Task.Yield(); return Make(1); } static async Task P() { Sink(await W().ConfigureAwait(false)); }",
        "static async Task<Token> W() { await Task.Yield(); return Make(1); } static Task<Token> P() => W();",
        // `default(Token)` makes a fresh token like `new Token()`; it must be consumed like any other (#148).
        "static void P() { Sink(default(Token)); var t = default(Token); Sink(t); }",
        "static void P(bool c) { Sink(c ? Make(1) : Make(2)); }",
        // A local function that consumes the token it captures and leaves a new one in its place (#148).
        "static void P() { var t = Make(1); Swap(); Sink(t); void Swap() { Sink(t); t = Make(2); } }",
        // A recursive local function that does not touch a token.
        "static int P(int n) { var t = Make(1); Sink(t); return Count(n); int Count(int k) => k <= 0 ? 0 : 1 + Count(k - 1); }",
        // Task.WaitAll blocks until the commits are done; a returned Task.WhenAll is the caller's to await (#148).
        "static void P() { var t = Make(1); Task.WaitAll(SinkAsync(t)); }",
        "static Task P() { var t = Make(1); return Task.WhenAll(SinkAsync(t)); }",
        // A delegate makes or takes tokens; it does not hold one.
        "static Func<Token> P() => () => Make(1);",
        // An `in` parameter borrows the token: the callee reads it, the caller still owns and consumes it (#148).
        "static int Peek(in Token t) => t.Id; static int P() { var t = Make(1); var id = Peek(in t); Sink(t); return id; }",
        "static int Peek(in Token t) => Peek2(in t); static int Peek2(in Token t) => t.Id;",
        "static int Peek(ref readonly Token t) => t.Id; static void P() { var t = Make(1); _ = Peek(in t); Sink(t); }",
        // A sink that takes its token by `in` still consumes it.
        "[ConsumesObligation] static void SinkIn(in Token t) { _ = t.Id; } static void P() { var t = Make(1); SinkIn(in t); }",
    };

    [Theory]
    [MemberData(nameof(CorrectPrograms))]
    public async Task CorrectProgram_IsNotReported(string member)
    {
        Assert.Empty(await Run(member));
    }

    public static TheoryData<string, string> WrongPrograms => new()
    {
        // A second consumption after a partial one, in a loop, and through a conditional argument.
        { "static void P(bool c) { var t = Make(1); if (c) { Sink(t); } Sink(t); }", "may be consumed more than once" },
        { "static void P(int n) { var t = Make(1); var i = 0; do { Sink(t); i++; } while (i < n); }", "may be consumed more than once" },
        { "static void P(bool c) { var a = Make(1); var b = Make(2); Sink(c ? a : b); Sink(a); Sink(b); }", "may be consumed more than once" },
        { "static void P(bool c) { var a = Make(1); var b = Make(2); Sink(c ? a : b); }", "may not be consumed on all execution paths" },
        // A sink's own parameter passed on twice.
        { "[ConsumesObligation] static void P(Token t) { Sink(t); Sink(t); }", "may be consumed more than once" },
        { "[ConsumesObligation] static void P(Token t, bool c) { if (c) Sink(t); Sink(t); }", "may be consumed more than once" },
        // Catch and finally blocks are visited.
        { "static int P(string s) { var t = Make(1); Sink(t); try { return int.Parse(s); } catch (FormatException) { Sink(t); return 0; } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); try { Sink(t); } finally { Sink(t); } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); try { Sink(t); Work(); } catch (Exception) { Sink(t); } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); try { Work(); } finally { Sink(t); Sink(t); } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); try { Work(); } catch (Exception) { Sink(t); } finally { Sink(t); } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); try { Work(); Sink(t); } catch (Exception) { Work(); } }", "may not be consumed on all execution paths" },
        { "static void P() { try { Work(); } catch (Exception) { var q = Make(1); Work(); } }", "was never consumed before returning" },
        { "static void P() { try { Work(); } finally { var q = Make(1); } }", "was never consumed before returning" },
        { "static int P(int x) { var t = Make(1); try { if (x > 1) return 1; Sink(t); } finally { Work(); } return x; }", "was never consumed before returning" },
        { "static void P(int n) { for (var i = 0; i < n; i++) { var t = Make(i); try { if (Check()) break; Sink(t); } finally { Work(); } } }", "was never consumed before returning" },
        { "static void P() { var t = Make(1); try { Sink(t); } catch (Exception) { Obligation.Discard(t, \"x\"); } }", "was consumed more than once" },
        // Passing a token to a method that is not a sink.
        { "static void Finish(Token t) { Sink(t); } static void P() { var t = Make(1); Finish(t); Sink(t); }", "which is not a `[ConsumesObligation]` method" },
        { "static T Same<T>(T v) => v; static void P() { var p = Make(1); var q = Same(p); Sink(q); Sink(p); }", "which is not a `[ConsumesObligation]` method" },
        { "static void P() { var l = new List<Token>(); var t = Make(1); l.Add(t); Sink(t); }", "which is not a `[ConsumesObligation]` method" },
        { "static void Keep(Token t) { } static void P() { Keep(Make(1)); }", "which is not a `[ConsumesObligation]` method" },
        // Tokens in places the analyzer cannot follow.
        { "static void P() { var t = Make(1); var batch = new[] { t }; Sink(t); Sink(batch[0]); }", "was put in an array" },
        { "static void P() { var arr = new Token[1]; arr[0] = Make(1); }", "was stored in a field, property or array element" },
        { "static int P() { var pair = (Make(1), 1); return pair.Item2; }", "was stored in a variable of type" },
        { "static void P() { var pair = MakePair(); Work(); }", "was stored in a variable of type" },
        { "static void P() { var t = Make(1); Take((t, 1)); } static void Take((Token, int) x) { }", "was put in a tuple" },
        { "static bool P() { Token? held = Make(1); return held.HasValue; }", "was stored in a variable of type `PathDomain.Token?`" },
        { "static void P() { var t = Make(1); Token? held = t; Sink(t); }", "was stored in a variable of type" },
        { "static int P() { var id = Make(1).Id; return id; }", "was produced as a temporary and dropped" },
        { "static int P() { return Make(1).Id; }", "was produced as a temporary and dropped" },
        // A borrowed (`in`) token must not be consumed, moved or returned by the borrower (#148).
        { "static void Use(in Token t) { Sink(t); } static void P() { var t = Make(1); Use(in t); Sink(t); }", "is borrowed through an `in` parameter" },
        { "static Token Copy(in Token t) => t;", "is borrowed through an `in` parameter" },
        { "static void Use(in Token t) { var q = t; Sink(q); }", "is borrowed through an `in` parameter" },
        { "static int Peek(in Token t) => t.Id; static int P() => Peek(Make(1));", "which only borrows it" },
        { "static int Peek(in Token t) => t.Id; static int P() { var t = Make(1); Sink(t); return Peek(in t); }", "was used after being consumed" },
        // Lambdas, recursive and refilling local functions, try/catch, Task.WhenAll/WhenAny (#148).
        { "static void P() { var t = Make(1); Func<Token> f = () => t; Sink(f()); Sink(t); }", "is captured by a lambda" },
        { "static void P() { var t = Make(1); Action a = () => Sink(t); a(); a(); }", "is captured by a lambda" },
        { "static int P() { var t = Make(1); Func<int> f = () => t.Id; Sink(t); return f(); }", "is captured by a lambda" },
        { "static void P() { var t = Make(1); Finish(1); void Finish(int n) { Sink(t); if (n > 0) Finish(n - 1); } }", "a recursive local function" },
        { "static void P() { var t = Make(1); A(1); void A(int n) { Sink(t); B(n); } void B(int n) { if (n > 0) A(n - 1); } }", "a recursive local function" },
        { "static void P() { var t = Make(1); A(1); void A(int n) { B(n); } void B(int n) { Sink(t); if (n > 0) A(n - 1); } }", "a recursive local function" },
        { "static void P() { var t = Make(1); Sink(t); Swap(); void Swap() { Sink(t); t = Make(2); } }", "was consumed more than once" },
        { "static void P() { var t = Make(1); Swap(); void Swap() { Sink(t); t = Make(2); } }", "was never consumed before returning" },
        { "static void P() { try { var t = Make(1); Work(); Sink(t); } catch (Exception) { Work(); } }", "may not be consumed on all execution paths" },
        { "static void P() { var t = Make(1); _ = Task.WhenAll(SinkAsync(t)); }", "the returned task is not awaited or returned" },
        { "static async Task P() { var a = Make(1); var b = Make(2); await Task.WhenAny(SinkAsync(a), SinkAsync(b)); }", "the returned task is not awaited or returned" },
        // Temporaries that are made only to be read (#148).
        { "static int P(bool c) => (c ? Make(1) : Make(2)).Id;", "was produced as a temporary and dropped" },
        { "static int P(bool c) { var t = Make(1); var id = (c ? t : Make(2)).Id; Sink(t); return id; }", "was produced as a temporary and dropped" },
        { "static Token Fresh => Make(1); static int P() => Fresh.Id;", "was read from the member `Fresh`" },
        { "static async Task<Token> W() { await Task.Yield(); return Make(1); } static async Task<int> P() => (await W()).Id;", "was produced as a temporary and dropped" },
        { "static int P() => default(Token).Id;", "was produced as a temporary and dropped" },
        // Wrappers of tokens: generic types, arrays, nested tuples, tasks (#148).
        { "static Result<Token, string> W() => Result<Token, string>.Ok(Make(1)); static void P() { _ = W(); }", "was explicitly discarded" },
        { "static Result<Token, string> W() => Result<Token, string>.Ok(Make(1)); static void P() { W(); }", "was produced and immediately dropped" },
        { "static Result<Token, string> W() => Result<Token, string>.Ok(Make(1)); static void P() { var r = W(); Sink(r.Value); }", "was stored in a variable of type" },
        { "static Result<Token, string> W() => Result<Token, string>.Ok(Make(1)); static void P() { Sink(W().Value); }", "was read from the member `Value`" },
        { "static Result<Token, string> W() => Result<Token, string>.Ok(Make(1)); static bool P() => W().IsSuccess;", "that is used where the analyzer cannot follow the token inside it" },
        { "static ((Token, int), int) W() => ((Make(1), 1), 2); static void P() { _ = W(); }", "was explicitly discarded" },
        { "static async Task<Token> W() { await Task.Yield(); return Make(1); } static void P() { _ = W(); }", "was explicitly discarded" },
        { "static async Task<Token> W() { await Task.Yield(); return Make(1); } static void P() { var t = W(); }", "was stored in a variable of type" },
        { "static async Task<Token> W() { await Task.Yield(); return Make(1); } static async Task P() { await Task.WhenAll(W(), W()); }", "to `WhenAll`, which is not a `[ConsumesObligation]` method" },
        { "static void P() { var batch = new Token[1]; Sink(batch[0]); }", "was stored in a variable of type" },
        { "static void P() { var batch = new List<Token>(); Sink(System.Linq.Enumerable.First(batch)); }", "was stored in a variable of type" },
        { "static void P(Token[] batch) { Sink(batch[0]); }", "is held in a parameter of type `PathDomain.Token[]`" },
        { "static void P(IEnumerable<Token> batch) { }", "is held in a parameter of type" },
        { "static void P(Token? held) { }", "is held in a parameter of type" },
        { "static void P(out (Token, int) pair) { pair = (Make(1), 1); }", "is held in a parameter of type" },
        { "static int Ignore<T>(T v) => 0; static int P() => Ignore(Make(1));", "which is not a `[ConsumesObligation]` method" },
        { "static void P() { var all = new[] { MakeResult() }; } static Result<Token, string> MakeResult() => Result<Token, string>.Ok(Make(1));", "that is used where the analyzer cannot follow the token inside it" },
        // Boxing hides a copy of the token (#148).
        { "static bool P() { object o = Make(1); return o is null; }", "was converted to `object`" },
        { "static void P() { var t = Make(1); object o = t; Sink((Token)o); Sink(t); }", "was converted to `object`" },
        { "static void Keep(ValueType x) { } static void P() { var t = Make(1); Keep(t); Sink(t); }", "was converted to `System.ValueType`" },
        { "static void Keep(IEquatable<Token> x) { } static void P() { var t = Make(1); Keep(t); Sink(t); }", "which is not a `[ConsumesObligation]` method" },
        { "static void Keep<T>(T x) { } static void P() { var t = Make(1); Keep<object>(t); Sink(t); }", "was converted to `object`" },
        { "static object P() => Make(1);", "was converted to `object`" },
        { "static object[] P() { var t = Make(1); return new object[] { t }; }", "was converted to `object`" },
        { "static int P(object o) => ((Token)o).Id;", "was produced as a temporary and dropped" },
        // Async sinks whose task is dropped.
        { "static void P() { var t = Make(1); _ = SinkAsync(t); }", "the returned task is not awaited or returned" },
        { "static void P() { var t = Make(1); SinkAsync(t); }", "the returned task is not awaited or returned" },
        // Out parameters.
        { "static void P() { Make2(out var t); }", "was never consumed before returning" },
        { "static void P(out Token made) { made = Make(1); made = Make(2); }", "was overwritten before its previous obligation was consumed" },
        { "static void P() { Make2(out _); }", "was explicitly discarded" },
        // Captured tokens and local functions.
        { "static void P() { var t = Make(1); Finish(); Finish(); void Finish() => Sink(t); }", "was consumed more than once" },
        { "static void P() { var t = Make(1); Sink(t); Finish(); void Finish() => Sink(t); }", "was consumed more than once" },
        { "static void P(bool c) { var t = Make(1); Finish(c); void Finish(bool x) { if (x) Sink(t); } }", "may not be consumed on all execution paths" },
        { "static void P() { var t = Make(1); Finish(); } static void Finish() { }", "was never consumed before returning" },
        // Tuple swap does not hide a leak.
        { "static void P() { var a = Make(1); var b = Make(2); (a, b) = (b, a); Sink(a); }", "was never consumed before returning" },
        // Moving a token into a second variable leaves the first one consumed.
        { "static void P() { var p = Make(1); var q = p; Sink(p); Sink(q); }", "was consumed more than once" },
        { "static void P() { var p = Make(1); Sink(p); var q = p; Sink(q); }", "was already consumed before assignment" },
    };

    [Theory]
    [MemberData(nameof(WrongPrograms))]
    public async Task WrongProgram_IsReportedForTheRightReason(string member, string fragment)
    {
        var reported = await Run(member);
        Assert.True(reported.Any(line => line.Contains(fragment, StringComparison.Ordinal)), "Reported: " + string.Join(" | ", reported));
    }

    [Fact]
    public async Task NonSinkPass_IsReportedOnce_NotAlsoAsALeak()
    {
        var reported = await Run("static void Finish(Token t) { Sink(t); } static void P() { var t = Make(1); Finish(t); }");
        Assert.Single(reported);
        Assert.Contains("which is not a `[ConsumesObligation]` method", reported[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CatchThatCarriesOn_ReportsATokenOfTheTryThatIsStillLive()
    {
        // The token is made inside the try and is still live when Work throws. The catch cannot name it, but the
        // token is not gone: the catch carries on normally, so it is a leak (#148; this used to be accepted).
        var reported = await Run("static void P() { try { var t = Make(1); Work(); Sink(t); } catch (Exception) { Work(); } }");
        var line = Assert.Single(reported);
        Assert.Contains("may not be consumed on all execution paths", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CatchThatRethrows_DoesNotReportATokenOfTheTry()
    {
        // An exception that leaves the method is not a path the analyzer checks for leaks, with or without a catch.
        Assert.Empty(await Run("static void P() { try { var t = Make(1); Work(); Sink(t); } catch (Exception) { throw; } }"));
    }

    private const string MemberPreamble = """
        using System;
        using Verifiable.Contracts;

        namespace MemberDomain;

        [MustConsume]
        public readonly record struct Tok(int Id);

        [MustConsume]
        public readonly record struct Scoped(int Id) : IDisposable
        {
            [ConsumesObligation]
            public void Dispose() { _ = Id; }
        }

        [MustConsume]
        public readonly record struct Plain(int Id) : IDisposable
        {
            public void Dispose() { }
        }

        public static class Sinks
        {
            [ConsumesObligation]
            public static void Sink(Tok t) { _ = t.Id; }
        }

        """;

    private static async Task<string[]> RunMembers(string body)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(MemberPreamble + body, new LinearObligationAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(!diags.Any(d => d.Id.StartsWith("CS") && d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error), string.Join("|", diags.Where(d => d.Id.StartsWith("CS")).Select(d => d.ToString())));
        return diags.Where(d => d.Id == "VER007").Select(d => d.GetMessage().Split('\n')[0].TrimEnd('\r')).ToArray();
    }

    [Theory]
    [InlineData("public sealed class H { public Tok T { get; set; } public static void P(H h) { Sinks.Sink(h.T); } }", "cannot tell")]
    [InlineData("public sealed class H { public Tok T; public static void P(H h) { var t = h.T; Sinks.Sink(t); } }", "cannot tell")]
    [InlineData("public static class H { public static Tok T; public static void P() { Sinks.Sink(T); } }", "cannot tell")]
    [InlineData("public static class H { public static readonly Tok T = new(1); }", "initializer")]
    [InlineData("public sealed class H { public Tok T { get; } = new(1); }", "initializer")]
    [InlineData("public sealed class H { public Tok T = new(1); }", "initializer")]
    [InlineData("public static class H { public static readonly object S = new Tok(1); }", "initializer")]
    [InlineData("public static class H { public static readonly int Id = new Tok(1).Id; }", "initializer")]
    public async Task TokenInMember_IsRejected(string members, string fragment)
    {
        var reported = await RunMembers(members);
        Assert.Contains(reported, line => line.Contains(fragment, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public sealed class H { public Tok T; public static int P(H h) => h.T.Id; }")]
    [InlineData("public static class H { public static void P() { using var s = new Scoped(1); _ = s.Id; } }")]
    [InlineData("public static class H { public static void P() { var s = new Scoped(1); using (s) { _ = s.Id; } } }")]
    [InlineData("public static class H { public static void P() { using (new Scoped(1)) { } } }")]
    [InlineData("public static class H { public static void P() { new Scoped(1).Dispose(); } }")]
    public async Task MemberShapes_ThatAreFine_AreNotReported(string members)
    {
        var r = await RunMembers(members);
        Assert.True(r.Length == 0, string.Join("|", r));
    }

    [Theory]
    [InlineData("public static class H { [ConsumesObligation] public static void Done(Scoped s) => s.Dispose(); public static void P() { var s = new Scoped(1); using (s) { Done(s); } } }")]
    [InlineData("public static class H { public static void P() { using var s = new Plain(1); } }")]
    [InlineData("public static class H { public static void P() { using (new Plain(1)) { } } }")]
    [InlineData("public static class H { public static void P(bool b) { using var s = new Scoped(1); if (b) { return; } s.Dispose(); } }")]
    public async Task UsingOnAToken_IsAnImplicitDisposeCall(string members)
    {
        Assert.NotEmpty(await RunMembers(members));
    }

}
