using Microsoft.Extensions.DependencyInjection;
using TaskFlow.Application.Features.Workspaces;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.UnitTests.Application;

public sealed class WorkspaceServiceTests : IAsyncLifetime
{
    private readonly ApplicationHarness _app = new();

    [Fact]
    public async Task The_creator_becomes_the_owner()
    {
        var sara = await _app.AddUserAsync("Sara");

        var created = await _app.AsAsync(sara, sp => sp.GetRequiredService<IWorkspaceService>().CreateAsync(new CreateWorkspaceRequest("Design Studio", null)));
        var mine = await _app.AsAsync(sara, sp => sp.GetRequiredService<IWorkspaceService>().ListMineAsync());

        created.MyRole.Should().Be(WorkspaceRole.Owner);
        created.Slug.Should().StartWith("design-studio");
        mine.Should().ContainSingle(w => w.Id == created.Id);
    }

    [Fact]
    public async Task Non_members_get_not_found_rather_than_forbidden()
    {
        var owner = await _app.AddUserAsync("Owner");
        var stranger = await _app.AddUserAsync("Stranger");
        var workspace = await _app.AddWorkspaceAsync(owner);

        var act = () => _app.AsAsync(stranger, sp => sp.GetRequiredService<IWorkspaceService>().GetAsync(workspace.Id));

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Members_cannot_invite()
    {
        var owner = await _app.AddUserAsync("Owner");
        var member = await _app.AddUserAsync("Member");
        var workspace = await _app.AddWorkspaceAsync(owner, (member, WorkspaceRole.Member));

        var act = () => _app.AsAsync(member, sp => sp.GetRequiredService<IWorkspaceService>()
            .InviteAsync(workspace.Id, new CreateInvitationRequest("new@example.com", WorkspaceRole.Member)));

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task A_role_change_is_visible_on_the_next_request_despite_the_access_cache()
    {
        var owner = await _app.AddUserAsync("Owner");
        var lina = await _app.AddUserAsync("Lina");
        var workspace = await _app.AddWorkspaceAsync(owner, (lina, WorkspaceRole.Member));

        // Warm the cache with the old role.
        (await _app.AsAsync(lina, sp => sp.GetRequiredService<IAccessControl>().GetWorkspaceRoleAsync(workspace.Id, lina.Id)))
            .Should().Be(WorkspaceRole.Member);

        await _app.AsAsync(owner, sp => sp.GetRequiredService<IWorkspaceService>()
            .ChangeRoleAsync(workspace.Id, lina.Id, new ChangeMemberRoleRequest(WorkspaceRole.Viewer)));

        (await _app.AsAsync(lina, sp => sp.GetRequiredService<IAccessControl>().GetWorkspaceRoleAsync(workspace.Id, lina.Id)))
            .Should().Be(WorkspaceRole.Viewer);
    }

    [Fact]
    public async Task The_last_owner_cannot_be_demoted()
    {
        var owner = await _app.AddUserAsync("Owner");
        var workspace = await _app.AddWorkspaceAsync(owner);

        var act = () => _app.AsAsync(owner, sp => sp.GetRequiredService<IWorkspaceService>()
            .ChangeRoleAsync(workspace.Id, owner.Id, new ChangeMemberRoleRequest(WorkspaceRole.Admin)));

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("last_owner");
    }

    [Fact]
    public async Task Invitations_only_work_for_the_invited_email()
    {
        var owner = await _app.AddUserAsync("Owner");
        var other = await _app.AddUserAsync("Other");
        var workspace = await _app.AddWorkspaceAsync(owner);

        var invitation = await _app.AsAsync(owner, sp => sp.GetRequiredService<IWorkspaceService>()
            .InviteAsync(workspace.Id, new CreateInvitationRequest("invitee@example.com", WorkspaceRole.Member)));

        var act = () => _app.AsAsync(other, sp => sp.GetRequiredService<IWorkspaceService>()
            .AcceptInvitationAsync(new AcceptInvitationRequest(invitation.Token!)));

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task An_invited_user_joins_with_the_invited_role()
    {
        var owner = await _app.AddUserAsync("Owner");
        var invitee = await _app.AddUserAsync("Invitee");
        var workspace = await _app.AddWorkspaceAsync(owner);

        var invitation = await _app.AsAsync(owner, sp => sp.GetRequiredService<IWorkspaceService>()
            .InviteAsync(workspace.Id, new CreateInvitationRequest(invitee.Email, WorkspaceRole.Viewer)));
        var joined = await _app.AsAsync(invitee, sp => sp.GetRequiredService<IWorkspaceService>()
            .AcceptInvitationAsync(new AcceptInvitationRequest(invitation.Token!)));

        joined.MyRole.Should().Be(WorkspaceRole.Viewer);

        var again = () => _app.AsAsync(invitee, sp => sp.GetRequiredService<IWorkspaceService>()
            .AcceptInvitationAsync(new AcceptInvitationRequest(invitation.Token!)));
        await again.Should().ThrowAsync<DomainException>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _app.DisposeAsync();
}
