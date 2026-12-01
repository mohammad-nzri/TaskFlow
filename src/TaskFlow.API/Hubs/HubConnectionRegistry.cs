using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace TaskFlow.API.Hubs;

/// <summary>
/// The hub connections open on this instance, who they belong to and which workspace and project
/// groups they joined. SignalR does not expose group membership, and access has to be re-checked
/// when it changes, so the hub keeps this record itself.
/// </summary>
public sealed class HubConnectionRegistry
{
    private readonly ConcurrentDictionary<string, HubConnectionEntry> _connections = new(StringComparer.Ordinal);

    public void Add(HubConnectionEntry entry) => _connections[entry.ConnectionId] = entry;

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    public HubConnectionEntry? Find(string connectionId) => _connections.TryGetValue(connectionId, out var entry) ? entry : null;

    public IReadOnlyList<HubConnectionEntry> All() => _connections.Values.ToList();

    public IReadOnlyList<HubConnectionEntry> ForUser(Guid userId) =>
        _connections.Values.Where(c => c.UserId == userId).ToList();

    /// <summary>
    /// Connections that joined the workspace group or a project group inside the workspace.
    /// </summary>
    public IReadOnlyList<HubConnectionEntry> InWorkspace(Guid workspaceId, Guid? userId = null) =>
        _connections.Values
            .Where(c => userId is null || c.UserId == userId)
            .Where(c => c.Workspaces.ContainsKey(workspaceId) || c.Projects.Values.Contains(workspaceId))
            .ToList();
}

public sealed class HubConnectionEntry
{
    public HubConnectionEntry(HubCallerContext context, Guid userId, string? stamp, bool claimsSystemAdmin)
    {
        Context = context;
        UserId = userId;
        Stamp = stamp;
        ClaimsSystemAdmin = claimsSystemAdmin;
    }

    public HubCallerContext Context { get; }

    public string ConnectionId => Context.ConnectionId;

    public Guid UserId { get; }

    /// <summary>
    /// The security stamp of the token the connection was opened with.
    /// </summary>
    public string? Stamp { get; }

    public bool ClaimsSystemAdmin { get; }

    public ConcurrentDictionary<Guid, byte> Workspaces { get; } = new();

    /// <summary>
    /// Joined projects and the workspace each belongs to.
    /// </summary>
    public ConcurrentDictionary<Guid, Guid> Projects { get; } = new();
}
