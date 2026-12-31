using RemoteConnect.Core;

namespace RemoteConnect;

public sealed class CategoryNode(Category category, IReadOnlyList<ConnectionNode> connections)
{
    public Category Category { get; } = category;
    public string Name => Category.Name;
    public IReadOnlyList<ConnectionNode> Connections { get; } = connections;
    public bool IsExpanded { get; set; } = true;
}

public sealed class ConnectionNode(ConnectionProfile connection, Category category)
{
    public ConnectionProfile Connection { get; } = connection;
    public Category Category { get; } = category;
    public string Name => Connection.Name;
    public string Protocol => Connection.Protocol.ToString().ToUpperInvariant();
    public bool IsSsh => Connection.Protocol == ConnectionProtocol.Ssh;
    public string? ToolTip => string.IsNullOrWhiteSpace(Connection.Description) ? null : Connection.Description;

    public bool Matches(string filter) =>
        new[] { Connection.Name, Connection.Host, Connection.Description, Category.Name }
            .Any(text => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
}
