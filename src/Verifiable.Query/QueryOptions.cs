using System;
using System.Collections.Generic;
using System.IO;

namespace Verifiable.Query;

/// <summary>
/// Every option a <c>verifiable-query</c> command line can set, as parsed by <c>Program.TryParseOptions</c>.
/// The properties are settable because an option error is reported in the format, colour and verbosity parsed
/// <em>so far</em>, so the record fills in as the arguments are read.
/// </summary>
internal sealed record QueryOptions
{
    public string? Project { get; set; }
    public List<string> Files { get; } = new();
    public bool UseStdin { get; set; }
    public string? SarifPath { get; set; }
    public string? Target { get; set; }
    public bool All { get; set; }
    public string? TypeName { get; set; }
    public string? AssertExpr { get; set; }
    public string? AssumeExpr { get; set; }
    public string? Because { get; set; }
    public string Format { get; set; } = "elm";
    public ElmColorMode ColorMode { get; set; } = ElmColorMode.Auto;
    public bool IncludeWarnings { get; set; } = true;
    public QueryTimeoutMs TimeoutMs { get; set; } = Program.NormalizeTimeoutMs(5000);
    public bool TimeoutGiven { get; set; }
    public string? Z3Path { get; set; }
    public bool Verbose { get; set; }
    public List<string> ExtraBuildArgs { get; } = new();
    public string? PositionalTarget { get; set; }
    public string? ClauseFilter { get; set; }
    public int? MaxTokens { get; set; }
    public string? RuleFilter { get; set; }
    public string? OldExport { get; set; }
    public string? NewExport { get; set; }
    public string? ManifestPath { get; set; }
    public string? RowsPath { get; set; }
    public string? SqlQuery { get; set; }
    public string? Connection { get; set; }
    public bool ApplyFixes { get; set; }
    public string? OutPath { get; set; }
    public int? Rlimit { get; set; }
    public bool Stats { get; set; }
    public bool Profile { get; set; }
    public int Limit { get; set; } = AgentOutput.DefaultLimit;
    public int Offset { get; set; }
    public string? SymbolPattern { get; set; }
    public bool LockCheck { get; set; }
    public List<string> LockSymbols { get; } = new();

    /// <summary>True when <c>--format json</c> (any casing) was asked for.</summary>
    public bool IsJson => Format.Equals("json", StringComparison.OrdinalIgnoreCase);

    /// <summary>The <c>--project</c> value, or the positional path the commands that take one accept.</summary>
    public string? ProjectOrPositional => Project ?? PositionalTarget;
}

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

/// <summary>Walks the arguments after the command name, so an option can take the value that follows it.</summary>
internal sealed class ArgCursor
{
    private readonly string[] _args;
    private int _index;

    public ArgCursor(string[] args) => _args = args;

    /// <summary>The option the cursor is on.</summary>
    public string Flag => _args[_index];

    /// <summary>Moves to the next argument, starting from the one after the command name.</summary>
    public bool MoveNext()
    {
        _index++;
        return _index < _args.Length;
    }

    /// <summary>The value after the current option, or <c>null</c> when it was the last argument.</summary>
    public string? NextValue() => _index + 1 < _args.Length ? _args[++_index] : null;

    /// <summary>Every argument after the current one.</summary>
    public IEnumerable<string> Rest()
    {
        for (var j = _index + 1; j < _args.Length; j++) yield return _args[j];
    }
}
