using System;
using System.Globalization;
using System.IO;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// With <c>VERIFIABLE_TV_PROGRESS</c> set to a file path (relative to the repository root, or absolute), one line per program checked: the time, the test, and "start" with the
/// program before its check, then "done" with the seconds it took (or "DISAGREEMENT" with the report) after. The last "start" with no
/// "done" after it is the program a stalled or killed run was on. The nightly run keeps this file with its test results.
/// </summary>
internal static class TvProgress
{
    private static readonly System.Threading.Lock FileLock = new();

    public static void Write(string test, string what)
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_PROGRESS");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var line = $"{DateTime.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {test} {what.ReplaceLineEndings(" ")}{Environment.NewLine}";
        var fullPath = ResolvePath(path);
        lock (FileLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.AppendAllText(fullPath, line);
        }
    }

    /// <summary>
    /// A relative path is taken from the repository root, where the nightly workflow keeps TestResults/, not from the test
    /// process's folder (bin/Release/...), where the folder does not exist.
    /// </summary>
    internal static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln")))
        {
            dir = dir.Parent;
        }

        return Path.GetFullPath(path, dir?.FullName ?? Environment.CurrentDirectory);
    }
}
