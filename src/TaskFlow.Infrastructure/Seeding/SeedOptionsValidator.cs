using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace TaskFlow.Infrastructure.Seeding;

/// <summary>
/// Keeps demo data and published passwords out of Production. The demo users share a password that is
/// printed in the README, so <see cref="SeedOptions.SampleData"/> is refused there, and the seeded
/// administrator needs a password that is not one of the documented defaults.
/// </summary>
internal sealed class SeedOptionsValidator : IValidateOptions<SeedOptions>
{
    public const int MinimumAdminPasswordLength = 12;

    private static readonly string[] KnownPasswords = ["Admin123!", "Demo123!", "Customer123!"];

    private readonly IHostEnvironment _environment;

    public SeedOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, SeedOptions options)
    {
        if (!_environment.IsProduction())
            return ValidateOptionsResult.Success;

        var failures = new List<string>();

        if (options.SampleData)
            failures.Add("Seed:SampleData creates demo users with a published password and is not allowed in Production.");

        if (!string.IsNullOrWhiteSpace(options.AdminEmail))
        {
            var password = options.AdminPassword ?? string.Empty;
            if (password.Length < MinimumAdminPasswordLength)
                failures.Add($"Seed:AdminPassword must be at least {MinimumAdminPasswordLength} characters long in Production.");
            else if (KnownPasswords.Any(known => string.Equals(known, password, StringComparison.OrdinalIgnoreCase)))
                failures.Add("Seed:AdminPassword is a documented demo password and cannot be used in Production.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
