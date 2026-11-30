using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Labels;

public sealed record SaveLabelRequest(string Name, string Color);

public sealed record LabelDto(Guid Id, string Name, string Color);

public sealed class SaveLabelRequestValidator : AbstractValidator<SaveLabelRequest>
{
    public SaveLabelRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Color).NotEmpty().Matches("^#[0-9A-Fa-f]{6}$").WithMessage("Color must be a hex value such as #22C55E.");
    }
}

public interface ILabelService
{
    Task<IReadOnlyList<LabelDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<LabelDto> CreateAsync(Guid workspaceId, SaveLabelRequest request, CancellationToken cancellationToken = default);

    Task<LabelDto> UpdateAsync(Guid workspaceId, Guid labelId, SaveLabelRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid workspaceId, Guid labelId, CancellationToken cancellationToken = default);
}

internal sealed class LabelService : ILabelService
{
    public const int MaxLabelsPerWorkspace = 100;

    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICacheBase _cache;
    private readonly IMediator _mediator;
    private readonly CacheOptions _cacheOptions;
    private readonly IValidator<SaveLabelRequest> _validator;

    public LabelService(IAppDbContext db, IAccessControl access, ICacheBase cache, IMediator mediator, IOptions<CacheOptions> cacheOptions, IValidator<SaveLabelRequest> validator)
    {
        _db = db;
        _access = access;
        _cache = cache;
        _mediator = mediator;
        _cacheOptions = cacheOptions.Value;
        _validator = validator;
    }

    public async Task<IReadOnlyList<LabelDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);

        return await _cache.GetAsync(
            CacheKeys.Labels(workspaceId),
            async () => (IReadOnlyList<LabelDto>)await _db.Labels.AsNoTracking()
                .Where(l => l.WorkspaceId == workspaceId)
                .OrderBy(l => l.Name).ThenBy(l => l.Id)
                .Select(l => new LabelDto(l.Id, l.Name, l.Color))
                .ToListAsync(cancellationToken),
            TimeSpan.FromMinutes(_cacheOptions.DefaultMinutes),
            cancellationToken);
    }

    public async Task<LabelDto> CreateAsync(Guid workspaceId, SaveLabelRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageLabels, cancellationToken);

        if (await _db.Labels.CountAsync(l => l.WorkspaceId == workspaceId, cancellationToken) >= MaxLabelsPerWorkspace)
            throw new DomainException("label_limit", $"A workspace can have at most {MaxLabelsPerWorkspace} labels.");
        await EnsureUniqueAsync(workspaceId, request.Name, null, cancellationToken);

        var label = new Label(workspaceId, request.Name, request.Color.ToUpperInvariant());
        _db.Labels.Add(label);
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new LabelsChangedEvent(workspaceId), cancellationToken);
        return new LabelDto(label.Id, label.Name, label.Color);
    }

    public async Task<LabelDto> UpdateAsync(Guid workspaceId, Guid labelId, SaveLabelRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageLabels, cancellationToken);
        await EnsureUniqueAsync(workspaceId, request.Name, labelId, cancellationToken);

        var label = await _db.Labels.FirstOrDefaultAsync(l => l.Id == labelId && l.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new NotFoundException("Label", labelId);

        label.Update(request.Name, request.Color.ToUpperInvariant());
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new LabelsChangedEvent(workspaceId), cancellationToken);
        return new LabelDto(label.Id, label.Name, label.Color);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid labelId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageLabels, cancellationToken);

        var label = await _db.Labels.FirstOrDefaultAsync(l => l.Id == labelId && l.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new NotFoundException("Label", labelId);

        _db.Labels.Remove(label);
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new LabelsChangedEvent(workspaceId), cancellationToken);
    }

    private async Task EnsureUniqueAsync(Guid workspaceId, string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        var normalized = name.Trim().ToLower();
        if (await _db.Labels.AnyAsync(l => l.WorkspaceId == workspaceId && l.Name.ToLower() == normalized && l.Id != exceptId, cancellationToken))
            throw new ConflictException("label_name_taken", "A label with this name already exists.");
    }
}
