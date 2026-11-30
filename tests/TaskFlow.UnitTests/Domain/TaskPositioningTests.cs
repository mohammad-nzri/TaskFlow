using TaskFlow.Domain.Boards;

namespace TaskFlow.UnitTests.Domain;

public class TaskPositioningTests
{
    [Fact]
    public void An_empty_column_starts_at_one_step()
    {
        TaskPositioning.Between(null, null).Should().Be(TaskPositioning.Step);
    }

    [Fact]
    public void Placing_at_the_ends_moves_one_step_out()
    {
        TaskPositioning.Between(null, 2048).Should().Be(1024);
        TaskPositioning.Between(2048, null).Should().Be(3072);
    }

    [Fact]
    public void Placing_between_two_cards_takes_the_midpoint()
    {
        TaskPositioning.Between(1024, 2048).Should().Be(1536);
    }

    [Fact]
    public void Repeated_inserts_in_the_same_gap_eventually_require_a_rebalance()
    {
        double before = 1024, after = 2048;
        var inserts = 0;
        while (!TaskPositioning.NeedsRebalance(before, after))
        {
            after = TaskPositioning.Between(before, after);
            inserts++;
        }

        inserts.Should().BeGreaterThan(20, "fractional positions leave room for many moves before renumbering");
    }

    [Fact]
    public void Sequence_spaces_cards_evenly()
    {
        TaskPositioning.Sequence(3).Should().Equal(1024, 2048, 3072);
    }
}
