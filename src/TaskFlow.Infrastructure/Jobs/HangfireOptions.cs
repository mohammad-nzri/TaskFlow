namespace TaskFlow.Infrastructure.Jobs;

public sealed class HangfireOptions
{
    public const string SectionName = "Hangfire";

    /// <summary>
    /// Turns Hangfire off entirely (storage, server and dashboard). Integration tests run the jobs directly.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether this instance processes jobs. Run the API with <c>false</c> and a separate worker with
    /// <c>true</c> to scale them independently.
    /// </summary>
    public bool ServerEnabled { get; set; } = true;

    public int WorkerCount { get; set; } = 2;

    public string DueDateRemindersCron { get; set; } = "*/15 * * * *";

    public string DailyDigestCron { get; set; } = "0 6 * * *";

    public string CleanupCron { get; set; } = "30 3 * * *";

    public string DashboardPath { get; set; } = "/hangfire";
}
