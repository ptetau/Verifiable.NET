using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Verifiable.Analyzers.Smt;

#pragma warning disable RS1035

/// <summary>
/// Who owns a file on Unix. .NET has no public API for the owner, so this calls libc <c>stat</c> and reads
/// <c>st_uid</c> at the offset the platform uses. It fails closed: on a platform whose layout is not known, or if
/// the mode read back from the same buffer does not match the mode .NET reports, the owner is "unknown".
/// </summary>
internal static class UnixOwnership
{
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int Stat([MarshalAs(UnmanagedType.LPStr)] string path, byte[] buffer);

    /// <summary>Effective user id of this process, or <c>null</c> if it cannot be read.</summary>
    internal static uint? CurrentUserId()
    {
        try { return GetEuid(); }
        catch { return null; }
    }

    /// <summary>
    /// Owner of <paramref name="path"/> (links are followed; callers reject links separately). <paramref name="mode"/>
    /// is the permission mode .NET reports for the file, used to check that the buffer was read at the right offsets.
    /// </summary>
    internal static uint? OwnerOf(string path, int mode)
    {
        try
        {
            int uidOffset, modeOffset, modeSize;
            var arch = RuntimeInformation.ProcessArchitecture;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && arch == Architecture.X64) { uidOffset = 28; modeOffset = 24; modeSize = 4; }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && arch == Architecture.Arm64) { uidOffset = 24; modeOffset = 16; modeSize = 4; }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && (arch == Architecture.X64 || arch == Architecture.Arm64)) { uidOffset = 16; modeOffset = 4; modeSize = 2; }
            else return null;

            var buffer = new byte[512];
            if (Stat(path, buffer) != 0) return null;

            var statMode = modeSize == 4 ? BitConverter.ToUInt32(buffer, modeOffset) : BitConverter.ToUInt16(buffer, modeOffset);
            if ((statMode & 0xFFF) != (mode & 0xFFF)) return null;

            return BitConverter.ToUInt32(buffer, uidOffset);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True only if the file's owner is known and is the effective user of this process.</summary>
    internal static bool IsOwnedByCurrentUser(string path, int mode)
    {
        var me = CurrentUserId();
        var owner = OwnerOf(path, mode);
        return me is not null && owner is not null && me == owner;
    }
}
