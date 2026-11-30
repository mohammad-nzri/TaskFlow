using TaskFlow.Domain.Entities;

namespace TaskFlow.UnitTests.Domain;

public class UserTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Email_is_normalised()
    {
        new User("  Sara@Example.COM ", "Sara", "hash").Email.Should().Be("sara@example.com");
    }

    [Fact]
    public void Too_many_failed_logins_lock_the_account_for_a_while()
    {
        var user = new User("sara@example.com", "Sara", "hash");

        for (var i = 0; i < 3; i++)
            user.RecordFailedLogin(Now, maxAttempts: 3, lockout: TimeSpan.FromMinutes(15));

        user.IsLockedOut(Now.AddMinutes(1)).Should().BeTrue();
        user.IsLockedOut(Now.AddMinutes(16)).Should().BeFalse();
    }

    [Fact]
    public void A_successful_login_resets_the_failure_counter()
    {
        var user = new User("sara@example.com", "Sara", "hash");
        user.RecordFailedLogin(Now, 3, TimeSpan.FromMinutes(15));
        user.RecordFailedLogin(Now, 3, TimeSpan.FromMinutes(15));

        user.RecordSuccessfulLogin(Now);
        user.RecordFailedLogin(Now, 3, TimeSpan.FromMinutes(15));

        user.IsLockedOut(Now).Should().BeFalse();
    }

    [Fact]
    public void Password_change_and_deactivation_rotate_the_security_stamp()
    {
        var user = new User("sara@example.com", "Sara", "hash");
        var initial = user.SecurityStamp;

        user.ChangePassword("new-hash");
        var afterPassword = user.SecurityStamp;
        user.Deactivate();

        afterPassword.Should().NotBe(initial);
        user.SecurityStamp.Should().NotBe(afterPassword);
        user.IsActive.Should().BeFalse();
    }
}
