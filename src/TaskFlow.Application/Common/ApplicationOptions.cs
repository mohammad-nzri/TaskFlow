namespace TaskFlow.Application.Common;

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public int RefreshTokenDays { get; set; } = 14;

    public int MaxFailedLogins { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    public bool AllowRegistration { get; set; } = true;

    public int InvitationDays { get; set; } = 7;
}

public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    public int DefaultMinutes { get; set; } = 10;

    public int BoardMinutes { get; set; } = 5;

    public int AccessMinutes { get; set; } = 10;
}

public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    public int ReadNotificationDays { get; set; } = 30;

    public int AuditLogDays { get; set; } = 365;

    public int IdempotencyHours { get; set; } = 24;

    public int ExpiredTokenDays { get; set; } = 7;
}
