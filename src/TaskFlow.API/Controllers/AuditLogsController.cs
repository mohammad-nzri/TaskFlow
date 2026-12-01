using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Audit;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Field-level change history of the workspace, recorded for inserts, updates and deletes of auditable
/// entities saved through EF Core (bulk statements and database cascades are not recorded).
/// Secrets are masked. Admins and owners only.
/// </summary>
[Route("api/workspaces/{workspaceId:guid}/audit-logs")]
[WorkspacePermission(WorkspacePermissions.ReadAudit)]
public sealed class AuditLogsController : ApiControllerBase
{
    private readonly IAuditService _audit;

    public AuditLogsController(IAuditService audit)
    {
        _audit = audit;
    }

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AuditLogDto>), StatusCodes.Status200OK)]
    public Task<PagedResult<AuditLogDto>> Search(Guid workspaceId, [FromQuery] AuditLogQuery query, CancellationToken cancellationToken) =>
        _audit.SearchAsync(workspaceId, query, cancellationToken);
}
