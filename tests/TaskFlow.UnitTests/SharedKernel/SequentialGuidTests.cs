using TaskFlow.SharedKernel.Ids;

namespace TaskFlow.UnitTests.SharedKernel;

public class SequentialGuidTests
{
    [Fact]
    public void Ids_sort_by_creation_time()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var ids = Enumerable.Range(0, 100).Select(i => SequentialGuid.NewGuid(start.AddMilliseconds(i * 5))).ToList();

        ids.Select(id => id.ToString()).Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public void Ids_carry_the_version_7_marker_and_are_unique()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => SequentialGuid.NewGuid()).ToList();

        ids.Should().OnlyHaveUniqueItems();
        ids.Should().OnlyContain(id => id.ToString()[14] == '7');
    }
}
