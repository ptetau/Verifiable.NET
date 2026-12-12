using System;
using System.IO;

namespace Verifiable.Query;

/// <summary>What one run of the CLI knows besides its options: the command, the streams and the environment.</summary>
internal sealed record CliContext(
    string Command,
    bool AgentMode,
    bool IsRedirected,
    TextWriter Stdout,
    TextWriter Stderr,
    Func<string>? ReadStdin)
{
    /// <summary>The text for <c>--stdin</c>: the injected reader, or the process's standard input.</summary>
    public string ReadStdinText() => ReadStdin?.Invoke() ?? Console.In.ReadToEnd();
}
