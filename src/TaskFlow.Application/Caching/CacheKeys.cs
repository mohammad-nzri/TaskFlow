namespace TaskFlow.Application.Caching;

/// <summary>
/// Every cache key in one place, so the code that writes a key and the code that invalidates it cannot
/// drift apart. Keys are scoped by workspace where possible, which lets one prefix removal clear a tenant.
/// </summary>
public static class CacheKeys
{
    public static string AccessPrefix(Guid workspaceId) => $"access:{workspaceId:N}:";

    public static string Membership(Guid workspaceId, Guid userId) => $"{AccessPrefix(workspaceId)}member:{userId:N}";

    public static string ProjectAccess(Guid workspaceId, Guid projectId, Guid userId) =>
        $"{AccessPrefix(workspaceId)}project:{projectId:N}:{userId:N}";

    public static string BoardPrefix(Guid workspaceId) => $"board:{workspaceId:N}:";

    public static string Board(Guid workspaceId, Guid projectId) => $"{BoardPrefix(workspaceId)}{projectId:N}";

    public static string Labels(Guid workspaceId) => $"labels:{workspaceId:N}";

    public static string UserStamp(Guid userId) => $"user-stamp:{userId:N}";
}
