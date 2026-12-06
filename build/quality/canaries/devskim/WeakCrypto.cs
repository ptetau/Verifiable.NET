using System.Security.Cryptography;

namespace Canary;

public static class WeakCrypto
{
    // A weak hash (MD5, DS126858) must be reported. The fake credential below is in no provider's format: DevSkim
    // 1.0.103 does not report generic passwords (a known gap, see README), only provider token formats.
    private const string ConnectionString = "Server=db;User Id=admin;Password=CanaryNotASecret42;";

    public static byte[] Hash(byte[] data) => MD5.HashData(data);

    public static string Key() => ConnectionString; // DevSkim: ignore DS114551 (must not work: suppressions are disabled)
}
