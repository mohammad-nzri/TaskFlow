using System.Security.Cryptography;

namespace TaskFlow.Infrastructure.Identity;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    private static readonly Lazy<string> GeneratedKey = new(() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));

    public string Issuer { get; set; } = "TaskFlow";

    public string Audience { get; set; } = "TaskFlow.Clients";

    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>
    /// For local development only: when no <see cref="SigningKey"/> is configured, use a random key
    /// generated at start-up. Tokens then stop working when the process restarts, which is fine on a
    /// developer machine and keeps a real key out of the repository. Never enable this in production.
    /// </summary>
    public bool GenerateKeyIfMissing { get; set; }

    public void ApplyGeneratedKeyIfMissing()
    {
        if (GenerateKeyIfMissing && string.IsNullOrEmpty(SigningKey))
            SigningKey = GeneratedKey.Value;
    }
}
