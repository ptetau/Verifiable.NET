using System;
using System.Collections.Generic;

namespace Verifiable.Query;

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

    /// <summary>The value after the current option, or <see langword="null"/> when it was the last argument.</summary>
    public string? NextValue() => _index + 1 < _args.Length ? _args[++_index] : null;

    /// <summary>Every argument after the current one.</summary>
    public IEnumerable<string> Rest()
    {
        for (var j = _index + 1; j < _args.Length; j++) yield return _args[j];
    }
}
