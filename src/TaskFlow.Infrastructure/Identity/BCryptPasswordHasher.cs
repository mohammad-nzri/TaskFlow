using TaskFlow.Application.Abstractions;

namespace TaskFlow.Infrastructure.Identity;

public sealed class BCryptPasswordHasher : IPasswordHasher
{
    /// <summary>
    /// 2^12 rounds: roughly 250 ms per hash on current server hardware.
    /// </summary>
    public const int WorkFactor = 12;

    private static readonly Lazy<string> DummyHash = new(() => BCrypt.Net.BCrypt.EnhancedHashPassword(Guid.NewGuid().ToString(), WorkFactor));

    private readonly int _workFactor;

    public BCryptPasswordHasher()
        : this(WorkFactor)
    {
    }

    /// <summary>
    /// Lower work factors are only meant for tests, where hashing speed matters more than strength.
    /// </summary>
    public BCryptPasswordHasher(int workFactor)
    {
        _workFactor = workFactor;
    }

    public string Hash(string password) => BCrypt.Net.BCrypt.EnhancedHashPassword(password, _workFactor);

    public bool Verify(string password, string hash)
    {
        if (string.IsNullOrEmpty(hash))
            return false;

        try
        {
            return BCrypt.Net.BCrypt.EnhancedVerify(password, hash);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return false;
        }
    }

    public void SimulateVerify(string password) => BCrypt.Net.BCrypt.EnhancedVerify(password, DummyHash.Value);

    public bool NeedsRehash(string hash)
    {
        try
        {
            return BCrypt.Net.BCrypt.PasswordNeedsRehash(hash, _workFactor);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return true;
        }
    }
}
