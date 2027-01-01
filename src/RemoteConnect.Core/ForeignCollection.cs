namespace RemoteConnect.Core;

/// <summary>Conexiones leídas de otro programa.</summary>
/// <param name="Categories">Ya comprobadas, salvo que a las de SSH les puede faltar el usuario.</param>
/// <param name="Skipped">Lo que no se puede importar: de un tipo que no se admite o con datos no válidos.</param>
/// <param name="Unreadable">Conexiones cuya contraseña no se ha podido descifrar.</param>
public sealed record ForeignCollection(List<ExportedCategory> Categories, List<string> Skipped, List<string> Unreadable)
{
    public int MissingUsers => Categories.Sum(c => c.Connections.Count(MissesUser));

    /// <summary>Pone el usuario a las conexiones SSH que no lo tienen; con <c>null</c> las deja fuera.</summary>
    public ExportedCollection Complete(string? sshUser)
    {
        var categories = Categories
            .Select(c => new ExportedCategory(c.Name, [.. c.Connections
                .Where(e => !MissesUser(e) || !string.IsNullOrWhiteSpace(sshUser))
                .Select(e => MissesUser(e) ? e with { Connection = e.Connection with { UserName = sshUser! } } : e)]))
            .Where(c => c.Connections.Count > 0);
        return new ExportedCollection([.. categories]);
    }

    private static bool MissesUser(ExportedConnection exported) =>
        exported.Connection is { Protocol: ConnectionProtocol.Ssh, UserName.Length: 0 };

    /// <summary>Va juntando conexiones por categoría.</summary>
    internal sealed class Builder
    {
        private readonly List<ExportedCategory> _categories = [];

        public List<string> Skipped { get; } = [];

        public List<string> Unreadable { get; } = [];

        public void Add(string category, ConnectionProfile connection, string? password = null)
        {
            // El usuario que falte se pide después.
            var check = MissesUser(new ExportedConnection(connection)) ? connection with { UserName = "x" } : connection;
            if (check.Validate() is { } problem)
            {
                Skipped.Add($"{connection.Name}: {problem}");
                return;
            }

            var target = _categories.Find(c => c.Name == category);
            if (target is null)
                _categories.Add(target = new ExportedCategory(category, []));
            target.Connections.Add(new ExportedConnection(connection, password));
        }

        public ForeignCollection Build() => new(_categories, Skipped, Unreadable);
    }

    /// <summary>Separa <c>equipo:puerto</c>, también con IPv6 entre corchetes.</summary>
    internal static (string Host, int? Port) SplitAddress(string address)
    {
        address = address.Trim();
        var end = address.StartsWith('[') ? address.IndexOf(']') : -1;
        var colon = end > 0 ? address.IndexOf(':', end) : address.IndexOf(':');
        // Con varios «:» y sin corchetes es una IPv6 sin puerto.
        if (colon < 0 || (end < 0 && address.LastIndexOf(':') != colon) || !int.TryParse(address[(colon + 1)..], out var port))
            return (address.Trim('[', ']'), null);
        return (address[..colon].Trim('[', ']'), port);
    }
}
