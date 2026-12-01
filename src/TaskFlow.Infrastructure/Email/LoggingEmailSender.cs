using Microsoft.Extensions.Logging;
using TaskFlow.Application.Abstractions;

namespace TaskFlow.Infrastructure.Email;

/// <summary>
/// Writes outgoing mail to the log. Replace with an SMTP or provider implementation in production.
/// </summary>
/// <remarks>
/// Only the recipient and subject are logged. Bodies can carry one-time secrets (invitation tokens), and
/// logs are kept far longer and read by more people than those secrets should be.
/// </remarks>
internal sealed class LoggingEmailSender : IEmailSender
{
    private readonly ILogger<LoggingEmailSender> _logger;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Email to {To}: {Subject} (body of {Length} characters not logged)", to, subject, body.Length);
        return Task.CompletedTask;
    }
}
