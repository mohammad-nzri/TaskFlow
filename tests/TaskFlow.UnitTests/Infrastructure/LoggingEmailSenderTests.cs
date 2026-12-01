using Microsoft.Extensions.Logging;
using TaskFlow.Infrastructure.Email;

namespace TaskFlow.UnitTests.Infrastructure;

public class LoggingEmailSenderTests
{
    [Fact]
    public async Task The_body_is_never_written_to_the_log()
    {
        var logger = new CapturingLogger();
        var sender = new LoggingEmailSender(logger);

        await sender.SendAsync("lina@example.com", "You are invited to Acme", "Accept with this token: secret-invite-token-123");

        logger.Messages.Should().NotBeEmpty();
        logger.Messages.Should().NotContain(m => m.Contains("secret-invite-token-123", StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger<LoggingEmailSender>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
