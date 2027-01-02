namespace RemoteConnect.Core;

/// <summary>
/// Una lista en uso. Cada vez: <see cref="Read"/>, <see cref="Apply"/> y, con las conexiones ya guardadas, <see cref="Save"/>. Leer y guardar
/// pueden tardar y van fuera del hilo de la interfaz; nunca dos cosas a la vez.
/// </summary>
public sealed class SyncLink : IDisposable
{
    private readonly SyncFolder _folder;
    private readonly string _statePath;
    private readonly SyncDevice _device;
    private SyncState _state;
    private Dictionary<string, SyncDocument>? _documents;
    private string? _signature;

    private SyncLink(Guid id, SyncFolder folder, string statePath, SyncDevice device, SyncState state) =>
        (Id, _folder, _statePath, _device, _state) = (id, folder, statePath, device, state);

    public Guid Id { get; }

    public SyncDocument Document => _state.Document;

    /// <summary>Ficheros de otros equipos que no se han podido leer la última vez.</summary>
    public IReadOnlyList<string> Unreadable { get; private set; } = [];

    /// <summary>Tarda un poco: calcula la clave.</summary>
    /// <param name="dataFolder">Donde este equipo guarda lo suyo.</param>
    /// <param name="restart">Empieza de cero: se acaba de unir a la lista.</param>
    /// <exception cref="IOException">No se puede leer lo que había guardado.</exception>
    public static SyncLink Open(SyncList list, string password, string dataFolder, string machine, bool restart = false)
    {
        var folder = new SyncFolder(list.Id, list.Folder, password, list.Salt, list.Iterations);
        try
        {
            var statePath = GetStatePath(dataFolder, list.Id);
            var state = restart ? null : folder.LoadState(statePath);
            return new SyncLink(list.Id, folder, statePath, SyncDevice.Create(list.Device, machine), state ?? SyncState.Empty);
        }
        catch
        {
            folder.Dispose();
            throw;
        }
    }

    public static string GetStatePath(string dataFolder, Guid list) => Path.Combine(dataFolder, $"sync-{list:N}.json");

    /// <summary>Si algún otro equipo ha escrito algo desde la última lectura.</summary>
    /// <exception cref="IOException">La carpeta no está disponible.</exception>
    public bool HasNews() => _folder.GetSignature(_device.FileName) != _signature;

    /// <exception cref="IOException">La carpeta no está disponible. <see cref="Apply"/> solo anotará los cambios de este equipo.</exception>
    /// <exception cref="InvalidDataException">Es otra lista o está dañada.</exception>
    public void Read()
    {
        _documents = null;
        _signature = null;
        var signature = _folder.GetSignature(_device.FileName);
        var documents = _folder.Read(out var unreadable);
        Unreadable = unreadable;
        _documents = documents;
        // Lo que no se ha podido leer puede estar a medio copiar: se intentará otra vez.
        _signature = unreadable.Count == 0 ? signature : null;
    }

    /// <summary>Junta lo leído con lo que hay en <paramref name="store"/> y deja allí el resultado, sin guardarlo en disco.</summary>
    public SyncResult Apply(ConnectionStore store, ISecretProtector protector, DateTime now)
    {
        var index = store.SyncLists.FindIndex(l => l.Id == Id);
        var result = SyncEngine.Sync(store, protector, store.SyncLists[index], _state, _documents?.Values, _device, now);
        store.SyncLists[index] = result.List;
        _state = result.State;
        return result;
    }

    /// <summary>Guarda lo aplicado aquí y, si se ha podido leer la carpeta, también en ella.</summary>
    /// <exception cref="IOException">No se puede escribir.</exception>
    public void Save()
    {
        var (state, documents, signature) = (_state, _documents, _signature);
        // Si falla a mitad, la próxima vez se lee y se escribe todo otra vez.
        (_documents, _signature) = (null, null);
        _folder.SaveState(_statePath, state);
        if (documents is null)
            return;
        if (!documents.TryGetValue(_device.FileName, out var own) || !SyncFolder.Serialize(own).AsSpan().SequenceEqual(SyncFolder.Serialize(state.Document)))
            _folder.Write(_device.FileName, state.Document);
        _signature = signature;
    }

    /// <returns><c>false</c> si no se ha podido.</returns>
    public bool Restore(ConnectionStore store, ISecretProtector protector, SyncEntry entry)
    {
        var index = store.SyncLists.FindIndex(l => l.Id == Id);
        if (SyncEngine.Restore(store, protector, store.SyncLists[index], Document, entry) is not { } list)
            return false;
        store.SyncLists[index] = list;
        return true;
    }

    public void Dispose() => _folder.Dispose();
}
