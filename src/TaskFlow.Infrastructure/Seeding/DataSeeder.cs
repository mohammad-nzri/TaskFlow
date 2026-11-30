using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Domain.Boards;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Infrastructure.Persistence;

namespace TaskFlow.Infrastructure.Seeding;

/// <summary>
/// Fills an empty database with an administrator and, optionally, a demo workspace that shows every
/// feature: roles, teams, a private project, labels, checklists, comments and due dates.
/// </summary>
public sealed class DataSeeder
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly SeedOptions _options;
    private readonly ILogger<DataSeeder> _logger;

    public DataSeeder(AppDbContext db, IPasswordHasher hasher, TimeProvider clock, IOptions<SeedOptions> options, ILogger<DataSeeder> logger)
    {
        _db = db;
        _hasher = hasher;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (await _db.Users.AnyAsync(cancellationToken))
            return;

        User? admin = null;
        if (!string.IsNullOrWhiteSpace(_options.AdminEmail) && !string.IsNullOrWhiteSpace(_options.AdminPassword))
        {
            admin = new User(_options.AdminEmail, "Alex Morgan", _hasher.Hash(_options.AdminPassword));
            admin.GrantSystemAdmin();
            _db.Users.Add(admin);
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Created system administrator {Email}", admin.Email);
        }

        if (_options.SampleData)
            await SeedDemoAsync(admin, cancellationToken);
    }

    private async Task SeedDemoAsync(User? admin, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var password = _hasher.Hash(_options.DemoPassword);

        var owner = admin ?? new User("alex@taskflow.local", "Alex Morgan", password);
        var sara = new User("sara@taskflow.local", "Sara Ahmadi", password);
        var david = new User("david@taskflow.local", "David Chen", password);
        var lina = new User("lina@taskflow.local", "Lina Rossi", password);
        var omid = new User("omid@taskflow.local", "Omid Karimi", password);
        _db.Users.AddRange(new[] { owner, sara, david, lina, omid }.Where(u => u != admin));

        var workspace = new Workspace("Northwind Studio", "northwind-studio", owner.Id);
        workspace.Update("Northwind Studio", "Product design and engineering team.");
        _db.Workspaces.Add(workspace);
        _db.WorkspaceMembers.AddRange(
            new WorkspaceMember(workspace.Id, owner.Id, WorkspaceRole.Owner, now),
            new WorkspaceMember(workspace.Id, sara.Id, WorkspaceRole.Admin, now),
            new WorkspaceMember(workspace.Id, david.Id, WorkspaceRole.Member, now),
            new WorkspaceMember(workspace.Id, lina.Id, WorkspaceRole.Member, now),
            new WorkspaceMember(workspace.Id, omid.Id, WorkspaceRole.Viewer, now));

        var design = new Team(workspace.Id, "Design", "Product and visual design");
        var engineering = new Team(workspace.Id, "Engineering", "Web and mobile development");
        design.AddMember(sara.Id);
        design.AddMember(lina.Id);
        engineering.AddMember(david.Id);
        engineering.AddMember(omid.Id);
        _db.Teams.AddRange(design, engineering);

        var labels = new Dictionary<string, Label>
        {
            ["Design"] = new(workspace.Id, "Design", "#EC4899"),
            ["Frontend"] = new(workspace.Id, "Frontend", "#3B82F6"),
            ["Backend"] = new(workspace.Id, "Backend", "#10B981"),
            ["Bug"] = new(workspace.Id, "Bug", "#EF4444"),
            ["Research"] = new(workspace.Id, "Research", "#F59E0B"),
            ["Marketing"] = new(workspace.Id, "Marketing", "#8B5CF6")
        };
        _db.Labels.AddRange(labels.Values);

        var web = new Project(workspace.Id, "Website Redesign", "WEB", "New marketing site and customer dashboard.", "#6366F1", ProjectVisibility.Workspace, owner.Id);
        var mobile = new Project(workspace.Id, "Mobile App", "MOB", "iOS and Android client.", "#14B8A6", ProjectVisibility.Private, owner.Id);
        _db.Projects.AddRange(web, mobile);
        _db.ProjectMembers.AddRange(
            new ProjectMember(workspace.Id, web.Id, owner.Id, ProjectRole.Manager),
            new ProjectMember(workspace.Id, mobile.Id, owner.Id, ProjectRole.Manager));
        _db.ProjectTeams.Add(new ProjectTeam(workspace.Id, mobile.Id, engineering.Id, ProjectRole.Editor));

        var webColumns = BoardColumn.Defaults(workspace.Id, web.Id).ToList();
        var mobileColumns = BoardColumn.Defaults(workspace.Id, mobile.Id).ToList();
        _db.BoardColumns.AddRange(webColumns);
        _db.BoardColumns.AddRange(mobileColumns);

        await _db.SaveChangesAsync(cancellationToken);

        var webTasks = new (int Column, string Title, TaskPriority Priority, int? DueInDays, User? Assignee, string[] Labels, string[] Checklist)[]
        {
            (0, "Collect feedback on the pricing page", TaskPriority.Medium, 6, sara, ["Research"], ["Interview five customers", "Summarise findings"]),
            (0, "Write copy for the onboarding emails", TaskPriority.Low, 10, lina, ["Marketing"], []),
            (0, "Add dark mode tokens to the design system", TaskPriority.Medium, null, null, ["Design", "Frontend"], []),
            (0, "Fix broken links in the footer", TaskPriority.High, 1, david, ["Bug", "Frontend"], []),
            (1, "Dashboard: task statistics widgets", TaskPriority.High, 3, david, ["Frontend"], ["Chart component", "Empty states", "Loading skeletons"]),
            (1, "Landing page hero illustration", TaskPriority.Medium, 2, lina, ["Design"], ["Sketches", "Final vector"]),
            (1, "Cache project lists on the API", TaskPriority.Urgent, 0, david, ["Backend"], []),
            (2, "Accessibility review of the sign-up flow", TaskPriority.High, -1, sara, ["Design", "Research"], ["Keyboard navigation", "Contrast check"]),
            (2, "Kanban drag and drop", TaskPriority.Medium, 4, david, ["Frontend"], []),
            (3, "Set up analytics events", TaskPriority.Low, -5, david, ["Backend"], []),
            (3, "Moodboard for the new brand", TaskPriority.Medium, -8, lina, ["Design"], ["Collect references", "Present to team"])
        };

        var mobileTasks = new (int Column, string Title, TaskPriority Priority, int? DueInDays, User? Assignee, string[] Labels, string[] Checklist)[]
        {
            (0, "Push notification permissions screen", TaskPriority.Medium, 7, omid, ["Frontend"], []),
            (1, "Offline sync for task lists", TaskPriority.Urgent, 2, david, ["Backend"], ["Conflict rules", "Retry queue"]),
            (3, "App icon variants", TaskPriority.Low, -3, sara, ["Design"], [])
        };

        var created = new List<TaskItem>();
        created.AddRange(await AddTasksAsync(web, webColumns, webTasks, owner, labels, now, cancellationToken));
        created.AddRange(await AddTasksAsync(mobile, mobileColumns, mobileTasks, owner, labels, now, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);

        var comments = new (int Task, User Author, string Body)[]
        {
            (4, sara, "Can we show overdue tasks in red in the summary widget?"),
            (4, david, "Yes, I will reuse the priority colours from the board."),
            (6, owner, "This is blocking the release, please pick it up first."),
            (7, lina, "Contrast on the secondary button is 3.9:1, needs to be 4.5:1."),
            (5, owner, "Love the direction, let's keep the colours light.")
        };

        foreach (var (index, author, body) in comments)
        {
            var task = created[index];
            _db.Comments.Add(new Comment(workspace.Id, task.ProjectId, task.Id, author.Id, body, now));
            task.IncrementCommentCount();
            _db.Activities.Add(new ActivityEntry(workspace.Id, task.ProjectId, task.Id, author.Id, ActivityType.CommentAdded, now,
                new Dictionary<string, string?> { ["excerpt"] = body }));
        }

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded demo workspace {Workspace} with {Count} tasks", workspace.Name, created.Count);
    }

    private async Task<List<TaskItem>> AddTasksAsync(
        Project project,
        IReadOnlyList<BoardColumn> columns,
        IEnumerable<(int Column, string Title, TaskPriority Priority, int? DueInDays, User? Assignee, string[] Labels, string[] Checklist)> specs,
        User reporter,
        IReadOnlyDictionary<string, Label> labels,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var result = new List<TaskItem>();
        var perColumn = new Dictionary<int, int>();

        foreach (var spec in specs)
        {
            var column = columns[spec.Column];
            perColumn[spec.Column] = perColumn.GetValueOrDefault(spec.Column) + 1;

            var number = await _db.NextTaskNumberAsync(project.Id, cancellationToken);
            var due = spec.DueInDays is { } days ? now.Date.AddDays(days).AddHours(17) : (DateTime?)null;
            var task = new TaskItem(project.WorkspaceId, project.Id, column.Id, number, spec.Title, null, spec.Priority,
                due is null ? null : new DateTimeOffset(due.Value, TimeSpan.Zero), reporter.Id, perColumn[spec.Column] * TaskPositioning.Step);

            task.SyncCompletion(column.Category, now);
            task.SetLabels(spec.Labels.Select(name => labels[name].Id).ToList());
            if (spec.Assignee is not null)
                task.AssignTo(spec.Assignee.Id, reporter.Id);

            for (var i = 0; i < spec.Checklist.Length; i++)
            {
                var item = task.AddChecklistItem(spec.Checklist[i]);
                if (i == 0 && column.Category != ColumnCategory.Todo)
                    item.Update(item.Text, true);
            }

            _db.Tasks.Add(task);
            _db.Activities.Add(new ActivityEntry(project.WorkspaceId, project.Id, task.Id, reporter.Id, ActivityType.TaskCreated, now,
                new Dictionary<string, string?> { ["title"] = task.Title, ["column"] = column.Name }));
            result.Add(task);
        }

        return result;
    }
}
