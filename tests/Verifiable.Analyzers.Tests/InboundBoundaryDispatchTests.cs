using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Which proved overrides a virtual call may run is decided by types (#364): the receiver's static type and the type that
/// declares the override. An override no value of the receiver's type can reach is not reported; every other one is.
/// </summary>
public class InboundBoundaryDispatchTests
{
    private const string Domain = """
        using System;
        using Verifiable.Contracts;

        namespace App;

        public interface INamed { }
        public interface ITagged { }
        public class Plain { }
        public sealed class Sealed { }
        public class Base { public virtual string Show() => "base"; }

        // Sealed, with every override asking something of its receiver.
        [Verifiable]
        public sealed record Token(int Size) : INamed
        {
            public override string ToString()
            {
                Spec.Requires(Size > 0, "a size");
                return "token";
            }

            public bool Equals(Token? other)
            {
                Spec.Requires(Size > 0, "a size");
                return other is not null;
            }

            public override int GetHashCode()
            {
                Spec.Requires(Size > 0, "a size");
                return Size;
            }
        }

        // A class that may be derived from, over a base class.
        [Verifiable]
        public class Middle : Base
        {
            public int Size { get; init; }

            public override string Show()
            {
                Spec.Requires(Size > 0, "a size");
                return "middle";
            }

            public override bool Equals(object? obj)
            {
                Spec.Requires(Size > 0, "a size");
                return obj is Middle;
            }

            public override int GetHashCode() => 1;
        }

        public class Leaf : Middle { }

        """;

    private static async Task<List<Diagnostic>> ReportsAsync(string body)
    {
        var source = Domain + $$"""
            public static class Shell
            {
                public static object? Go<T>(object o, INamed named, ITagged tagged, Token token, Plain plain, Sealed closed,
                    Exception error, Uri uri, int number, string text, Base root, Middle middle, Leaf leaf, T any, DayOfWeek day)
                    where T : class
                {
                    {{body}}
                    return null;
                }
            }
            """;
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer()).ConfigureAwait(false);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        return diagnostics.Where(d => d.Id is "VER008").ToList();
    }

    private static string Show(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(d => d.GetMessage(CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("_ = plain.ToString();")]
    [InlineData("_ = plain.Equals(o);")]
    [InlineData("_ = plain.GetHashCode();")]
    [InlineData("_ = closed.ToString();")]
    [InlineData("_ = closed.Equals(o);")]
    [InlineData("_ = error.ToString();")]
    [InlineData("_ = uri.GetHashCode();")]
    [InlineData("_ = number.ToString();")]
    [InlineData("_ = text.Equals(o);")]
    [InlineData("_ = day.ToString();")]
    [InlineData("_ = tagged.ToString();")]
    [InlineData("_ = tagged.GetHashCode();")]
    [InlineData("_ = error?.ToString();")]
    [InlineData("Func<string> f = plain.ToString; _ = f;")]
    public async Task AnOverrideTheReceiverCannotBe_IsNotReported(string body)
    {
        var reports = await ReportsAsync(body);
        Assert.True(reports.Count == 0, Show(reports));
    }

    [Theory]
    [InlineData("_ = token.ToString();", "Token.ToString")]
    [InlineData("_ = o.ToString();", "Token.ToString")]
    [InlineData("_ = o.Equals(plain);", "Middle.Equals")]
    [InlineData("_ = tagged.Equals(o);", "Middle.Equals")]
    [InlineData("_ = root.Equals(o);", "Middle.Equals")]
    [InlineData("_ = o.GetHashCode();", "Token.GetHashCode")]
    [InlineData("_ = ((object)token).ToString();", "Token.ToString")]
    [InlineData("_ = named.ToString();", "Token.ToString")]
    [InlineData("_ = any.ToString();", "Token.ToString")]
    [InlineData("_ = root.Show();", "Middle.Show")]
    [InlineData("_ = middle.Show();", "Middle.Show")]
    [InlineData("_ = leaf.Show();", "Middle.Show")]
    [InlineData("_ = o?.ToString();", "Token.ToString")]
    [InlineData("Func<string> f = o.ToString; _ = f;", "Token.ToString")]
    [InlineData("Func<string> f = root.Show; _ = f;", "Middle.Show")]
    public async Task AnOverrideTheReceiverMayBe_IsReported(string body, string expected)
    {
        var reports = await ReportsAsync(body);
        Assert.True(reports.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains(expected, StringComparison.Ordinal)), Show(reports));
    }

    /// <summary>A type that answers for interfaces at run time may be behind any interface, listed or not.</summary>
    [Fact]
    public async Task ATypeThatCastsItselfAtRunTime_MayBeBehindAnyInterface()
    {
        const string source = """
            using System;
            using System.Runtime.InteropServices;
            using Verifiable.Contracts;

            public interface ITagged { }

            [Verifiable]
            public sealed class Shifting : IDynamicInterfaceCastable
            {
                public int Size { get; init; }

                [PureAxiom]
                public bool IsInterfaceImplemented(RuntimeTypeHandle interfaceType, bool throwIfNotImplemented) => false;

                [PureAxiom]
                public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle interfaceType) => default;

                public override string ToString()
                {
                    Spec.Requires(Size > 0, "a size");
                    return "shifting";
                }
            }

            public static class Shell
            {
                public static string? Go(ITagged tagged) => tagged.ToString();
            }
            """;
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());

        Assert.Contains("Shifting.ToString", Show(diagnostics.Where(d => d.Id is "VER008")), StringComparison.Ordinal);
    }
}
