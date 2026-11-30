using TaskFlow.Domain.Common;
using TaskFlow.Domain.Events;

namespace TaskFlow.Domain.Entities;

public sealed class User : BaseEntity, IHasTimestamps, IAuditable
{
    private User()
    {
    }

    public User(string email, string displayName, string passwordHash)
    {
        Email = NormalizeEmail(email);
        DisplayName = displayName.Trim();
        PasswordHash = passwordHash;
        AvatarColor = PickAvatarColor(Email);
    }

    public string Email { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    /// <summary>
    /// Changes whenever the password changes, the account is disabled or all sessions are revoked.
    /// Access tokens carry the stamp they were issued with and stop working when it no longer matches.
    /// </summary>
    public string SecurityStamp { get; private set; } = NewStamp();

    public bool IsActive { get; private set; } = true;

    /// <summary>
    /// Platform operator, not a workspace role. Grants the background job dashboard only.
    /// </summary>
    public bool IsSystemAdmin { get; private set; }

    public string AvatarColor { get; private set; } = "#6366F1";

    public int FailedLoginCount { get; private set; }

    public DateTimeOffset? LockoutEndsAt { get; private set; }

    public DateTimeOffset? LastLoginAt { get; private set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public bool IsLockedOut(DateTimeOffset now) => LockoutEndsAt is { } end && end > now;

    public void RecordFailedLogin(DateTimeOffset now, int maxAttempts, TimeSpan lockout)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= maxAttempts)
        {
            LockoutEndsAt = now.Add(lockout);
            FailedLoginCount = 0;
        }
    }

    public void RecordSuccessfulLogin(DateTimeOffset now)
    {
        FailedLoginCount = 0;
        LockoutEndsAt = null;
        LastLoginAt = now;
    }

    public void Rename(string displayName) => DisplayName = displayName.Trim();

    /// <summary>
    /// Replaces the hash without touching the stamp: used when a stored hash is upgraded to a stronger work factor.
    /// </summary>
    public void UpgradePasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void ChangePassword(string passwordHash)
    {
        PasswordHash = passwordHash;
        RotateSecurityStamp();
    }

    public void Deactivate()
    {
        IsActive = false;
        RotateSecurityStamp();
    }

    public void Activate() => IsActive = true;

    public void GrantSystemAdmin() => IsSystemAdmin = true;

    /// <summary>
    /// Takes away system administration. Tokens issued while the user was an administrator stop
    /// working on the next request.
    /// </summary>
    public void RevokeSystemAdmin()
    {
        IsSystemAdmin = false;
        RotateSecurityStamp();
    }

    public void RotateSecurityStamp()
    {
        SecurityStamp = NewStamp();
        Raise(new UserSecurityChangedEvent(Id));
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private static string PickAvatarColor(string seed)
    {
        string[] palette = ["#6366F1", "#F59E0B", "#10B981", "#EF4444", "#3B82F6", "#EC4899", "#8B5CF6", "#14B8A6"];
        var hash = 0;
        foreach (var c in seed)
            hash = unchecked((hash * 31) + c);
        return palette[(hash & int.MaxValue) % palette.Length];
    }
}
