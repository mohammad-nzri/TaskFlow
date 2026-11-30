using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

/// <summary>
/// The test databases must never touch a real one, and must not outlive the test that created them.
/// </summary>
public sealed class IsolationTests : IntegrationTestBase
{
    public IsolationTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Each_test_uses_its_own_database()
    {
        SkipWhenPostgresIsUnavailable();
        await LoginAsync(Sara);

        var database = await Factory.DbAsync(db => db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync());

        database.Should().Be(Factory.DatabaseName);
        database.Should().StartWith(Postgres.RunPrefix);
        database.Should().NotBe("taskflow");
    }

    [SkippableFact]
    public async Task Disposing_a_factory_drops_its_database()
    {
        SkipWhenPostgresIsUnavailable();
        var factory = new ApiFactory(Postgres);
        using (var client = factory.CreateClient())
            (await client.GetAsync("/health/ready")).EnsureSuccessStatusCode();

        (await Postgres.ListDatabasesAsync(factory.DatabaseName)).Should().ContainSingle();

        await factory.DisposeAsync();

        (await Postgres.ListDatabasesAsync(factory.DatabaseName)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Data_written_in_one_test_database_is_not_visible_in_another()
    {
        SkipWhenPostgresIsUnavailable();
        await RegisterAsync("only-here@example.com");

        await using var other = new ApiFactory(Postgres);
        using var client = other.CreateClient();
        (await client.GetAsync("/health/ready")).EnsureSuccessStatusCode();

        (await other.DbAsync(db => db.Users.AnyAsync(u => u.Email == "only-here@example.com"))).Should().BeFalse();
    }
}
