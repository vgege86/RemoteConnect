using RemoteConnect.Core;

namespace RemoteConnect;

/// <summary>Grupo del árbol: una categoría o un acceso rápido (favoritos, recientes).</summary>
/// <param name="key">Lo identifica al volver a crear el árbol.</param>
public class GroupNode(Guid key, string name, IReadOnlyList<ConnectionNode> connections)
{
    public static readonly Guid Favorites = new("00000000-0000-0000-0000-000000000001");
    public static readonly Guid Recent = new("00000000-0000-0000-0000-000000000002");

    public Guid Key { get; } = key;
    public string Name { get; } = name;
    public IReadOnlyList<ConnectionNode> Connections { get; } = connections;
    public bool IsExpanded { get; set; } = true;
}

public sealed class CategoryNode(Category category, IReadOnlyList<ConnectionNode> connections)
    : GroupNode(category.Id, category.Name, connections)
{
    public Category Category { get; } = category;
}

/// <param name="group"><see cref="GroupNode.Key"/> del grupo en el que está.</param>
public sealed class ConnectionNode(ConnectionProfile connection, Category category, Guid group)
{
    /// <summary>Se puede cambiar por otra versión de la misma si lo que muestra el árbol no varía.</summary>
    public ConnectionProfile Connection { get; set; } = connection;
    public Category Category { get; } = category;
    public Guid Group { get; } = group;
    public string Name => Connection.Name;

    /// <summary>En los accesos rápidos hace falta saber de qué cliente es: muchos tendrán un «servidor».</summary>
    public string Detail => Group == Category.Id ? Protocol : $"{Category.Name} · {Protocol}";

    public bool IsSsh => Connection.Protocol == ConnectionProtocol.Ssh;
    public bool CanWake => Connection.MacAddress.Length > 0;
    public string FavoriteLabel => Connection.Favorite ? "Quitar de favoritos" : "Añadir a favoritos";
    public string? ToolTip => string.IsNullOrWhiteSpace(Connection.Description) ? null : Connection.Description;

    private string Protocol => Connection.Protocol.ToString().ToUpperInvariant();

    public bool Matches(string filter) =>
        new[] { Connection.Name, Connection.Host, Connection.Description, Connection.Notes, Category.Name }
            .Any(text => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
}
