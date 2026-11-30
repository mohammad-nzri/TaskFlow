namespace TaskFlow.Infrastructure.Seeding;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>
    /// Creates the demo workspace, users, projects and tasks on an empty database.
    /// </summary>
    public bool SampleData { get; set; }

    /// <summary>
    /// System administrator created on an empty database. Leave empty to skip.
    /// </summary>
    public string AdminEmail { get; set; } = string.Empty;

    public string AdminPassword { get; set; } = string.Empty;

    /// <summary>
    /// Password of the demo users. Only used together with <see cref="SampleData"/>.
    /// </summary>
    public string DemoPassword { get; set; } = "Demo123!";
}
