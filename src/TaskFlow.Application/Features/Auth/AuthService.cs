using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Common;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.Application.Features.Auth;

public interface IAuthService
{
    Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);

    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

    Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default);

    Task LogoutAsync(RefreshRequest request, CancellationToken cancellationToken = default);

    Task RevokeAllSessionsAsync(CancellationToken cancellationToken = default);

    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);

    Task<UserDto> GetCurrentAsync(CancellationToken cancellationToken = default);
}

internal sealed class AuthService : IAuthService
{
    // One message for unknown emails, wrong passwords and locked accounts, so a response never tells
    // whether an account exists.
    private const string InvalidCredentials = "Sign-in failed. Check your email and password, or try again later.";

    private readonly IAppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly ITokenService _tokens;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _clock;
    private readonly SecurityOptions _options;
    private readonly ILogger<AuthService> _logger;
    private readonly IValidator<RegisterRequest> _registerValidator;
    private readonly IValidator<LoginRequest> _loginValidator;
    private readonly IValidator<RefreshRequest> _refreshValidator;
    private readonly IValidator<ChangePasswordRequest> _changePasswordValidator;

    public AuthService(
        IAppDbContext db,
        IPasswordHasher hasher,
        ITokenService tokens,
        ICurrentUser currentUser,
        TimeProvider clock,
        IOptions<SecurityOptions> options,
        ILogger<AuthService> logger,
        IValidator<RegisterRequest> registerValidator,
        IValidator<LoginRequest> loginValidator,
        IValidator<RefreshRequest> refreshValidator,
        IValidator<ChangePasswordRequest> changePasswordValidator)
    {
        _db = db;
        _hasher = hasher;
        _tokens = tokens;
        _currentUser = currentUser;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        _registerValidator = registerValidator;
        _loginValidator = loginValidator;
        _refreshValidator = refreshValidator;
        _changePasswordValidator = changePasswordValidator;
    }

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        await _registerValidator.EnsureValidAsync(request, cancellationToken);

        if (!_options.AllowRegistration)
            throw new ForbiddenException("Registration is closed. Ask a workspace admin for an invitation.");

        var email = User.NormalizeEmail(request.Email);
        if (await _db.Users.AnyAsync(u => u.Email == email, cancellationToken))
            throw new ConflictException("email_taken", "An account with this email already exists.");

        var user = new User(email, request.DisplayName, _hasher.Hash(request.Password));
        _db.Users.Add(user);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("ix_users_email", StringComparison.Ordinal) == true)
        {
            throw new ConflictException("email_taken", "An account with this email already exists.");
        }

        _logger.LogInformation("User {UserId} registered", user.Id);
        return await IssueAsync(user, Guid.NewGuid(), cancellationToken);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        await _loginValidator.EnsureValidAsync(request, cancellationToken);

        var now = _clock.GetUtcNow();
        var email = User.NormalizeEmail(request.Email);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (user is null)
        {
            // Same work as a real check, so response times do not reveal which emails exist.
            _hasher.SimulateVerify(request.Password);
            throw new AuthenticationFailedException("invalid_credentials", InvalidCredentials);
        }

        // The hash is checked even for a locked account: same work, same answer as any other failure.
        var passwordMatches = _hasher.Verify(request.Password, user.PasswordHash);

        if (user.IsLockedOut(now))
            throw new AuthenticationFailedException("invalid_credentials", InvalidCredentials);

        if (!passwordMatches)
        {
            user.RecordFailedLogin(now, _options.MaxFailedLogins, TimeSpan.FromMinutes(_options.LockoutMinutes));
            await _db.SaveChangesAsync(cancellationToken);
            throw new AuthenticationFailedException("invalid_credentials", InvalidCredentials);
        }

        if (!user.IsActive)
            throw new AuthenticationFailedException("account_disabled", "This account has been disabled.");

        if (_hasher.NeedsRehash(user.PasswordHash))
            user.UpgradePasswordHash(_hasher.Hash(request.Password));

        user.RecordSuccessfulLogin(now);
        await _db.SaveChangesAsync(cancellationToken);

        return await IssueAsync(user, Guid.NewGuid(), cancellationToken);
    }

    public async Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default)
    {
        await _refreshValidator.EnsureValidAsync(request, cancellationToken);

        var now = _clock.GetUtcNow();
        var hash = _tokens.Hash(request.RefreshToken);
        var stored = await _db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken)
            ?? throw new AuthenticationFailedException("invalid_refresh_token", "The refresh token is not valid.");

        if (stored.RevokedAt is not null)
        {
            await RevokeFamilyAsync(stored.FamilyId, "reuse_detected", now, cancellationToken);
            _logger.LogWarning("Refresh token reuse detected for user {UserId}; family {FamilyId} revoked", stored.UserId, stored.FamilyId);
            throw new AuthenticationFailedException("refresh_token_reused", "This refresh token was already used. Sign in again.");
        }

        if (stored.ExpiresAt <= now)
            throw new AuthenticationFailedException("refresh_token_expired", "The refresh token has expired. Sign in again.");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == stored.UserId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            await RevokeFamilyAsync(stored.FamilyId, "account_disabled", now, cancellationToken);
            throw new AuthenticationFailedException("account_disabled", "This account has been disabled.");
        }

        var next = NewRefreshToken(user.Id, stored.FamilyId, now, out var rawToken);

        // Claim the old token with a filter on it still being active. When two requests race with the same
        // token, only one update matches; the other is treated exactly like a replayed token. The claim and
        // the new token are saved in one transaction, so a failed save leaves the old token usable.
        var claimed = await _db.InTransactionAsync(async ct =>
        {
            var rows = await _db.RefreshTokens
                .Where(t => t.Id == stored.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RevokedAt, now)
                    .SetProperty(t => t.RevokedReason, "rotated")
                    .SetProperty(t => t.ReplacedById, next.Id), ct);
            if (rows == 0)
                return false;

            _db.RefreshTokens.Add(next);
            await _db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);

        if (!claimed)
        {
            await RevokeFamilyAsync(stored.FamilyId, "reuse_detected", now, cancellationToken);
            _logger.LogWarning("Parallel refresh with the same token for user {UserId}; family {FamilyId} revoked", user.Id, stored.FamilyId);
            throw new AuthenticationFailedException("refresh_token_reused", "This refresh token was already used. Sign in again.");
        }

        return Response(user, rawToken, next.ExpiresAt);
    }

    public async Task LogoutAsync(RefreshRequest request, CancellationToken cancellationToken = default)
    {
        await _refreshValidator.EnsureValidAsync(request, cancellationToken);

        var hash = _tokens.Hash(request.RefreshToken);
        var userId = _currentUser.RequireUserId();
        var now = _clock.GetUtcNow();

        await _db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, "logout"), cancellationToken);
    }

    public async Task RevokeAllSessionsAsync(CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);

        await RevokeAllForUserAsync(user.Id, "revoked_by_user", cancellationToken);
        user.RotateSecurityStamp();
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        await _changePasswordValidator.EnsureValidAsync(request, cancellationToken);

        var userId = _currentUser.RequireUserId();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);

        if (!_hasher.Verify(request.CurrentPassword, user.PasswordHash))
            throw new AuthenticationFailedException("invalid_credentials", "The current password is incorrect.");

        user.ChangePassword(_hasher.Hash(request.NewPassword));
        await RevokeAllForUserAsync(user.Id, "password_changed", cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<UserDto> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);
        return user.ToDto();
    }

    private async Task<AuthResponse> IssueAsync(User user, Guid familyId, CancellationToken cancellationToken)
    {
        var refresh = NewRefreshToken(user.Id, familyId, _clock.GetUtcNow(), out var rawToken);
        _db.RefreshTokens.Add(refresh);
        await _db.SaveChangesAsync(cancellationToken);
        return Response(user, rawToken, refresh.ExpiresAt);
    }

    private RefreshToken NewRefreshToken(Guid userId, Guid familyId, DateTimeOffset now, out string rawToken)
    {
        rawToken = _tokens.CreateRefreshToken();
        return new RefreshToken(userId, familyId, _tokens.Hash(rawToken), now, now.AddDays(_options.RefreshTokenDays), _currentUser.IpAddress);
    }

    private AuthResponse Response(User user, string refreshToken, DateTimeOffset refreshExpiresAt)
    {
        var access = _tokens.CreateAccessToken(user);
        return new AuthResponse(access.Token, access.ExpiresAt, refreshToken, refreshExpiresAt, user.ToDto());
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, string reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        _db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, reason), cancellationToken);

    private Task<int> RevokeAllForUserAsync(Guid userId, string reason, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        return _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, reason), cancellationToken);
    }
}

internal static class UserMappings
{
    public static UserDto ToDto(this User user) => new(user.Id, user.Email, user.DisplayName, user.AvatarColor, user.IsSystemAdmin);

    public static UserSummaryDto ToSummary(this User user) => new(user.Id, user.DisplayName, user.AvatarColor);
}
