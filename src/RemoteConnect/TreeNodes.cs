using System.ComponentModel;
using Avalonia.Media;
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

/// <param name="list">Lista en la que se comparte, si la hay.</param>
public sealed class CategoryNode(Category category, IReadOnlyList<ConnectionNode> connections, string? list)
    : GroupNode(category.Id, category.Name, connections)
{
    public Category Category { get; } = category;

    public string Detail { get; } = list is null ? "" : $"compartida · {list}";

    public bool HasSsh => Connections.Any(c => c.IsSsh);
}

/// <param name="group"><see cref="GroupNode.Key"/> del grupo en el que está.</param>
public sealed class ConnectionNode(ConnectionProfile connection, Category category, Guid group) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public HostStatus Status
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(StatusBrush)));
            PropertyChanged?.Invoke(this, new(nameof(StatusToolTip)));
        }
    }

    /// <summary>Ocupa su sitio aunque no se sepa, para que los nombres no se muevan.</summary>
    public IBrush StatusBrush => Status switch
    {
        HostStatus.Online => Brushes.LimeGreen,
        HostStatus.Offline => Brushes.Gray,
        _ => Brushes.Transparent,
    };

    public string? StatusToolTip => Status switch
    {
        HostStatus.Online => "El equipo responde",
        HostStatus.Offline => "El equipo no responde",
        _ => null,
    };

    /// <summary>Se puede cambiar por otra versión de la misma si lo que muestra el árbol no varía.</summary>
    public ConnectionProfile Connection { get; set; } = connection;
    public Category Category { get; } = category;
    public Guid Group { get; } = group;
    public string Name => Connection.Name;

    /// <summary>En los accesos rápidos hace falta saber de qué cliente es: muchos tendrán un «servidor».</summary>
    public string Detail => Group == Category.Id ? Protocol : $"{Category.Name} · {Protocol}";

    public bool IsSsh => Connection.Protocol == ConnectionProtocol.Ssh;
    public bool IsWeb => Connection.Protocol == ConnectionProtocol.Web;
    public string ConnectLabel => IsWeb ? "Abrir en el navegador" : "Conectar";
    public bool CanWake => Connection.MacAddress.Length > 0;
    public string FavoriteLabel => Connection.Favorite ? "Quitar de favoritos" : "Añadir a favoritos";
    public string? ToolTip => string.IsNullOrWhiteSpace(Connection.Description) ? null : Connection.Description;

    private string Protocol => Connection.Protocol.ToString().ToUpperInvariant();

    public bool Matches(string filter) =>
        new[] { Connection.Name, Connection.Host, Connection.Description, Connection.Notes, Category.Name }
            .Any(text => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
}
