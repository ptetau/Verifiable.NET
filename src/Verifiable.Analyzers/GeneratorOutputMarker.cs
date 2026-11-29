using System;
using System.Security.Cryptography;
using System.Text;

namespace Verifiable.Shared;

/// <summary>
/// The first line the Verifiable generators write into every file they add (#146, #111): a comment that holds the
/// SHA-256 of the rest of the file. The analyzers, the contract lock and the one-answer check leave a file out as
/// generator output only when it sits at a generator's path and starts with a marker that matches its own text, so a
/// hand-written file is analysed even at that path, and so is a copy of generated code that someone edited.
/// </summary>
internal static class GeneratorOutputMarker
{
    /// <summary>The start of the marker line; the hash in lower-case hex follows it.</summary>
    internal const string Prefix = "// Verifiable.Generators output. SHA-256 of the rest of this file: ";

    /// <summary>The generated source with its marker line in front.</summary>
    internal static string Stamp(string source) => Prefix + Hash(source) + "\n" + source;

    /// <summary>Whether <paramref name="text"/> starts with a marker line whose hash matches the rest of the text.</summary>
    internal static bool HasValidStamp(string text)
    {
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var newline = text.IndexOf('\n');
        if (newline < 0)
        {
            return false;
        }

        var stamped = text.Substring(Prefix.Length, newline - Prefix.Length).TrimEnd('\r');
        return string.Equals(stamped, Hash(text.Substring(newline + 1)), StringComparison.Ordinal);
    }

    private static string Hash(string body)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(body));
        var hex = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            hex.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return hex.ToString();
    }
}
