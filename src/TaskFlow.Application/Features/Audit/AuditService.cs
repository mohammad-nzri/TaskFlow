using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Audit;

public sealed record AuditLogQuery(
    string? EntityType = null,
    Guid? EntityId = null,
    Guid? UserId = null,
    AuditAction? Action = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    int Page = 1,
    int PageSize = 50);

public sealed record AuditLogDto(
    Guid Id,
    string EntityType,
    Guid EntityId,
    AuditAction Action,
    Guid? UserId,
    string? UserName,
    JsonElement Changes,
    string? CorrelationId,
    string? IpAddress,
    DateTimeOffset CreatedAt);

public interface IAuditService
{
    Task<PagedResult<AuditLogDto>> SearchAsync(Guid workspaceId, AuditLogQuery query, CancellationToken cancellationToken = default);
}

internal sealed class AuditService : IAuditService
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;

    public AuditService(IAppDbContext db, IAccessControl access)
    {
        _db = db;
        _access = access;
    }

    public async Task<PagedResult<AuditLogDto>> SearchAsync(Guid workspaceId, AuditLogQuery query, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ReadAudit, cancellationToken);

        if (query.Page > PageLimits.MaxPage)
            throw new ValidationException([new ValidationFailure("page", $"Page must be at most {PageLimits.MaxPage}.")]);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        var logs = _db.AuditLogs.AsNoTracking().Where(a => a.WorkspaceId == workspaceId);
        if (!string.IsNullOrWhiteSpace(query.EntityType))
            logs = logs.Where(a => a.EntityType == query.EntityType);
        if (query.EntityId is { } entityId)
            logs = logs.Where(a => a.EntityId == entityId);
        if (query.UserId is { } userId)
            logs = logs.Where(a => a.UserId == userId);
        if (query.Action is { } action)
            logs = logs.Where(a => a.Action == action);
        if (query.From is { } from)
            logs = logs.Where(a => a.CreatedAt >= from);
        if (query.To is { } to)
            logs = logs.Where(a => a.CreatedAt <= to);

        var total = await logs.LongCountAsync(cancellationToken);
        var rows = await logs
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AuditRow(
                a.Id, a.EntityType, a.EntityId, a.Action, a.UserId,
                _db.Users.Where(u => u.Id == a.UserId).Select(u => u.DisplayName).FirstOrDefault(),
                a.Changes, a.CorrelationId, a.IpAddress, a.CreatedAt))
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new AuditLogDto(
            r.Id, r.EntityType, r.EntityId, r.Action, r.UserId, r.UserName,
            ParseChanges(r.Changes), r.CorrelationId, r.IpAddress, r.CreatedAt)).ToList();

        return new PagedResult<AuditLogDto>(items, page, pageSize, total);
    }

    private static JsonElement ParseChanges(string json)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return document.RootElement.Clone();
    }

    private sealed record AuditRow(
        Guid Id, string EntityType, Guid EntityId, AuditAction Action, Guid? UserId, string? UserName,
        string Changes, string? CorrelationId, string? IpAddress, DateTimeOffset CreatedAt);
}
