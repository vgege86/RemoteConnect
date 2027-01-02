using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Colección de conexiones guardada en un fichero JSON.</summary>
public sealed class ConnectionStore
{
    private const int CurrentVersion = 7;

    private readonly string _path;

    private ConnectionStore(string path, List<Category> categories, List<Credential> credentials)
    {
        _path = path;
        Categories = categories;
        Credentials = credentials;
    }

    public List<Category> Categories { get; }

    /// <summary>Credenciales que comparten varias conexiones.</summary>
    public List<Credential> Credentials { get; }

    /// <summary>Comandos para las consolas SSH.</summary>
    public List<SavedCommand> Commands { get; private init; } = [];

    /// <summary>Comandos que se lanzan cada cierto tiempo.</summary>
    public List<ScheduledCommand> Schedules { get; private init; } = [];

    /// <summary>Copia de seguridad automática, si está activada.</summary>
    public BackupSettings? Backup { get; set; }

    /// <summary>Listas que se comparten con otros equipos.</summary>
    public List<SyncList> SyncLists { get; private init; } = [];

    /// <summary>Datos de la contraseña maestra, si la hay; los gestiona <see cref="SecretVault"/>.</summary>
    public MasterKey? Master { get; internal set; }

    /// <summary>Última vez que se guardó en disco.</summary>
    public DateTime? LastSaved => File.Exists(_path) ? File.GetLastWriteTime(_path) : null;

    public static string BackupPath(string path) => path + ".bak";

    /// <summary>Carga el fichero, o empieza una colección vacía si no existe.</summary>
    /// <exception cref="InvalidDataException">El fichero está dañado o es de una versión posterior.</exception>
    public static ConnectionStore Load(string path)
    {
        if (!File.Exists(path))
            return new ConnectionStore(path, [], []);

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
        if (file is null || file.Categories.Exists(c => c is null || c.Connections.Exists(e => e is null))
            || file.Credentials?.Exists(c => c is null) == true || file.Commands?.Exists(c => c is null) == true
            || file.Schedules?.Exists(s => s is null) == true || file.SyncLists?.Exists(l => l is null) == true)
            throw new InvalidDataException("El fichero de conexiones está dañado.");
        if (file.Version > CurrentVersion)
            throw new InvalidDataException("El fichero de conexiones es de una versión más reciente de RemoteConnect.");

        return new ConnectionStore(path, file.Categories, file.Credentials ?? [])
        {
            Master = file.Master, Commands = file.Commands ?? [], Backup = file.Backup, Schedules = file.Schedules ?? [],
            SyncLists = file.SyncLists ?? [],
        };
    }

    /// <summary>Guarda de forma atómica y conserva la versión anterior como <c>.bak</c>.</summary>
    /// <param name="keepPrevious">Falso si la versión anterior no debe quedar en disco.</param>
    public void Save(bool keepPrevious = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, new StoreFile(CurrentVersion, Categories, Credentials, Master, Commands, Backup, Schedules, SyncLists), JsonDefaults.Options);
            stream.Flush(flushToDisk: true);
        }

        if (!keepPrevious)
            File.Delete(BackupPath(_path));
        else if (File.Exists(_path))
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

    public Credential? FindCredential(string name) =>
        Credentials.Find(c => string.Equals(c.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Añade la credencial, o la sustituye si ya existe su Id.</summary>
    public void PutCredential(Credential credential)
    {
        var index = Credentials.FindIndex(c => c.Id == credential.Id);
        if (index >= 0)
            Credentials[index] = credential;
        else
            Credentials.Add(credential);
    }

    public IEnumerable<ConnectionProfile> GetCredentialUsers(Guid credentialId) =>
        Categories.SelectMany(c => c.Connections).Where(c => c.CredentialId == credentialId || c.GatewayCredentialId == credentialId);

    /// <summary>La conexión con el usuario y la contraseña que le tocan, sean suyos o de una credencial compartida.</summary>
    /// <exception cref="InvalidDataException">La credencial ya no existe o le falta el usuario que necesita SSH.</exception>
    public ConnectionProfile Resolve(ConnectionProfile connection)
    {
        if (connection.CredentialId is not { } id)
            return connection;
        var credential = Credentials.Find(c => c.Id == id)
            ?? throw new InvalidDataException($"La credencial compartida de «{connection.Name}» ya no existe. Edita la conexión y elige otra.");
        var resolved = connection.WithCredential(credential);
        return resolved.Validate() is { } problem
            ? throw new InvalidDataException($"No se puede usar la credencial «{credential.Name}» en «{connection.Name}»: {problem}")
            : resolved;
    }

    /// <summary>Credencial que usan todas las conexiones RDP y SSH de la categoría, si es la misma.</summary>
    public Guid? GetCommonCredential(string categoryName)
    {
        var used = FindCategory(categoryName)?.Connections
            .Where(c => c.Protocol is ConnectionProtocol.Rdp or ConnectionProtocol.Ssh).Select(c => c.CredentialId).Distinct().ToList();
        return used is [{ } id] && Credentials.Exists(c => c.Id == id) ? id : null;
    }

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

    private sealed record StoreFile(
        int Version, List<Category> Categories, List<Credential>? Credentials = null, MasterKey? Master = null,
        List<SavedCommand>? Commands = null, BackupSettings? Backup = null,
        List<ScheduledCommand>? Schedules = null, List<SyncList>? SyncLists = null);
}
