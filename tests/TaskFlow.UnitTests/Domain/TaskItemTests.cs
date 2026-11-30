using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.UnitTests.Domain;

public class TaskItemTests
{
    private static readonly Guid Workspace = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static readonly List<BoardColumn> Columns = BoardColumn.Defaults(Workspace, Project).ToList();

    private static TaskItem NewTask() =>
        new(Workspace, Project, Columns[0].Id, 1, "Write tests", null, TaskPriority.Medium, null, Actor, 1024);

    [Fact]
    public void Update_reports_only_the_fields_that_changed()
    {
        var task = NewTask();

        var changed = task.Update("Write tests", "  Cover the board  ", TaskPriority.High, null, Actor);

        changed.Should().BeEquivalentTo("Description", "Priority");
        task.Description.Should().Be("Cover the board");
        task.DomainEvents.OfType<TaskUpdatedEvent>().Should().ContainSingle();
    }

    [Fact]
    public void Update_without_changes_raises_no_event()
    {
        var task = NewTask();

        task.Update(" Write tests ", " ", TaskPriority.Medium, null, Actor).Should().BeEmpty();

        task.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Changing_the_due_date_resets_the_reminder()
    {
        var task = NewTask();
        task.MarkReminderSent(Now);

        task.Update(task.Title, null, task.Priority, Now.AddDays(2), Actor);

        task.ReminderSentAt.Should().BeNull();
    }

    [Fact]
    public void Moving_to_done_completes_the_task_and_moving_back_reopens_it()
    {
        var task = NewTask();

        task.MoveTo(Columns[3], 1024, Actor, Now);
        task.CompletedAt.Should().Be(Now);

        task.MoveTo(Columns[1], 1024, Actor, Now.AddHours(1));
        task.CompletedAt.Should().BeNull();
        task.DomainEvents.OfType<TaskMovedEvent>().Should().HaveCount(2);
    }

    [Fact]
    public void A_task_cannot_move_to_another_projects_column()
    {
        var task = NewTask();
        var foreign = new BoardColumn(Workspace, Guid.NewGuid(), "Todo", ColumnCategory.Todo, 0);

        var act = () => task.MoveTo(foreign, 1024, Actor, Now);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("invalid_column");
    }

    [Fact]
    public void Assigning_the_same_person_twice_is_a_no_op()
    {
        var task = NewTask();
        var assignee = Guid.NewGuid();

        task.AssignTo(assignee, Actor).Should().BeTrue();
        task.AssignTo(assignee, Actor).Should().BeFalse();
        task.DomainEvents.OfType<TaskAssignedEvent>().Should().ContainSingle();
    }

    [Fact]
    public void SetLabels_adds_and_removes_the_difference()
    {
        var task = NewTask();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();

        task.SetLabels([a, b]).Should().BeTrue();
        task.SetLabels([b, c]).Should().BeTrue();
        task.SetLabels([c, b]).Should().BeFalse();

        task.Labels.Select(l => l.LabelId).Should().BeEquivalentTo([b, c]);
    }

    [Fact]
    public void The_checklist_has_a_limit()
    {
        var task = NewTask();
        for (var i = 0; i < TaskItem.MaxChecklistItems; i++)
            task.AddChecklistItem($"Item {i}");

        var act = () => task.AddChecklistItem("One too many");

        act.Should().Throw<DomainException>().Which.Code.Should().Be("checklist_full");
        task.Checklist.Select(c => c.Position).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void Comment_count_never_goes_negative()
    {
        var task = NewTask();
        task.DecrementCommentCount();
        task.CommentCount.Should().Be(0);
    }

    [Fact]
    public void Display_key_combines_project_key_and_number()
    {
        NewTask().DisplayKey("WEB").Should().Be("WEB-1");
    }
}
