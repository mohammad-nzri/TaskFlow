using FluentValidation;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Application.Features.Projects;

public sealed record CreateProjectRequest(string Name, string Key, string? Description, string? Color, ProjectVisibility Visibility = ProjectVisibility.Workspace);

public sealed record UpdateProjectRequest(string Name, string? Description, string Color, ProjectVisibility Visibility);

public sealed record ProjectDto(
    Guid Id,
    Guid WorkspaceId,
    string Name,
    string Key,
    string? Description,
    string Color,
    ProjectVisibility Visibility,
    bool IsArchived,
    ProjectRole MyRole,
    int OpenTaskCount,
    int TotalTaskCount,
    DateTimeOffset CreatedAt);

public sealed record ProjectListQuery(string? Search, bool IncludeArchived = false, int Page = 1, int PageSize = 20);

public sealed record SetProjectMemberRequest(ProjectRole Role);

public sealed record ProjectMemberDto(UserSummaryDto User, ProjectRole Role);

public sealed record ProjectTeamDto(Guid TeamId, string TeamName, ProjectRole Role);

public sealed record ProjectAccessDto(IReadOnlyList<ProjectMemberDto> Members, IReadOnlyList<ProjectTeamDto> Teams);

public sealed record SaveColumnRequest(string Name, ColumnCategory Category);

public sealed record MoveColumnRequest(int Index);

public sealed record ColumnDto(Guid Id, string Name, ColumnCategory Category, int Position);

public sealed class CreateProjectRequestValidator : AbstractValidator<CreateProjectRequest>
{
    public CreateProjectRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Key).NotEmpty().Matches("^[A-Za-z][A-Za-z0-9]{1,9}$")
            .WithMessage("Key must be 2-10 letters or digits and start with a letter.");
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Color).Matches("^#[0-9A-Fa-f]{6}$").When(x => x.Color is not null);
        RuleFor(x => x.Visibility).IsInEnum();
    }
}

public sealed class UpdateProjectRequestValidator : AbstractValidator<UpdateProjectRequest>
{
    public UpdateProjectRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Color).NotEmpty().Matches("^#[0-9A-Fa-f]{6}$");
        RuleFor(x => x.Visibility).IsInEnum();
    }
}

public sealed class SaveColumnRequestValidator : AbstractValidator<SaveColumnRequest>
{
    public SaveColumnRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Category).IsInEnum();
    }
}

public sealed class SetProjectMemberRequestValidator : AbstractValidator<SetProjectMemberRequest>
{
    public SetProjectMemberRequestValidator()
    {
        RuleFor(x => x.Role).IsInEnum();
    }
}
