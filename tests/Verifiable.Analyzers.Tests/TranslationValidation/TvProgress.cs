using System;
using System.Globalization;
using System.IO;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// With <c>VERIFIABLE_TV_PROGRESS</c> set to a file path, one line per program checked: the time, the test, and "start" with the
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
        lock (FileLock)
        {
            File.AppendAllText(path, line);
        }
    }
}
