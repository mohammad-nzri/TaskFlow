namespace TaskFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Without a database the integration tests are skipped, which is convenient locally but would let CI
/// pass without running them. With <c>TASKFLOW_REQUIRE_DB</c> set a missing database fails the run.
/// </summary>
public sealed class PostgresRequirementTests
{
    [Fact]
    public void A_missing_database_skips_the_test_by_default()
    {
        var act = () => PostgresFixture.EnsureAvailable(isAvailable: false, "no server", required: false);

        act.Should().Throw<SkipException>().WithMessage("*no server*");
    }

    [Fact]
    public void A_missing_database_fails_the_test_when_one_is_required()
    {
        var act = () => PostgresFixture.EnsureAvailable(isAvailable: false, "no server", required: true);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{PostgresFixture.RequireVariable}*no server*");
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    public void The_requirement_is_read_from_the_environment_value(string? value, bool expected) =>
        PostgresFixture.IsRequired(value).Should().Be(expected);
}
