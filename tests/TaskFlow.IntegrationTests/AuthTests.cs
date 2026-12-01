using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class AuthTests : IntegrationTestBase
{
    public AuthTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Register_signs_the_user_in()
    {
        SkipWhenPostgresIsUnavailable();

        var auth = await RegisterAsync("new.user@example.com");
        using var client = CreateClient(auth.AccessToken);

        var me = await GetAsync<UserResult>(client, "/api/auth/me");

        me.Email.Should().Be("new.user@example.com");
        me.IsSystemAdmin.Should().BeFalse();
    }

    [SkippableFact]
    public async Task Registering_the_same_email_twice_conflicts_regardless_of_case()
    {
        SkipWhenPostgresIsUnavailable();
        await RegisterAsync("dup@example.com");

        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = "DUP@example.com", password = "Passw0rd!", displayName = "Dup" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [SkippableFact]
    public async Task Weak_passwords_are_rejected_with_field_errors()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = "weak@example.com", password = "short", displayName = "Weak" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).Should().Be("validation_failed");
        (await response.Content.ReadAsStringAsync()).Should().Contain("Password");
    }

    [SkippableFact]
    public async Task Wrong_password_and_unknown_email_look_the_same()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var wrong = await client.PostAsJsonAsync("/api/auth/login", new { email = Sara, password = "nope-nope" });
        var unknown = await client.PostAsJsonAsync("/api/auth/login", new { email = "nobody@example.com", password = "nope-nope" });

        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unknown.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemCodeAsync(wrong)).Should().Be(await ProblemCodeAsync(unknown));
    }

    [SkippableFact]
    public async Task Repeated_failures_lock_the_account_even_for_the_right_password()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/api/auth/login", new { email = Lina, password = "wrong-password" });

        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = Lina, password = ApiFactory.DemoPassword });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemCodeAsync(response)).Should().Be("invalid_credentials");
    }

    [SkippableFact]
    public async Task A_locked_account_looks_the_same_as_an_unknown_one()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/api/auth/login", new { email = Lina, password = "wrong-password" });

        var locked = await client.PostAsJsonAsync("/api/auth/login", new { email = Lina, password = "wrong-password" });
        var unknown = await client.PostAsJsonAsync("/api/auth/login", new { email = "nobody@example.com", password = "wrong-password" });

        locked.StatusCode.Should().Be(unknown.StatusCode);
        (await locked.Content.ReadAsStringAsync()).Should().NotContain("lock", "the response must not reveal that the account exists");
        (await ProblemCodeAsync(locked)).Should().Be(await ProblemCodeAsync(unknown));
    }

    [SkippableFact]
    public async Task Refresh_rotates_the_token_pair()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Sara);
        using var client = CreateClient();

        var refreshed = await ReadAsync<AuthResult>(await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken }));

        refreshed.RefreshToken.Should().NotBe(login.RefreshToken);
        using var authed = CreateClient(refreshed.AccessToken);
        (await authed.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Reusing_a_refresh_token_revokes_the_whole_session()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Sara);
        using var client = CreateClient();

        var first = await ReadAsync<AuthResult>(await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken }));
        var replay = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken });
        var afterReplay = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = first.RefreshToken });

        replay.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemCodeAsync(replay)).Should().Be("refresh_token_reused");
        afterReplay.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a stolen token that was replayed must also kill the legitimate chain");
    }

    [SkippableFact]
    public async Task A_refresh_that_fails_to_save_the_new_token_leaves_the_old_one_usable()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Lina);
        using var client = CreateClient();

        // Make the insert of the replacement token fail after the old token was claimed.
        await Factory.DbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION fail_refresh_insert() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'simulated failure'; END $$;
                CREATE TRIGGER fail_refresh_insert BEFORE INSERT ON refresh_tokens
                FOR EACH ROW EXECUTE FUNCTION fail_refresh_insert();
                """);
            return 0;
        });

        var failed = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken });

        await Factory.DbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_refresh_insert ON refresh_tokens; DROP FUNCTION fail_refresh_insert();");
            return 0;
        });

        ((int)failed.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        var retry = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken });
        retry.StatusCode.Should().Be(HttpStatusCode.OK, "a failed rotation must not burn the token the client still holds");
    }

    [SkippableFact]
    public async Task Parallel_refreshes_with_one_token_produce_a_single_winner()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(David);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var client = CreateClient();
            return await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken });
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized).Should().Be(7);

        var userId = login.User.Id;
        var active = await Factory.DbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == userId && t.RevokedAt == null));
        active.Should().Be(0, "losing the race counts as reuse, so the whole family is revoked");
    }

    [SkippableFact]
    public async Task Logout_revokes_the_refresh_token()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Sara);
        using var client = CreateClient(login.AccessToken);

        (await client.PostAsJsonAsync("/api/auth/logout", new { refreshToken = login.RefreshToken })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = login.RefreshToken });

        refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Changing_the_password_invalidates_existing_access_tokens_immediately()
    {
        SkipWhenPostgresIsUnavailable();
        var other = await LoginAsync(Lina);
        var current = await LoginAsync(Lina);
        using var otherDevice = CreateClient(other.AccessToken);
        (await otherDevice.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var client = CreateClient(current.AccessToken);
        var change = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = ApiFactory.DemoPassword, newPassword = "N3w-Passw0rd!" });

        change.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await otherDevice.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = other.RefreshToken })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await LoginAsync(Lina, "N3w-Passw0rd!");
    }

    [SkippableFact]
    public async Task Logout_everywhere_invalidates_access_tokens()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(David);
        using var client = CreateClient(login.AccessToken);

        (await client.PostAsync("/api/auth/logout-all", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetAsync("/api/workspaces")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Deactivated_users_are_rejected_on_their_next_request()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Omid);
        using var client = CreateClient(login.AccessToken);
        (await client.GetAsync("/api/workspaces")).StatusCode.Should().Be(HttpStatusCode.OK);

        await Factory.DbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == Omid);
            user.Deactivate();
            return await db.SaveChangesAsync();
        });

        (await client.GetAsync("/api/workspaces")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var anonymous = CreateClient();
        (await anonymous.PostAsJsonAsync("/api/auth/login", new { email = Omid, password = ApiFactory.DemoPassword }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task The_jobs_dashboard_cookie_is_secure_outside_development()
    {
        SkipWhenPostgresIsUnavailable();
        var admin = await LoginAsync(ApiFactory.AdminEmail);
        using var client = CreateClient(admin.AccessToken);

        var response = await client.PostAsync("/api/auth/jobs-dashboard-session", null);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("tf_jobs=", StringComparison.Ordinal));
        cookie.Should().ContainEquivalentOf("secure", "a TLS-terminating proxy makes the request look like plain http");
        cookie.Should().ContainEquivalentOf("httponly");
    }

    [SkippableFact]
    public async Task System_admin_rights_are_checked_on_every_request()
    {
        SkipWhenPostgresIsUnavailable();
        var admin = await LoginAsync(ApiFactory.AdminEmail);
        using var client = CreateClient(admin.AccessToken);
        (await client.PostAsync("/api/auth/jobs-dashboard-session", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await Factory.DbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == ApiFactory.AdminEmail);
            user.RevokeSystemAdmin();
            return await db.SaveChangesAsync();
        });

        (await client.PostAsync("/api/auth/jobs-dashboard-session", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Only_system_admins_can_open_a_jobs_dashboard_session()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = await ClientForAsync(Sara);

        (await client.PostAsync("/api/auth/jobs-dashboard-session", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Tampered_tokens_are_rejected()
    {
        SkipWhenPostgresIsUnavailable();
        var login = await LoginAsync(Sara);
        var parts = login.AccessToken.Split('.');
        var tampered = $"{parts[0]}.{parts[1]}.{new string(parts[2].Reverse().ToArray())}";
        var unsigned = $"{Base64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{parts[1]}.";

        using var a = CreateClient(tampered);
        using var b = CreateClient(unsigned);

        (await a.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await b.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static string Base64Url(string value) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
