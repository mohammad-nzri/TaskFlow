using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TaskFlow.Domain.Entities;
using TaskFlow.Infrastructure.Identity;

namespace TaskFlow.UnitTests.Infrastructure;

public class IdentityTests
{
    private static readonly JwtOptions Options = new()
    {
        Issuer = "TaskFlow",
        Audience = "TaskFlow.Clients",
        SigningKey = "unit-test-signing-key-0123456789abcdef",
        AccessTokenMinutes = 15
    };

    private static JwtTokenService CreateService(TimeProvider? clock = null) =>
        new(Microsoft.Extensions.Options.Options.Create(Options), clock ?? TimeProvider.System);

    [Fact]
    public void Access_token_carries_identity_and_security_stamp()
    {
        var user = new User("sara@example.com", "Sara Ahmadi", "hash");

        var token = CreateService().CreateAccessToken(user);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token.Token);

        jwt.Header.Alg.Should().Be("HS256");
        jwt.Subject.Should().Be(user.Id.ToString());
        jwt.Claims.Should().Contain(c => c.Type == JwtTokenService.SecurityStampClaim && c.Value == user.SecurityStamp);
        jwt.Claims.Should().NotContain(c => c.Value == JwtTokenService.SystemAdminRole);
        jwt.Issuer.Should().Be("TaskFlow");
    }

    [Fact]
    public void Workspace_roles_are_not_put_in_the_token()
    {
        var user = new User("admin@example.com", "Admin", "hash");
        user.GrantSystemAdmin();

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(CreateService().CreateAccessToken(user).Token);

        jwt.Claims.Where(c => c.Type is "role" or System.Security.Claims.ClaimTypes.Role)
            .Select(c => c.Value).Should().Equal(JwtTokenService.SystemAdminRole);
    }

    [Fact]
    public void Access_token_expiry_follows_the_configured_lifetime()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

        var token = CreateService(clock).CreateAccessToken(new User("a@example.com", "A", "hash"));

        token.ExpiresAt.Should().Be(clock.GetUtcNow().AddMinutes(15));
    }

    [Fact]
    public void Refresh_tokens_are_random_and_stored_as_a_hash()
    {
        var service = CreateService();
        var first = service.CreateRefreshToken();
        var second = service.CreateRefreshToken();

        first.Should().NotBe(second);
        first.Length.Should().BeGreaterThanOrEqualTo(60);
        service.Hash(first).Should().Be(service.Hash(first)).And.NotBe(first).And.HaveLength(64);
    }

    [Fact]
    public void Short_signing_keys_are_rejected()
    {
        var act = () => JwtTokenService.CreateSigningKey("too-short");
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Password_hashes_verify_and_differ_per_call()
    {
        var hasher = new BCryptPasswordHasher(4);

        var first = hasher.Hash("Passw0rd!");
        var second = hasher.Hash("Passw0rd!");

        first.Should().NotBe(second);
        hasher.Verify("Passw0rd!", first).Should().BeTrue();
        hasher.Verify("wrong", first).Should().BeFalse();
    }

    [Fact]
    public void Malformed_hashes_fail_verification_instead_of_throwing()
    {
        new BCryptPasswordHasher(4).Verify("Passw0rd!", "not-a-bcrypt-hash").Should().BeFalse();
    }

    [Fact]
    public void Hashes_with_a_lower_work_factor_need_a_rehash()
    {
        var weak = new BCryptPasswordHasher(4).Hash("Passw0rd!");

        new BCryptPasswordHasher(5).NeedsRehash(weak).Should().BeTrue();
        new BCryptPasswordHasher(4).NeedsRehash(weak).Should().BeFalse();
    }
}

public class DevelopmentSigningKeyTests
{
    [Fact]
    public void A_missing_key_is_generated_when_allowed_and_stays_the_same_for_the_process()
    {
        var first = new JwtOptions { GenerateKeyIfMissing = true };
        var second = new JwtOptions { GenerateKeyIfMissing = true };

        first.ApplyGeneratedKeyIfMissing();
        second.ApplyGeneratedKeyIfMissing();

        first.SigningKey.Length.Should().BeGreaterThanOrEqualTo(32);
        second.SigningKey.Should().Be(first.SigningKey);
    }

    [Fact]
    public void A_configured_key_is_never_replaced()
    {
        var options = new JwtOptions { GenerateKeyIfMissing = true, SigningKey = "configured-signing-key-0123456789abcdef" };

        options.ApplyGeneratedKeyIfMissing();

        options.SigningKey.Should().Be("configured-signing-key-0123456789abcdef");
    }

    [Fact]
    public void Without_permission_a_missing_key_stays_missing_so_start_up_fails()
    {
        var options = new JwtOptions();

        options.ApplyGeneratedKeyIfMissing();

        options.SigningKey.Should().BeEmpty();
    }
}
