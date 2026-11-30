using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TaskFlow.Application.Abstractions;
using TaskFlow.Domain.Common;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Adds an <see cref="AuditLog"/> row for every inserted, updated or deleted <see cref="IAuditable"/>
/// entity, in the same save and therefore the same transaction as the change itself.
/// </summary>
/// <remarks>
/// Updates record only the properties that changed, with their old and new values. Secrets are
/// masked; timestamps and the row version are left out because they change on every save and would
/// only add noise.
/// </remarks>
internal sealed class AuditInterceptor : SaveChangesInterceptor
{
    public const string Masked = "***";

    private static readonly HashSet<string> SensitiveProperties = new(StringComparer.Ordinal)
    {
        nameof(User.PasswordHash),
        nameof(User.SecurityStamp),
        nameof(RefreshToken.TokenHash),
        nameof(WorkspaceInvitation.TokenHash)
    };

    private static readonly HashSet<string> IgnoredProperties = new(StringComparer.Ordinal)
    {
        nameof(IHasTimestamps.CreatedAt),
        nameof(IHasTimestamps.UpdatedAt),
        nameof(TaskItem.Version)
    };

    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _clock;

    public AuditInterceptor(ICurrentUser currentUser, TimeProvider clock)
    {
        _currentUser = currentUser;
        _clock = clock;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
            WriteAuditEntries(context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context)
            WriteAuditEntries(context);
        return base.SavingChanges(eventData, result);
    }

    private void WriteAuditEntries(DbContext context)
    {
        var now = _clock.GetUtcNow();
        var entries = context.ChangeTracker.Entries()
            .Where(e => e.Entity is IAuditable && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        foreach (var entry in entries)
        {
            var action = entry.State switch
            {
                EntityState.Added => AuditAction.Created,
                EntityState.Deleted => AuditAction.Deleted,
                _ => AuditAction.Updated
            };

            var changes = Describe(entry, action);
            if (action == AuditAction.Updated && changes.Count == 0)
                continue;

            var entity = (BaseEntity)entry.Entity;
            context.Add(new AuditLog(
                WorkspaceOf(entry.Entity),
                _currentUser.UserId,
                entry.Metadata.ClrType.Name,
                entity.Id,
                action,
                changes.ToJsonString(JsonOptions),
                now,
                _currentUser.CorrelationId,
                _currentUser.IpAddress));
        }
    }

    internal static JsonObject Describe(EntityEntry entry, AuditAction action)
    {
        var changes = new JsonObject();
        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (IgnoredProperties.Contains(name) || property.Metadata.IsShadowProperty())
                continue;
            if (action == AuditAction.Updated && !property.IsModified)
                continue;

            var oldValue = action == AuditAction.Created ? null : property.OriginalValue;
            var newValue = action == AuditAction.Deleted ? null : property.CurrentValue;
            if (action == AuditAction.Updated && Equals(oldValue, newValue))
                continue;

            var sensitive = SensitiveProperties.Contains(name);
            changes[name] = new JsonObject
            {
                ["old"] = sensitive && oldValue is not null ? Masked : ToNode(oldValue),
                ["new"] = sensitive && newValue is not null ? Masked : ToNode(newValue)
            };
        }

        return changes;
    }

    private static Guid? WorkspaceOf(object entity) => entity switch
    {
        Workspace workspace => workspace.Id,
        IWorkspaceScoped scoped => scoped.WorkspaceId,
        _ => null
    };

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        Enum e => JsonValue.Create(e.ToString()),
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), JsonOptions)
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
