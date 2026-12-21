using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// Issue #101: a precondition the contract export cannot write is not left out. It becomes a fail-closed marker
/// (a <c>Requires</c> of <c>false</c> carrying <c>NotExported</c>) and VER211; a postcondition is dropped with VER212.
/// </summary>
public class ContractMetadataExportTests
{
    private static (string Metadata, ImmutableArray<Diagnostic> Diagnostics) Run(string source, string? extraSource = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new[] { source, extraSource }.Where(s => s is not null).Select(s => CSharpSyntaxTree.ParseText(s!, parse)).ToList();
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "ExportTest",
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new ContractMetadataGenerator().AsSourceGenerator()],
            parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var metadata = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
        return (metadata, diagnostics);
    }

    [Fact]
    public void ACandidateMemberOfAVerifiableTypeIsNotExported()
    {
        // #334: [VerifiableCandidate] code is not proved, so its contracts are not exported as checked.
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int Proved(int x)
                {
                    Spec.Requires(x < 1000, "x is small.");
                    return x;
                }

                [VerifiableCandidate]
                public static int Migrating(int x)
                {
                    Spec.Requires(x < 1000, "x is small.");
                    return x;
                }
            }
            """);

        Assert.Contains("M:Lib.Api.Proved(System.Int32)", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("M:Lib.Api.Migrating(System.Int32)", metadata, StringComparison.Ordinal);
    }

    [Fact]
    public void PrivateHelperInRequires_WritesFailClosedMarker_AndVER211()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    Spec.Requires(x < 1000, "x is small.");
                    return 100 / x;
                }

                private static bool Ok(int x) => x > 0;
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Api.F(System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("ExprTree = \"{\\\"op\\\":\\\"const\\\",\\\"type\\\":\\\"bool\\\",\\\"value\\\":\\\"false\\\"}\"", metadata);
        Assert.Contains("NotExported = \"the precondition `Spec.Requires(Ok(x), \\\"x must be positive.\\\")` (\\\"x must be positive.\\\") cannot be exported: it uses `Api.Ok(int)`, which is private\"", metadata);
        // The precondition that can be exported still is.
        Assert.Contains("\"Requires\", \"x < 1000\", \"x is small.\"", metadata);

        var d = Assert.Single(diags, x => x.Id == "VER211");
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("Spec.Requires(Ok(x)", d.GetMessage());
        Assert.Contains("`Api.F(int)`", d.GetMessage());
        Assert.Contains("which is private", d.GetMessage());
        Assert.Contains("Fix: Make every helper the contract uses public", d.GetMessage());
    }

    /// <summary>#391: a member the compiler wrote is recorded as checked only when every member it calls is checked here or listed in the BCL manifest.</summary>
    [Theory]
    [InlineData("M:Lib.Holder.ToString")]
    [InlineData("M:Lib.Holder.Equals(System.Object)")]
    [InlineData("M:Lib.Holder.GetHashCode")]
    public void ARecordHoldingAnUnlistedDotNetType_GetsNoCheckedEntryForItsCompilerWrittenMembers(string id)
    {
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public readonly record struct Holder(System.IO.FileInfo F);
            """);

        Assert.DoesNotContain($"\"{id}\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("M:Lib.Holder.Equals(System.Object)")]
    [InlineData("M:Lib.Holder.Equals(Lib.Holder)")]
    [InlineData("M:Lib.Holder.GetHashCode")]
    public void ARecordHoldingOnlyListedTypes_StillGetsItsEqualityAndHashEntries(string id)
    {
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public readonly record struct Inner(int N);

            [Verifiable]
            public readonly record struct Holder(int A, string B, decimal C, System.DateOnly D, System.Guid E, Inner F);
            """);

        Assert.Contains($"\"{id}\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    /// <summary>#391 (owner's rule, #356): <c>ToString()</c> of a signed, floating or date type stays refused, so a record that prints one records no <c>ToString</c>; <c>ImmutableArray</c> has no listed <c>Equals</c> or <c>GetHashCode</c>.</summary>
    [Theory]
    [InlineData("M:Lib.Holder.ToString", "int A")]
    [InlineData("M:Lib.Holder.ToString", "decimal A")]
    [InlineData("M:Lib.Holder.ToString", "System.DateOnly A")]
    [InlineData("M:Lib.Holder.GetHashCode", "System.Collections.Immutable.ImmutableArray<int> A")]
    [InlineData("M:Lib.Holder.Equals(System.Object)", "System.Collections.Immutable.ImmutableArray<int> A")]
    public void ARecordWhoseFieldMemberIsRefused_GetsNoCheckedEntryForThatMember(string id, string field)
    {
        var (metadata, _) = Run($$"""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public readonly record struct Holder({{field}});
            """);

        Assert.DoesNotContain($"\"{id}\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    /// <summary>#391 control: a record of strings and bools keeps all three (<c>bool.ToString()</c> is modelled, a string's members are not asked about).</summary>
    [Theory]
    [InlineData("M:Lib.Holder.ToString")]
    [InlineData("M:Lib.Holder.Equals(System.Object)")]
    [InlineData("M:Lib.Holder.GetHashCode")]
    public void ARecordOfStringsAndBools_KeepsAllThree(string id)
    {
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public readonly record struct Holder(string A, bool B);
            """);

        Assert.Contains($"\"{id}\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    /// <summary>#391: a field of a user struct that writes no <c>Equals</c> or <c>GetHashCode</c> runs <c>ValueType</c>'s, whose <c>GetHashCode</c> the analyzers refuse as a direct call (it reads the fields by reflection and runs theirs); <c>ValueType.Equals(object)</c> is listed.</summary>
    [Fact]
    public void ARecordHoldingAUserStructWithNoEquality_GetsNoCheckedEntryForItsHashButKeepsEquals()
    {
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            public struct Plain { public int X; }

            [Verifiable]
            public readonly record struct Holder(Plain P);
            """);

        Assert.DoesNotContain("\"M:Lib.Holder.GetHashCode\", \"Checked\"", metadata, StringComparison.Ordinal);
        Assert.Contains("\"M:Lib.Holder.Equals(System.Object)\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    /// <summary>#391: a sealed class with no override runs <c>object</c>'s members, which the manifest does not list, as it refuses the direct call: no entry.</summary>
    [Theory]
    [InlineData("M:Lib.Holder.Equals(System.Object)")]
    [InlineData("M:Lib.Holder.GetHashCode")]
    [InlineData("M:Lib.Holder.ToString")]
    public void ARecordHoldingASealedClassWithNoOverride_GetsNoCheckedEntry(string id)
    {
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            public sealed class Plain { public int X; }

            [Verifiable]
            public readonly record struct Holder(Plain P);
            """);

        Assert.DoesNotContain($"\"{id}\", \"Checked\"", metadata, StringComparison.Ordinal);
    }

    [Fact]
    public void EverythingExportable_NoMarkerAndNoDiagnostic()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    Spec.Ensures<int>(r => Ok(r), "The result is positive.");
                    return x;
                }

                public static bool Ok(int x) => x > 0;
            }
            """);

        Assert.DoesNotContain("NotExported", metadata);
        Assert.Contains("\"Requires\", \"global::Lib.Api.Ok(x)\"", metadata);
        Assert.Contains("\"Ensures\", \"global::Lib.Api.Ok(__verifiable_result)\"", metadata);
        Assert.DoesNotContain(diags, x => x.Id is "VER211" or "VER212");
    }

    [Fact]
    public void InternalHelper_IsExportedOnlyWithInternalsVisibleTo()
    {
        const string source = """
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    return 100 / x;
                }

                internal static bool Ok(int x) => x > 0;
            }
            """;

        var (without, withoutDiags) = Run(source);
        Assert.Contains("this assembly has no [InternalsVisibleTo]", Assert.Single(withoutDiags, x => x.Id == "VER211").GetMessage());
        Assert.Contains("NotExported", without);

        var (with, withDiags) = Run(source, "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App\")]");
        Assert.DoesNotContain(withDiags, x => x.Id == "VER211");
        Assert.DoesNotContain("NotExported", with);
    }

    [Fact]
    public void PrivateHelperInEnsures_IsDroppedWithVER212_NoMarker()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => Ok(r), "The result is positive.");
                    return x > 0 ? x : 1;
                }

                private static bool Ok(int x) => x > 0;
            }
            """);

        Assert.DoesNotContain("NotExported", metadata);
        Assert.DoesNotContain("\"Ensures\"", metadata);
        Assert.DoesNotContain(diags, x => x.Id == "VER211");
        var d = Assert.Single(diags, x => x.Id == "VER212");
        Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        Assert.Contains("which is private", d.GetMessage());
    }

    [Fact]
    public void GenericAndConstructorPreconditions_AreExported()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public sealed record Box
            {
                public Box(int size)
                {
                    Spec.Requires(size > 0, "A box has a size.");
                    Size = size;
                }

                public int Size { get; }

                public static T Pick<T>(T value, int x)
                {
                    Spec.Requires(x > 0, "x is positive.");
                    return value;
                }

                private static int Hidden(int x)
                {
                    Spec.Requires(x > 0, "Not callable from outside, so not exported.");
                    return x;
                }
            }

            [Verifiable]
            public readonly record struct Qty<TUnit>(decimal Value)
            {
                public static Qty<TUnit> operator +(Qty<TUnit> a, Qty<TUnit> b)
                {
                    Spec.Requires(a.Value <= 100m && b.Value <= 100m, "Small.");
                    return new Qty<TUnit>(a.Value + b.Value);
                }

                public Qty<TUnit> Scale(decimal k)
                {
                    Spec.Requires(k >= 0m && k <= 10m, "A small factor.");
                    return new Qty<TUnit>(Value * k);
                }
            }
            """);

        // Constructor preconditions are exported since #104 (callers in other assemblies check them).
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Box.#ctor(System.Int32)\", \"Requires\", \"size > 0\", \"A box has a size.\"", metadata);
        // Generic methods, members of generic types and operators are exported since #203: the importer compiles each
        // contract as a stub generic over the same type parameters.
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Box.Pick``1(``0,System.Int32)\", \"Requires\", \"x > 0\", \"x is positive.\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Qty`1.op_Addition(Lib.Qty{`0},Lib.Qty{`0})\", \"Requires\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Qty`1.Scale(System.Decimal)\", \"Requires\"", metadata);
        Assert.DoesNotContain("Hidden", metadata);
        Assert.Equal(0, diags.Count(x => x.Id == "VER211"));
    }

    /// <summary>
    /// #271: the contract of a method with an <c>in</c> parameter is exported, as the method reads the value the caller
    /// passed and cannot write through it. One with a <c>ref</c> or <c>out</c> parameter is still marked.
    /// </summary>
    [Fact]
    public void InParameterContracts_AreExported_RefAndOutAreMarked()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Calc
            {
                public static int Inc(in int x)
                {
                    Spec.Requires(x < 1000, "Small.");
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return x < 0 ? 1 : x + 1;
                }

                public static int Bump(ref int x)
                {
                    Spec.Requires(x < 1000, "Small too.");
                    return x + 1;
                }
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Calc.Inc(System.Int32@)\", \"Requires\", \"x < 1000\", \"Small.\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Calc.Inc(System.Int32@)\", \"Ensures\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Calc.Bump(System.Int32@)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("the contracts of methods with ref or out parameters or a ref return are not exported", metadata);
        Assert.Equal(1, diags.Count(x => x.Id == "VER211"));
    }

    [Fact]
    public void GhostLemmaPostconditions_AreExported_OtherVoidPostconditionsAreNot()
    {
        var (metadata, diags) = Run("""
            using System.Diagnostics;
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Facts
            {
                [Ghost, Conditional("VERIFIABLE_SPEC")]
                public static void Positive(int n)
                {
                    Spec.Requires(n > 0, "n is positive.");
                    Spec.Ensures(n * 2 > n, "Doubling grows it.");
                }

                public static void Check(int n)
                {
                    Spec.Requires(n > 0, "n is positive.");
                    Spec.Ensures(n >= 1, "Not about a result.");
                }
            }
            """);

        // A [Ghost] lemma is called for its postconditions (#203); they mention no result.
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Facts.Positive(System.Int32)\", \"Ensures\", \"n * 2 > n\", \"Doubling grows it.\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Facts.Check(System.Int32)\", \"Requires\"", metadata);
        Assert.DoesNotContain("Not about a result.", metadata);
        Assert.Empty(diags.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void EachUnexportedPrecondition_GetsItsOwnMarker()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x, int y)
                {
                    Spec.Requires(Ok(x), "x is fine.");
                    Spec.Requires(Ok(y), "y is fine.");
                    return x + y > 0 ? 1 : 0;
                }

                private static bool Ok(int x) => x > 0 && x < 100;
            }
            """);

        Assert.Equal(2, metadata.Split(", NotExported = ").Length - 1);
        Assert.Contains("Ok(x)", metadata);
        Assert.Contains("Ok(y)", metadata);
        Assert.Equal(2, diags.Count(x => x.Id == "VER211"));
    }

    [Fact]
    public void TypeAliasIsValidWithPrivateHelper_MarksTheType_AndVER211()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [TypeAlias<int>("Quantities are positive.")]
            public readonly partial record struct Qty
            {
                public static bool IsValid(int value) => Check(value);
                private static bool Check(int v) => v > 0;
            }

            [TypeAlias<int>("Positives are positive.")]
            public readonly partial record struct Pos
            {
                public static bool IsValid(int value) => value > 0;
            }
            """);

        // The marker is keyed on the type, which older analyzers skip, so they read the metadata as before.
        Assert.Contains("VerifiableContractMetadata(\"T:Lib.Qty\", \"IsValid\", \"false\"", metadata, StringComparison.Ordinal);
        Assert.Contains("NotExported = \"the rule `Qty.IsValid(int)` (\\\"Quantities are positive.\\\") cannot be exported: it uses `Qty.Check(int)`, which is private\"", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("M:Lib.Qty.IsValid(System.Int32)\", \"IsValid\"", metadata, StringComparison.Ordinal);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Pos.IsValid(System.Int32)\", \"IsValid\", \"value > 0\"", metadata, StringComparison.Ordinal);

        var d = Assert.Single(diags, x => x.Id == "VER211");
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("TYPE RULE NOT EXPORTED", d.GetMessage());
        Assert.Contains("refused (VER006) where it constructs one", d.GetMessage());
    }

    [Fact]
    public void InvariantThatCannotBeExported_MarksTheType()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public readonly record struct Span(int Lo, int Hi)
            {
                [Invariant("Lo never exceeds Hi.")]
                public bool Ordered() => Le(Lo, Hi);
                private static bool Le(int a, int b) => a <= b;

                [Invariant("Lo is not negative.")]
                private bool NotNegative => Lo >= 0;

                [Invariant("Hi is small.")]
                public bool Small() => Hi < 1000;
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"T:Lib.Span\", \"Invariant\", \"false\"", metadata);
        Assert.Contains("the rule `Span.Ordered()` (\\\"Lo never exceeds Hi.\\\") cannot be exported: it uses `Span.Le(int, int)`, which is private", metadata);
        Assert.Contains("the rule `Span.NotNegative` (\\\"Lo is not negative.\\\") cannot be exported: it is private, so other assemblies cannot see it", metadata);
        // The rule that can be exported still is.
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Span.Small\", \"Invariant\", \"__verifiable_this.Hi < 1000\"", metadata);
        Assert.Equal(2, diags.Count(x => x.Id == "VER211"));
    }

    [Fact]
    public void RuleOfATypeOtherAssembliesCannotConstruct_IsReportedAsInfo()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public sealed record Ticket
            {
                internal Ticket(int number) { Number = number; }
                public int Number { get; }

                [Invariant("Ticket numbers are positive.")]
                public bool Valid() => Check(Number);
                private static bool Check(int n) => n > 0;
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"T:Lib.Ticket\", \"Invariant\", \"false\"", metadata);
        Assert.DoesNotContain(diags, x => x.Id == "VER211");
        var d = Assert.Single(diags, x => x.Id == "VER212");
        Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        Assert.Contains("Other assemblies cannot construct a `Ticket`", d.GetMessage());
    }

    [Fact]
    public void AccessorPreconditionsAndUnexportableValues_AreMarked()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public sealed record Meter(int Raw)
            {
                public int Half
                {
                    get
                    {
                        Spec.Requires(Raw > 1, "Half needs two.");
                        return Raw / 2;
                    }
                }

                public int Triple => Times3(Raw);
                private static int Times3(int v) => v * 3;

                public int Double => Raw * 2;
            }

            [Verifiable]
            public sealed record Gauge(int Start)
            {
                public int Level
                {
                    get => Start;
                    init => Spec.Requires(value > 0, "A level is positive.");
                }
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Meter.get_Half\", \"Requires\", \"false\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Gauge.set_Level(System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("the preconditions of property accessors are not exported", metadata);
        // A value that cannot be exported gets a Body entry that compiles nowhere, so no caller takes it for a stored field.
        Assert.Contains("VerifiableContractMetadata(\"P:Lib.Meter.Triple\", \"Body\", \"global::Verifiable.Contracts.NotExported\"", metadata);
        Assert.Contains("NotExported = \"the value of `Meter.Triple` cannot be exported: it uses `Meter.Times3(int)`, which is private\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"P:Lib.Meter.Half\", \"Body\", \"global::Verifiable.Contracts.NotExported\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"P:Lib.Meter.Double\", \"Body\", \"__verifiable_this.Raw * 2\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"P:Lib.Gauge.Level\", \"Body\", \"__verifiable_this.Start\"", metadata);
        Assert.Equal(4, diags.Count(x => x.Id == "VER211"));
        Assert.Contains(diags, x => x.Id == "VER211" && x.GetMessage().Contains("PROPERTY NOT EXPORTED"));
    }

    [Fact]
    public void ConstructorPreconditionReadingTheNewObject_IsMarked()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public sealed record Box
            {
                public Box(int size)
                {
                    Spec.Requires(size > Size, "Larger than the default.");
                    Size = size;
                }

                public int Size { get; }
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Box.#ctor(System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("it reads the object being constructed", Assert.Single(diags, x => x.Id == "VER211").GetMessage());
    }

    [Fact]
    public void UncheckedArithmeticContracts_RecordTheirMode()
    {
        // #149: a contract of [UncheckedArithmetic] code wraps around, so other assemblies must read it that way.
        var (metadata, _) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                [UncheckedArithmetic]
                public static int WrapAdd(int a, int b)
                {
                    Spec.Ensures<int>(r => r == a + b, "The wrapped sum.");
                    return a + b;
                }

                public static int Add(int a, int b)
                {
                    Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "Small.");
                    return a + b;
                }
            }
            """);

        // (The Checked entries say only that the member was checked, so they carry no mode.)
        static bool IsContract(string line) => !line.Contains("\"Checked\", \"true\"", StringComparison.Ordinal) && !line.Contains("\"CompilerWritten\", \"true\"", StringComparison.Ordinal);
        var wrap = metadata.Split('\n').Where(l => l.Contains("M:Lib.Api.WrapAdd", StringComparison.Ordinal) && IsContract(l)).ToList();
        Assert.NotEmpty(wrap);
        Assert.All(wrap, l => Assert.Contains("Arithmetic = \"Unchecked\"", l, StringComparison.Ordinal));
        var add = metadata.Split('\n').Where(l => l.Contains("M:Lib.Api.Add", StringComparison.Ordinal) && IsContract(l)).ToList();
        Assert.NotEmpty(add);
        Assert.All(add, l => Assert.DoesNotContain("Arithmetic", l));
    }

    [Fact]
    public void ConditionalMemberAccess_IsExported_WithoutCrashing()
    {
        // The name after `?.` is a member of the value tested for null. It used to be rewritten as a member of `this`
        // (a `MemberAccessExpressionSyntax` where only a name fits) when the body was exported, and the generator threw
        // (CS8785).
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(string? s)
                {
                    Spec.Ensures<int>(r => r >= -1, "At least -1.");
                    return s?.Length ?? -1;
                }

                public static bool G(string? s) => s?.Length > 0;
            }
            """);

        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal));
        Assert.Contains("(\"M:Lib.Api.F(System.String)\", \"Body\", \"s?.Length ?? -1\"", metadata);
        Assert.Contains("(\"M:Lib.Api.G(System.String)\", \"Body\", \"s?.Length > 0\"", metadata);
    }
}
