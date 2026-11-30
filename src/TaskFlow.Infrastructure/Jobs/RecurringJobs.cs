using Hangfire;
using TaskFlow.Application.Jobs;

namespace TaskFlow.Infrastructure.Jobs;

/// <summary>
/// Hangfire entry points. They only add retry and overlap rules; the work itself lives in the
/// application layer and does not know about Hangfire.
/// </summary>
public sealed class RecurringJobs
{
    public const string DueDateReminders = "due-date-reminders";
    public const string DailyDigest = "daily-digest";
    public const string Cleanup = "cleanup";

    private readonly DueDateReminderJob _reminders;
    private readonly DailyDigestJob _digest;
    private readonly CleanupJob _cleanup;

    public RecurringJobs(DueDateReminderJob reminders, DailyDigestJob digest, CleanupJob cleanup)
    {
        _reminders = reminders;
        _digest = digest;
        _cleanup = cleanup;
    }

    [AutomaticRetry(Attempts = 2)]
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public Task SendDueDateRemindersAsync(CancellationToken cancellationToken) => _reminders.RunAsync(cancellationToken);

    [AutomaticRetry(Attempts = 1)]
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public Task SendDailyDigestAsync(CancellationToken cancellationToken) => _digest.RunAsync(cancellationToken);

    [AutomaticRetry(Attempts = 3)]
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public Task CleanupAsync(CancellationToken cancellationToken) => _cleanup.RunAsync(cancellationToken);
}
