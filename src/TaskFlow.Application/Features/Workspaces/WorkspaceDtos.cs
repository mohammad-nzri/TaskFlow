using TaskFlow.Application.Features.Auth;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Application.Features.Workspaces;

public sealed record CreateWorkspaceRequest(string Name, string? Description);

public sealed record UpdateWorkspaceRequest(string Name, string? Description);

public sealed record WorkspaceDto(Guid Id, string Name, string Slug, string? Description, WorkspaceRole MyRole, IReadOnlyCollection<string> MyPermissions, DateTimeOffset CreatedAt);

public sealed record MemberDto(UserSummaryDto User, string Email, WorkspaceRole Role, DateTimeOffset JoinedAt);

public sealed record ChangeMemberRoleRequest(WorkspaceRole Role);

public sealed record CreateInvitationRequest(string Email, WorkspaceRole Role);

/// <summary>
/// <see cref="Token"/> is only present in the response to the create call. In production it travels by
/// email; it is returned here as well so API clients and tests can complete the flow.
/// </summary>
public sealed record InvitationDto(Guid Id, string Email, WorkspaceRole Role, DateTimeOffset ExpiresAt, string Status, string? Token = null);

public sealed record AcceptInvitationRequest(string Token);
