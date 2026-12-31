using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Colección de conexiones guardada en un fichero JSON.</summary>
public sealed class ConnectionStore
{
    private const int CurrentVersion = 3;

    private readonly string _path;

    private ConnectionStore(string path, List<Category> categories)
    {
        _path = path;
        Categories = categories;
    }

    public List<Category> Categories { get; }

    public static string BackupPath(string path) => path + ".bak";

    /// <summary>Carga el fichero, o empieza una colección vacía si no existe.</summary>
    /// <exception cref="InvalidDataException">El fichero está dañado o es de una versión posterior.</exception>
    public static ConnectionStore Load(string path)
    {
        if (!File.Exists(path))
            return new ConnectionStore(path, []);

        StoreFile? file;
        try
        {
            file = JsonSerializer.Deserialize<StoreFile>(File.ReadAllBytes(path), JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El fichero de conexiones está dañado.", ex);
        }

        // El deserializador garantiza las propiedades no nulas, pero no los elementos de las listas.
        if (file is null || file.Categories.Exists(c => c is null || c.Connections.Exists(e => e is null)))
            throw new InvalidDataException("El fichero de conexiones está dañado.");
        if (file.Version > CurrentVersion)
            throw new InvalidDataException("El fichero de conexiones es de una versión más reciente de RemoteConnect.");

        return new ConnectionStore(path, file.Categories);
    }

    /// <summary>Guarda de forma atómica y conserva la versión anterior como <c>.bak</c>.</summary>
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, new StoreFile(CurrentVersion, Categories), JsonDefaults.Options);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(_path))
            File.Copy(_path, BackupPath(_path), overwrite: true);
        File.Move(temp, _path, overwrite: true);
    }

    public Category? FindCategory(string name) =>
        Categories.Find(c => string.Equals(c.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    public Category GetOrAddCategory(string name)
    {
        var category = FindCategory(name);
        if (category is null)
        {
            category = new Category { Name = name.Trim() };
            Categories.Add(category);
        }

        return category;
    }

    /// <summary>Añade la conexión, o la sustituye (y la mueve de categoría) si ya existe su Id.</summary>
    public void Put(ConnectionProfile connection, string categoryName)
    {
        var target = GetOrAddCategory(categoryName);
        var index = target.Connections.FindIndex(c => c.Id == connection.Id);
        if (index >= 0)
        {
            target.Connections[index] = connection;
            return;
        }

        Remove(connection.Id);
        target.Connections.Add(connection);
    }

    public void Remove(Guid connectionId)
    {
        foreach (var category in Categories)
            category.Connections.RemoveAll(c => c.Id == connectionId);
    }

    public ConnectionProfile? Find(Guid connectionId) =>
        Categories.SelectMany(c => c.Connections).FirstOrDefault(c => c.Id == connectionId);

    /// <summary>Conexiones SSH que hay que encadenar para llegar al equipo, en orden desde este.</summary>
    /// <exception cref="InvalidDataException">Falta alguna o forman un círculo.</exception>
    public IReadOnlyList<ConnectionProfile> GetTunnelPath(ConnectionProfile connection)
    {
        var path = new List<ConnectionProfile>();
        var visited = new HashSet<Guid> { connection.Id };
        for (var next = connection.TunnelId; next is { } id; next = path[^1].TunnelId)
        {
            if (!visited.Add(id))
                throw new InvalidDataException("Los túneles SSH de esta conexión forman un círculo. Edítala y elige otro.");
            if (Find(id) is not { Protocol: ConnectionProtocol.Ssh } gateway)
                throw new InvalidDataException("La conexión SSH que se usaba como túnel ya no existe. Edita la conexión y elige otra.");
            path.Add(gateway);
        }

        path.Reverse();
        return path;
    }

    /// <summary>Conexiones SSH que pueden servir de túnel a la indicada sin formar un círculo.</summary>
    public IEnumerable<ConnectionProfile> GetPossibleTunnels(ConnectionProfile connection) =>
        Categories.SelectMany(c => c.Connections).Where(c =>
            c.Protocol == ConnectionProtocol.Ssh && c.Id != connection.Id && !DependsOn(c, connection.Id));

    /// <summary>Conexiones que usan directamente la indicada como túnel.</summary>
    public IEnumerable<ConnectionProfile> GetTunnelUsers(Guid tunnelId) =>
        Categories.SelectMany(c => c.Connections).Where(c => c.TunnelId == tunnelId);

    private bool DependsOn(ConnectionProfile connection, Guid id)
    {
        var visited = new HashSet<Guid>();
        for (var next = connection.TunnelId; next is { } tunnel && visited.Add(tunnel); next = Find(tunnel)?.TunnelId)
        {
            if (tunnel == id)
                return true;
        }

        return false;
    }

    private sealed record StoreFile(int Version, List<Category> Categories);
}
