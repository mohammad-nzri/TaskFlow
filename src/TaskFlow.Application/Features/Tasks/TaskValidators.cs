using FluentValidation;
using TaskFlow.Application.Features.Tasks.Commands;
using TaskFlow.Application.Features.Tasks.Queries;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Tasks;

public sealed class CreateTaskCommandValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(10_000);
        RuleFor(x => x.Priority).IsInEnum();
        RuleFor(x => x.LabelIds).Must(l => l is null || l.Count <= 10).WithMessage("A task can have at most 10 labels.");
        RuleFor(x => x.IdempotencyKey).MaximumLength(100).Matches("^[A-Za-z0-9_\\-:.]+$")
            .When(x => x.IdempotencyKey is not null)
            .WithMessage("Idempotency-Key may contain letters, digits and - _ : . only.");
    }
}

public sealed class UpdateTaskCommandValidator : AbstractValidator<UpdateTaskCommand>
{
    public UpdateTaskCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(10_000);
        RuleFor(x => x.Priority).IsInEnum();
        RuleFor(x => x.LabelIds).Must(l => l is null || l.Count <= 10).WithMessage("A task can have at most 10 labels.");
    }
}

public sealed class MoveTaskCommandValidator : AbstractValidator<MoveTaskCommand>
{
    public MoveTaskCommandValidator()
    {
        RuleFor(x => x.ColumnId).NotEmpty();
        RuleFor(x => x.Index).GreaterThanOrEqualTo(0);
    }
}

public sealed class AddChecklistItemCommandValidator : AbstractValidator<AddChecklistItemCommand>
{
    public AddChecklistItemCommandValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MaximumLength(300);
    }
}

public sealed class UpdateChecklistItemCommandValidator : AbstractValidator<UpdateChecklistItemCommand>
{
    public UpdateChecklistItemCommandValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MaximumLength(300);
    }
}

public sealed class SearchTasksQueryValidator : AbstractValidator<SearchTasksQuery>
{
    public SearchTasksQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, PageLimits.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Search).MaximumLength(200);
        RuleFor(x => x.SortBy).IsInEnum();
        RuleFor(x => x.DueTo).GreaterThanOrEqualTo(x => x.DueFrom).When(x => x.DueFrom is not null && x.DueTo is not null);
    }
}
