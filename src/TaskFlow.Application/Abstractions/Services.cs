using TaskFlow.Domain.Entities;

namespace TaskFlow.Application.Abstractions;

/// <summary>
/// The caller of the current request or job.
/// </summary>
public interface ICurrentUser
{
    Guid? UserId { get; }

    bool IsAuthenticated => UserId is not null;

    bool IsSystemAdmin { get; }

    string? IpAddress { get; }

    string? CorrelationId { get; }

    Guid RequireUserId() => UserId ?? throw new Domain.Exceptions.AuthenticationFailedException("unauthorized", "Sign in to continue.");
}

public interface IPasswordHasher
{
    string Hash(string password);

    bool Verify(string password, string hash);

    /// <summary>
    /// Spends the same time as <see cref="Verify"/> without a real hash. Used for unknown emails.
    /// </summary>
    void SimulateVerify(string password);

    /// <summary>
    /// True when the hash was made with a weaker work factor than the current one.
    /// </summary>
    bool NeedsRehash(string hash);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public interface ITokenService
{
    AccessToken CreateAccessToken(User user);

    /// <summary>
    /// A new random refresh token. Only its hash is stored.
    /// </summary>
    string CreateRefreshToken();

    string Hash(string token);
}

/// <summary>
/// Pushes events to connected clients. Implemented with SignalR in the API host.
/// </summary>
public interface IRealtimeNotifier
{
    Task ToUsersAsync(IEnumerable<Guid> userIds, string eventName, object payload, CancellationToken cancellationToken = default);

    Task ToProjectAsync(Guid projectId, string eventName, object payload, CancellationToken cancellationToken = default);

    Task ToWorkspaceAsync(Guid workspaceId, string eventName, object payload, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the user's open connections whose session is no longer valid.
    /// </summary>
    Task EndInvalidSessionsAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-checks access for connections that joined the workspace or one of its projects (only the
    /// given user's when <paramref name="userId"/> is set) and stops live updates they may no longer see.
    /// </summary>
    Task RefreshAccessAsync(Guid workspaceId, Guid? userId = null, CancellationToken cancellationToken = default);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default);
}
