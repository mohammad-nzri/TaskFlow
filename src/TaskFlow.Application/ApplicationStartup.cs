using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskFlow.Application.Behaviors;
using TaskFlow.Application.Common;
using TaskFlow.Application.Features.Activity;
using TaskFlow.Application.Features.Audit;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Application.Features.Projects;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Application.Features.Teams;
using TaskFlow.Application.Features.Workspaces;
using TaskFlow.Application.Jobs;
using TaskFlow.Application.Security;
using TaskFlow.SharedKernel.Mediator;
using TaskFlow.SharedKernel.Modules;

namespace TaskFlow.Application;

/// <summary>
/// Registers use cases, validators, the mediator and access control.
/// </summary>
public sealed class ApplicationStartup : IStartupApplication
{
    public int Priority => 100;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));
        services.Configure<CacheOptions>(configuration.GetSection(CacheOptions.SectionName));
        services.Configure<RetentionOptions>(configuration.GetSection(RetentionOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);

        services.AddMediator(typeof(ApplicationStartup).Assembly);
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddValidatorsFromAssembly(typeof(ApplicationStartup).Assembly, ServiceLifetime.Singleton, includeInternalTypes: true);

        services.AddScoped<IAccessControl, AccessControl>();
        services.AddScoped<TaskReader>();

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IWorkspaceService, WorkspaceService>();
        services.AddScoped<ITeamService, TeamService>();
        services.AddScoped<ILabelService, LabelService>();
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<ICommentService, CommentService>();
        services.AddScoped<IActivityService, ActivityService>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<INotificationSender, NotificationSender>();

        services.AddScoped<DueDateReminderJob>();
        services.AddScoped<DailyDigestJob>();
        services.AddScoped<CleanupJob>();
    }
}
