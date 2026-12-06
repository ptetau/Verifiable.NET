using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Verifiable.Core;

namespace Verifiable.Analyzers.Smt;

// The disk cache is utility code, but a cache hit replaces a Z3 call, so a forged entry would be a forged proof.
// Entries are therefore signed with a per-user secret and kept in a per-user folder; the decision to trust an
// entry is made by the kernel (ProofKernel.AcceptCachedAnswer).
#pragma warning disable RS1035

/// <summary>
/// A per-user, HMAC-signed store of definitive Z3 answers.
/// </summary>
/// <remarks>
/// Each entry is bound to its query hash, so a valid entry cannot be copied onto another query. Anything that
/// fails to verify is ignored and the query goes to Z3. If the folder or key cannot be set up safely, the disk
/// cache is simply not used.
/// </remarks>
internal sealed class SignedAnswerCache
{
    private const string KeyFileName = "cache.key";
    private const string MacPrefix = "mac=";
    private const int KeyLength = 32;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _directory;
    private readonly byte[] _key;

    private SignedAnswerCache(string directory, byte[] key)
    {
        _directory = directory;
        _key = key;
    }

    /// <summary>The default cache location: <c>&lt;LocalApplicationData&gt;/Verifiable/smt-cache-v2</c>.</summary>
    internal static string? DefaultDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "Verifiable", "smt-cache-v2");
    }

    /// <summary>Minimum length (in characters) required for an explicit portable CI HMAC secret (<c>VERIFIABLE_CACHE_KEY</c>).</summary>
    internal const int MinPortableSecretLength = 16;

    /// <summary>Whether a valid portable HMAC key is configured in the environment.</summary>
    internal static bool HasPortableKeyConfigured()
    {
        var secret = Environment.GetEnvironmentVariable("VERIFIABLE_CACHE_KEY");
        return secret is not null && secret.Trim().Length >= MinPortableSecretLength;
    }

    /// <summary>
    /// Opens the cache configured by an explicit directory/key, <c>VERIFIABLE_CACHE_DIR</c>/<c>VERIFIABLE_CACHE_KEY</c>,
    /// or <see cref="DefaultDirectory"/>. When a portable secret (<c>VERIFIABLE_CACHE_KEY</c>) is supplied, entries are
    /// authenticated with an HMAC key derived from that secret instead of a host-local <c>cache.key</c> file, so CI
    /// caches restored across runner VMs stay valid while untrusted entries without the secret are rejected.
    /// </summary>
    internal static SignedAnswerCache? OpenConfigured(string? explicitDirectory = null, string? explicitSecret = null)
    {
        var dir = !string.IsNullOrWhiteSpace(explicitDirectory)
            ? explicitDirectory
            : Environment.GetEnvironmentVariable("VERIFIABLE_CACHE_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            dir = DefaultDirectory();
        }

        var secret = !string.IsNullOrWhiteSpace(explicitSecret)
            ? explicitSecret
            : Environment.GetEnvironmentVariable("VERIFIABLE_CACHE_KEY");
        if (!string.IsNullOrWhiteSpace(secret))
        {
            return OpenPortable(dir, secret!);
        }

        return Open(dir);
    }

    /// <summary>
    /// Opens a shareable cache authenticated by <paramref name="secret"/> (at least <see cref="MinPortableSecretLength"/>
    /// characters). Returns <c>null</c> if the secret is too short or the directory is a link/reparse point.
    /// </summary>
    internal static SignedAnswerCache? OpenPortable(string? directory, string secret)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var trimmed = secret?.Trim() ?? string.Empty;
        if (trimmed.Length < MinPortableSecretLength) return null;

        try
        {
            var full = Path.GetFullPath(directory!);
            if (File.Exists(full)) return null;
            if (!Directory.Exists(full))
            {
                Directory.CreateDirectory(full);
            }

            var attrs = new DirectoryInfo(full).Attributes;
            if ((attrs & FileAttributes.ReparsePoint) != 0) return null;

            byte[] key;
            using (var sha = SHA256.Create())
            {
                key = sha.ComputeHash(Utf8NoBom.GetBytes("Verifiable.PortableCache.v1:" + trimmed));
            }

            SweepStaleTempFiles(full);
            return new SignedAnswerCache(full, key);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Opens (creating if needed) the cache in <paramref name="directory"/>. Returns <c>null</c> if the folder
    /// or its key cannot be set up safely, in which case callers must not use a disk cache at all.
    /// </summary>
    /// <remarks>
    /// A folder or key that someone else could have written to is never trusted: an attacker who planted a key
    /// could sign any answer. A fresh folder is built under a temporary name, locked to the owner, given a new
    /// key and only then renamed into place. An existing folder is used only if it is a real directory (not a
    /// link) and, on Unix, neither it nor its key is accessible to group or others and both are owned by the current
    /// user (<c>geteuid</c>). On Windows, the folder and key must be owned by the
    /// user (or SYSTEM or Administrators) and no ACL entry may let anyone else in (see <see cref="WindowsAcl"/>).
    /// Anything else is moved aside and replaced once.
    /// </remarks>
    internal static SignedAnswerCache? Open(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return null;

        try
        {
            // Without the ACL API we cannot tell a private folder from a planted one, so use no disk cache, and
            // leave any existing folder alone for a runtime that can check it.
            if (IsWindows && !WindowsFileAcl.IsAvailable) return null;

            var full = Path.GetFullPath(directory!);
            var parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent)) return null;

            if (!Directory.Exists(parent))
            {
                Directory.CreateDirectory(parent);
                TryRestrictToOwner(parent!, OwnerOnlyDirectory);
            }

            if (!Directory.Exists(full))
            {
                TryCreateFresh(full);
            }

            var key = TryLoadTrustedKey(full);
            if (key is null)
            {
                // Something we did not create safely is in the way: set it aside and start again, once.
                if (Directory.Exists(full) || File.Exists(full))
                {
                    Directory.Move(full, full + ".untrusted-" + Guid.NewGuid().ToString("N"));
                }

                TryCreateFresh(full);
                key = TryLoadTrustedKey(full);
            }

            if (key is null) return null;

            SweepStaleTempFiles(full);
            return new SignedAnswerCache(full, key);
        }
        catch
        {
            return null;
        }
    }

    internal bool TryLoad(string hash, out SmtQueryResult? result)
    {
        result = null;
        try
        {
            var path = EntryPath(hash);
            if (path is null || !File.Exists(path)) return false;

            var lines = File.ReadAllLines(path, Utf8NoBom);
            if (lines.Length < 2 || !lines[lines.Length - 1].StartsWith(MacPrefix, StringComparison.Ordinal)) return false;

            var body = new string[lines.Length - 1];
            Array.Copy(lines, body, body.Length);
            var expectedMac = Sign(hash, body);
            var authentic = FixedTimeEquals(expectedMac, lines[lines.Length - 1].Substring(MacPrefix.Length));

            if (!Enum.TryParse<SmtStatus>(body[0], out var status) || !Enum.IsDefined(typeof(SmtStatus), status)) return false;
            if (!ProofKernel.AcceptCachedAnswer(authentic, status)) return false;

            var model = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 1; i < body.Length; i++)
            {
                var eq = body[i].IndexOf('=');
                if (eq > 0)
                {
                    model[body[i].Substring(0, eq)] = body[i].Substring(eq + 1);
                }
            }

            result = new SmtQueryResult(status, hash, model, null);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Saves of one entry are serialised within this process: the first writes the entry and the rest find it valid and
    /// return without writing a temp file. Without this, parallel saves of the same query each wrote a temp file, and on
    /// Windows a virus scanner could hold enough of them to outlast the delete retries (SignedAnswerCacheTests). Writers in
    /// other processes still race safely through write-then-rename. The locks are striped, so memory stays bounded.
    /// </summary>
    private static readonly object[] SaveLocks = CreateSaveLocks();

    private static object[] CreateSaveLocks()
    {
        var locks = new object[64];
        for (var i = 0; i < locks.Length; i++) locks[i] = new object();
        return locks;
    }

    internal void Save(string hash, SmtQueryResult result)
    {
        if (!ProofKernel.IsCacheable(result.Status)) return;

        var stripe = (StringComparer.Ordinal.GetHashCode(hash) & int.MaxValue) % SaveLocks.Length;
        lock (SaveLocks[stripe])
        {
            SaveCore(hash, result);
        }
    }

    private void SaveCore(string hash, SmtQueryResult result)
    {
        string? temp = null;
        try
        {
            var path = EntryPath(hash);
            if (path is null) return;

            // The query hash fixes the answer, so a valid existing entry never needs rewriting.
            if (File.Exists(path) && TryLoad(hash, out _)) return;

            var body = new List<string>(result.Model.Count + 1) { result.Status.ToString() };
            foreach (var kv in result.Model)
            {
                // Keys are split at the first '='; a key containing one could not round-trip, so skip caching.
                if (kv.Key.IndexOf('=') >= 0) return;
                body.Add($"{OneLine(kv.Key)}={OneLine(kv.Value)}");
            }

            var lines = new List<string>(body) { MacPrefix + Sign(hash, body.ToArray()) };

            // Write then rename, so a reader never sees a half-written entry.
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllLines(temp, lines, Utf8NoBom); // the folder is owner-only, so entries need no chmod of their own
            if (File.Exists(path))
            {
                // Another writer may have finished first; then there is nothing to replace.
                if (TryLoad(hash, out _)) return;
                File.Replace(temp, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch
        {
            // Cache write failures are non-fatal; a concurrent writer may simply have won.
        }
        finally
        {
            if (temp is not null)
            {
                DeleteWithRetry(temp);
            }
        }
    }

    /// <summary>
    /// Deletes a temp file, retrying briefly: on Windows a virus scanner or indexer can hold a newly written
    /// file open for a moment, and a failed delete would otherwise leave the file behind.
    /// </summary>
    private static void DeleteWithRetry(string path)
    {
        // Up to about 1.4 s on the analyzer's own thread: Windows Defender can hold a fresh file for several hundred
        // milliseconds, and CI showed the old 0.3 s budget leaving a temp file behind under 500 concurrent writers.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (TryDelete(path)) return;
            System.Threading.Thread.Sleep(40 * (attempt + 1));
        }

        // Still held. On a loaded CI runner Defender held files for longer than that, and the file then stayed until a
        // later open swept it as stale. Keep trying off this thread for up to 30 s more, so the build is not held up.
        System.Threading.Tasks.Task.Run(() =>
        {
            for (var attempt = 0; attempt < 60; attempt++)
            {
                System.Threading.Thread.Sleep(500);
                if (TryDelete(path)) return;
            }
        });
    }

    /// <summary>Deletes <paramref name="path"/> if it exists. False when the file is still there.</summary>
    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Removes temp files left behind by a crash or a delete that kept failing. Best effort.</summary>
    private static void SweepStaleTempFiles(string directory)
    {
        try
        {
            var cutoff = DateTime.UtcNow - StaleTempAge;
            foreach (var temp in Directory.EnumerateFiles(directory, "*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(temp) < cutoff)
                {
                    DeleteWithRetry(temp);
                }
            }
        }
        catch
        {
            // Sweeping is housekeeping only.
        }
    }

    internal static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>Signs an entry body. Exposed for tests that forge entries.</summary>
    internal string Sign(string hash, string[] body)
    {
        using var hmac = new HMACSHA256(_key);
        var text = hash + "\n" + string.Join("\n", body);
        return ToHex(hmac.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    internal string? EntryPath(string hash)
    {
        // Hashes are lowercase SHA-256 hex; anything else could escape the folder.
        if (hash.Length != 64) return null;
        foreach (var ch in hash)
        {
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'))) return null;
        }

        return Path.Combine(_directory, hash + ".cache");
    }

    private const int OwnerOnlyDirectory = 448; // 0700
    private const int OwnerOnlyFile = 384;      // 0600
    private const int GroupAndOtherBits = 63;   // 0077

    private static readonly Type? UnixFileModeType = typeof(File).Assembly.GetType("System.IO.UnixFileMode");
    private static readonly System.Reflection.MethodInfo? GetUnixFileModeMethod =
        UnixFileModeType is null ? null : typeof(File).GetMethod("GetUnixFileMode", new[] { typeof(string) });
    private static readonly System.Reflection.MethodInfo? SetUnixFileModeMethod =
        UnixFileModeType is null ? null : typeof(File).GetMethod("SetUnixFileMode", new[] { typeof(string), UnixFileModeType });

    private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>Builds a complete, owner-only cache folder under a temporary name and renames it into place.</summary>
    private static void TryCreateFresh(string full)
    {
        var staging = full + ".new-" + Guid.NewGuid().ToString("N");
        try
        {
            CreateOwnerOnlyDirectory(staging);

            // On Unix, until the chmod above, a permissive umask may have left the folder open. Refuse it if anyone used that window.
            if (Directory.EnumerateFileSystemEntries(staging).GetEnumerator().MoveNext()) return;

            var key = new byte[KeyLength];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(key);
            }

            var keyPath = Path.Combine(staging, KeyFileName);
            using (var fs = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write))
            {
                fs.Write(key, 0, key.Length);
            }

            RestrictToOwner(keyPath, OwnerOnlyFile);
            Directory.Move(staging, full); // fails if another process got there first; its folder is checked instead
        }
        catch
        {
            // Lost a race or cannot lock the folder down; the caller checks whatever is at `full`.
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void CreateOwnerOnlyDirectory(string path)
    {
        if (IsWindows)
        {
            // Created with a protected owner-only ACL in one call; files created inside inherit it.
            WindowsFileAcl.CreateOwnerOnlyDirectory(path);
            return;
        }

        Directory.CreateDirectory(path);
        RestrictToOwner(path, OwnerOnlyDirectory);
    }

    /// <summary>Returns the folder's key only if neither the folder nor the key could have been written by anyone else.</summary>
    private static byte[]? TryLoadTrustedKey(string full)
    {
        if (!Directory.Exists(full) || IsLink(full) || !IsOwnerOnly(full)) return null;

        var keyPath = Path.Combine(full, KeyFileName);
        if (!File.Exists(keyPath) || IsLink(keyPath) || !IsOwnerOnly(keyPath)) return null;

        var key = File.ReadAllBytes(keyPath);
        return key.Length == KeyLength ? key : null;
    }

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsOwnerOnly(string path)
    {
        if (IsWindows) return WindowsFileAcl.IsOwnerOnly(path);

        // No way to read the mode (runtime older than .NET 7): do not trust the folder.
        if (GetUnixFileModeMethod is null) return false;

        var mode = Convert.ToInt32(GetUnixFileModeMethod.Invoke(null, new object[] { path }));
        // Mode 700 is not enough: a folder or key owned by another user (root, say) can be readable to us only
        // because it is mode 755 or because we are root. Require that we own it.
        return (mode & GroupAndOtherBits) == 0 && UnixOwnership.IsOwnedByCurrentUser(path, mode);
    }

    private static void RestrictToOwner(string path, int mode)
    {
        if (IsWindows) return; // the cache folder's ACL is set when it is created; see CreateOwnerOnlyDirectory
        if (SetUnixFileModeMethod is null || UnixFileModeType is null)
        {
            throw new IOException("This runtime cannot set Unix file modes.");
        }

        SetUnixFileModeMethod.Invoke(null, new object[] { path, Enum.ToObject(UnixFileModeType, mode) });
    }

    private static void TryRestrictToOwner(string path, int mode)
    {
        try { RestrictToOwner(path, mode); } catch { /* best effort for the parent folder */ }
    }

    private static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');

    private static bool FixedTimeEquals(string expected, string actual)
    {
        if (expected.Length != actual.Length) return false;
        var diff = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            diff |= expected[i] ^ actual[i];
        }

        return diff == 0;
    }

    private static string ToHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("x2"));
        }

        return sb.ToString();
    }
}
