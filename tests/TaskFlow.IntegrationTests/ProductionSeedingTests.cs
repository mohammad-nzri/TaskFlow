using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

/// <summary>
/// Demo accounts use passwords that are published in the README, so they must never exist in Production.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ProductionSeedingTests
{
    private const string StrongAdminPassword = "Prod-Admin-Passw0rd-2026";

    private static readonly string[] DemoEmails =
    [
        "alex@taskflow.local", IntegrationTestBase.Sara, IntegrationTestBase.David,
        IntegrationTestBase.Lina, IntegrationTestBase.Omid
    ];

    private readonly PostgresFixture _postgres;

    public ProductionSeedingTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [SkippableFact]
    public async Task Production_seeds_only_the_configured_admin_and_demo_passwords_do_not_work()
    {
        _postgres.EnsureAvailable();
        await using var factory = Production(new()
        {
            ["Seed:SampleData"] = "false",
            ["Seed:AdminPassword"] = StrongAdminPassword
        });
        using var client = factory.CreateClient();

        var emails = await factory.DbAsync(db => db.Users.Select(u => u.Email).ToListAsync());
        emails.Should().Equal(ApiFactory.AdminEmail);

        foreach (var email in DemoEmails)
            (await LoginAsync(client, email, ApiFactory.DemoPassword)).Should().Be(HttpStatusCode.Unauthorized, email);
        (await LoginAsync(client, ApiFactory.AdminEmail, ApiFactory.AdminPassword)).Should().Be(HttpStatusCode.Unauthorized);
        (await LoginAsync(client, ApiFactory.AdminEmail, StrongAdminPassword)).Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Production_refuses_to_start_with_sample_data_enabled()
    {
        _postgres.EnsureAvailable();
        await using var factory = Production(new()
        {
            ["Seed:SampleData"] = "true",
            ["Seed:AdminPassword"] = StrongAdminPassword
        });

        var start = () => factory.CreateClient();

        start.Should().Throw<Exception>().Where(e => e.ToString().Contains("Seed:SampleData"));
        (await UserCountAsync(factory)).Should().Be(0);
    }

    [SkippableTheory]
    [InlineData("Admin123!")]
    [InlineData("Demo123!")]
    [InlineData("short")]
    [InlineData("")]
    public async Task Production_refuses_to_start_with_a_known_or_weak_admin_password(string password)
    {
        _postgres.EnsureAvailable();
        await using var factory = Production(new()
        {
            ["Seed:SampleData"] = "false",
            ["Seed:AdminPassword"] = password
        });

        var start = () => factory.CreateClient();

        start.Should().Throw<Exception>().Where(e => e.ToString().Contains("Seed:AdminPassword"));
        (await UserCountAsync(factory)).Should().Be(0);
    }

    private ApiFactory Production(Dictionary<string, string?> settings) =>
        new(_postgres, settings, environment: "Production");

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email, string password)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        return response.StatusCode;
    }

    private async Task<int> UserCountAsync(ApiFactory factory)
    {
        await using var connection = new Npgsql.NpgsqlConnection(factory.ConnectionString);
        try
        {
            await connection.OpenAsync();
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == "3D000")
        {
            return 0; // the database was never created
        }

        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT CASE WHEN to_regclass('users') IS NULL THEN 0 ELSE (SELECT count(*) FROM users)::int END", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
