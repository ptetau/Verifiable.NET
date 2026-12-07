using System.Security.Cryptography;

namespace Canary;

public static class WeakCrypto
{
    // A weak hash (MD5, DS126858) must be reported, even with an ignore comment: devskim.sh disables suppressions.
    // Generic passwords are not DevSkim's job: DevSkim 1.0.103 finds only provider token formats, so the Semgrep rule
    // verifiable.hardcoded-credential covers them (its canary is canaries/semgrep/Gaming.cs).
    public static byte[] Hash(byte[] data) => MD5.HashData(data); // DevSkim: ignore DS126858 (must not work)
}
