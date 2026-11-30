using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Common;

namespace TaskFlow.Application.Jobs;

public sealed record CleanupResult(int Notifications, int RefreshTokens, int IdempotencyRecords, int Invitations, int AuditLogs);

/// <summary>
/// Deletes rows that are no longer useful, using the retention periods from configuration.
/// </summary>
public sealed class CleanupJob
{
    private readonly IAppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly RetentionOptions _options;
    private readonly ILogger<CleanupJob> _logger;

    public CleanupJob(IAppDbContext db, TimeProvider clock, IOptions<RetentionOptions> options, ILogger<CleanupJob> logger)
    {
        _db = db;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<CleanupResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();

        var notificationCutoff = now.AddDays(-_options.ReadNotificationDays);
        var notifications = await _db.Notifications
            .Where(n => n.ReadAt != null && n.ReadAt < notificationCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var tokenCutoff = now.AddDays(-_options.ExpiredTokenDays);
        var tokens = await _db.RefreshTokens
            .Where(t => t.ExpiresAt < tokenCutoff || (t.RevokedAt != null && t.RevokedAt < tokenCutoff))
            .ExecuteDeleteAsync(cancellationToken);

        var idempotencyCutoff = now.AddHours(-_options.IdempotencyHours);
        var idempotency = await _db.IdempotencyRecords
            .Where(r => r.CreatedAt < idempotencyCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var invitationCutoff = now.AddDays(-30);
        var invitations = await _db.WorkspaceInvitations
            .Where(i => i.AcceptedAt == null && i.ExpiresAt < invitationCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var auditCutoff = now.AddDays(-_options.AuditLogDays);
        var audit = await _db.AuditLogs
            .Where(a => a.CreatedAt < auditCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var result = new CleanupResult(notifications, tokens, idempotency, invitations, audit);
        _logger.LogInformation("Cleanup finished: {@Result}", result);
        return result;
    }
}
