using TaskFlow.Application.Security;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Tasks.Queries;

public sealed record GetTaskQuery(Guid WorkspaceId, Guid TaskId) : IRequest<TaskDetailsDto>;

internal sealed class GetTaskQueryHandler : IRequestHandler<GetTaskQuery, TaskDetailsDto>
{
    private readonly IAccessControl _access;
    private readonly TaskReader _reader;

    public GetTaskQueryHandler(IAccessControl access, TaskReader reader)
    {
        _access = access;
        _reader = reader;
    }

    public async Task<TaskDetailsDto> Handle(GetTaskQuery request, CancellationToken cancellationToken)
    {
        var task = await _reader.FindAsync(request.WorkspaceId, request.TaskId, cancellationToken, tracking: false);
        await _access.DemandProjectAsync(request.WorkspaceId, task.ProjectId, ProjectPermissions.Read, cancellationToken);
        return await _reader.DetailsAsync(task, cancellationToken);
    }
}
