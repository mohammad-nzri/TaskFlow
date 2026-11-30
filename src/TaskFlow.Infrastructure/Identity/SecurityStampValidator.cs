using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;

namespace TaskFlow.Infrastructure.Identity;

/// <summary>
/// Checks on every authenticated request that the account behind a token is still active, that the
/// token was issued after the last password change or "sign out everywhere", and that a system-admin
/// claim is still backed by the database.
/// </summary>
public sealed class SecurityStampValidator
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly IAppDbContext _db;
    private readonly ICacheBase _cache;

    public SecurityStampValidator(IAppDbContext db, ICacheBase cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<bool> IsValidAsync(Guid userId, string? stamp, bool claimsSystemAdmin, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(stamp))
            return false;

        var state = await _cache.GetAsync(
            CacheKeys.UserStamp(userId),
            async () => await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new UserSecurityState(u.SecurityStamp, u.IsActive, u.IsSystemAdmin))
                .FirstOrDefaultAsync(cancellationToken) ?? new UserSecurityState(string.Empty, false, false),
            Lifetime,
            cancellationToken);

        return state.IsActive
            && string.Equals(state.Stamp, stamp, StringComparison.Ordinal)
            && (!claimsSystemAdmin || state.IsSystemAdmin);
    }

    public sealed record UserSecurityState(string Stamp, bool IsActive, bool IsSystemAdmin);
}
