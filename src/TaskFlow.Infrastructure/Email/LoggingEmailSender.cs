using Microsoft.Extensions.Logging;
using TaskFlow.Application.Abstractions;

namespace TaskFlow.Infrastructure.Email;

/// <summary>
/// Writes outgoing mail to the log. Replace with an SMTP or provider implementation in production.
/// </summary>
internal sealed class LoggingEmailSender : IEmailSender
{
    private readonly ILogger<LoggingEmailSender> _logger;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Email to {To}: {Subject}", to, subject);
        _logger.LogDebug("Email body: {Body}", body);
        return Task.CompletedTask;
    }
}
