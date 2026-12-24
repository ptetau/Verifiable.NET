using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>#366: <c>check</c> holds a project to the inbound boundary when the project opts in, as its build does.</summary>
[Collection("CurrentDirectory")]
public sealed class CheckInboundBoundaryTests
{
    private const string Source = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Rates
        {
            public static int Price(int nights)
            {
                Spec.Requires(nights >= 1, "Stays are at least a night.");
                return nights;
            }
        }

        public static class Shell
        {
            public static int Run() => Rates.Price(0);
        }
        """;

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void CheckReadsTheProjectsOptIn(string value, bool refused)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var project = Path.Combine(dir, "App.csproj");
        File.WriteAllText(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <VerifiableEnforceInboundBoundary>{value}</VerifiableEnforceInboundBoundary>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(dir, "Rates.cs"), Source);

        using var o = new StringWriter();
        Program.Run(["check", "--project", project, "--format", "json"], null, o, new StringWriter());
        using var report = JsonDocument.Parse(o.ToString());
        var rules = report.RootElement.GetProperty("diagnostics").EnumerateArray()
            .Select(d => d.GetProperty("rule").GetString()!).ToArray();

        Assert.Equal(refused, rules.Contains("VER008", StringComparer.Ordinal));
    }
}
