namespace TaskFlow.Application.Features.Auth;

public sealed record RegisterRequest(string Email, string Password, string DisplayName);

public sealed record LoginRequest(string Email, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserDto(Guid Id, string Email, string DisplayName, string AvatarColor, bool IsSystemAdmin);

/// <summary>
/// Returned by register, login and refresh. Store the refresh token securely; it is shown only once.
/// </summary>
public sealed record AuthResponse(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt, UserDto User);

public sealed record UserSummaryDto(Guid Id, string DisplayName, string AvatarColor);
