namespace SemgrepTests;

public sealed class Credentials
{
    // ruleid: verifiable.hardcoded-credential
    private const string Password = "hunter2hunter2";

    // ruleid: verifiable.hardcoded-credential
    private static readonly string ApiKey = "abcd1234abcd1234";

    // ruleid: verifiable.hardcoded-credential
    public string ClientSecret { get; } = "s3cr3t-value";

    // ruleid: verifiable.hardcoded-connection-string-password
    private const string Db = "Server=db;User Id=admin;Password=NotReal42;";

    // ok: verifiable.hardcoded-credential
    private const string PasswordPrompt = "";

    // ok: verifiable.hardcoded-credential
    private const string Token = "{0}";

    // ok: verifiable.hardcoded-connection-string-password
    private const string Integrated = "Server=db;Integrated Security=true;";

    // ok: verifiable.hardcoded-connection-string-password
    private const string FromConfig = "Server=db;Password={password};";

    public void M(string fromConfig)
    {
        // ruleid: verifiable.hardcoded-credential
        var token = "ghp-like-but-not-real";

        // ok: verifiable.hardcoded-credential
        var password = fromConfig;

        // ok: verifiable.hardcoded-credential
        var name = "not a secret at all";
        _ = token + password + name;
    }
}
