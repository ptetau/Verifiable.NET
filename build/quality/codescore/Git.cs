using System.Diagnostics;
using System.Text;

namespace Codescore;

/// <summary>A range of changed lines in the new file. A deletion is one line: the lines went from after it.</summary>
internal readonly record struct ChangedRange(int First, int Last, bool Deletion);

/// <summary>A changed file. OldPath is null for a new file. Ranges is null when every line counts (a new file).</summary>
internal sealed record ChangedFile(string Path, string? OldPath, List<ChangedRange>? Ranges);

internal static class Git
{
    public static byte[] Run(IEnumerable<string> arguments, string? input = null)
    {
        var info = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("core.quotePath=false");
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info) ?? throw new InputException("git did not start");
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        var errors = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InputException($"git {string.Join(' ', arguments.Take(3))} failed: {errors.Result.Trim()}");
        }
        return output.ToArray();
    }

    public static string Text(params string[] arguments) => Encoding.UTF8.GetString(Run(arguments));

    /// <summary>The changed C# files since the base commit, in the working tree, and the deleted ones.</summary>
    public static (List<ChangedFile> Changed, List<string> Deleted) Changes(string baseCommit, IReadOnlyList<string> paths)
    {
        var changed = new Dictionary<string, ChangedFile>(StringComparer.Ordinal);
        var deleted = new List<string>();
        foreach (var (status, oldPath, newPath) in NameStatus(baseCommit, paths).Where(n => n.NewPath.EndsWith(".cs", StringComparison.Ordinal)))
        {
            if (status == 'D')
            {
                deleted.Add(oldPath);
                continue;
            }
            var isNew = status is 'A' or 'C';
            changed[newPath] = new ChangedFile(newPath, isNew ? null : oldPath, isNew ? null : []);
        }
        ReadHunks(baseCommit, paths, changed);
        foreach (var path in Text(["ls-files", "--others", "--exclude-standard", "-z", "--", .. paths]).Split('\0'))
        {
            if (path.EndsWith(".cs", StringComparison.Ordinal))
            {
                changed[path] = new ChangedFile(path, null, null);
            }
        }
        return ([.. changed.Values.OrderBy(c => c.Path, StringComparer.Ordinal)], deleted);
    }

    /// <summary>The content of each path at the base commit, from one <c>git cat-file</c> process. A path that the commit does not have is absent.</summary>
    public static Dictionary<string, string> Blobs(string baseCommit, IReadOnlyList<string> paths)
    {
        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count == 0)
        {
            return blobs;
        }
        var data = Run(["cat-file", "--batch"], string.Concat(paths.Select(p => $"{baseCommit}:{p}\n")));
        var position = 0;
        foreach (var path in paths)
        {
            var end = Array.IndexOf(data, (byte)'\n', position);
            var header = Encoding.ASCII.GetString(data, position, end - position).Split(' ');
            position = end + 1;
            if (header[^1] == "missing")
            {
                continue;
            }
            var size = int.Parse(header[2], System.Globalization.CultureInfo.InvariantCulture);
            blobs[path] = ReadText(data.AsSpan(position, size));
            position += size + 1;
        }
        return blobs;
    }

    /// <summary>Decode file bytes as the compiler does: UTF-8, without a byte order mark.</summary>
    public static string ReadText(ReadOnlySpan<byte> bytes) =>
        Encoding.UTF8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[3..] : bytes);

    /// <summary>Each changed path with its status letter. A rename or a copy has two paths.</summary>
    private static IEnumerable<(char Status, string OldPath, string NewPath)> NameStatus(string baseCommit, IReadOnlyList<string> paths)
    {
        var names = Text(["diff", "--name-status", "-z", "-M", baseCommit, "--", .. paths]).Split('\0');
        for (var i = 0; i < names.Length - 1;)
        {
            var status = names[i][0];
            var renamed = status is 'R' or 'C';
            yield return (status, names[i + 1], renamed ? names[i + 2] : names[i + 1]);
            i += renamed ? 3 : 2;
        }
    }

    private static void ReadHunks(string baseCommit, IReadOnlyList<string> paths, Dictionary<string, ChangedFile> changed)
    {
        ChangedFile? current = null;
        foreach (var line in Text(["diff", "-U0", "--no-color", "--no-ext-diff", "-M", baseCommit, "--", .. paths]).Split('\n'))
        {
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                current = line.StartsWith("+++ b/", StringComparison.Ordinal) ? changed.GetValueOrDefault(line[6..].TrimEnd('\t')) : null;
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal) && current?.Ranges is { } ranges)
            {
                var added = line[(line.IndexOf('+', StringComparison.Ordinal) + 1)..].Split(' ')[0].Split(',');
                var start = int.Parse(added[0], System.Globalization.CultureInfo.InvariantCulture);
                var count = added.Length > 1 ? int.Parse(added[1], System.Globalization.CultureInfo.InvariantCulture) : 1;
                ranges.Add(count == 0 ? new ChangedRange(start, start, true) : new ChangedRange(start, start + count - 1, false));
            }
        }
    }
}

/// <summary>Bad input: exit code 3.</summary>
internal sealed class InputException(string message) : Exception(message);
