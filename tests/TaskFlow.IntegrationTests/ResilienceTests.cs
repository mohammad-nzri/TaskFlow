using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskFlow.Domain.Events;
using TaskFlow.IntegrationTests.Infrastructure;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.IntegrationTests;

/// <summary>
/// Side effects that run after a change is saved (cache invalidation, pushes, notifications) must not
/// turn a successful write into an error response, or clients retry and repeat the work.
/// </summary>
public sealed class ResilienceTests : IntegrationTestBase
{
    public ResilienceTests(PostgresFixture postgres) : base(postgres)
    {
    }

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddScoped<INotificationHandler<MembershipChangedEvent>, BrokenHandler>();

    [SkippableFact]
    public async Task A_failing_side_effect_after_the_commit_still_returns_success()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var lina = await UserIdAsync(sara, workspace.Id, Lina);

        var response = await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{lina}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        (await Factory.DbAsync(db => db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == workspace.Id && m.UserId == lina)))
            .Should().BeFalse();
    }

    private sealed class BrokenHandler : INotificationHandler<MembershipChangedEvent>
    {
        public Task Handle(MembershipChangedEvent notification, CancellationToken cancellationToken) =>
            throw new TimeoutException("Simulated cache timeout");
    }
}
