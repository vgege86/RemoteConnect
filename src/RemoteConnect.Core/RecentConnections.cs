using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Últimas conexiones abiertas. Va en su propio fichero: no merece reescribir la colección en cada conexión.</summary>
public sealed class RecentConnections
{
    private const int MaxCount = 20;

    private readonly string _path;
    private readonly List<Guid> _ids;

    public RecentConnections(string path)
    {
        _path = path;
        _ids = Load(path);
    }

    /// <summary>De la más reciente a la más antigua; puede incluir conexiones que ya no existan.</summary>
    public IReadOnlyList<Guid> Ids => _ids;

    public void Add(Guid connectionId)
    {
        _ids.Remove(connectionId);
        _ids.Insert(0, connectionId);
        if (_ids.Count > MaxCount)
            _ids.RemoveRange(MaxCount, _ids.Count - MaxCount);
        try
        {
            File.WriteAllBytes(_path, JsonSerializer.SerializeToUtf8Bytes(_ids, JsonDefaults.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Es solo una comodidad: no debe impedir conectar.
        }
    }

    private static List<Guid> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<Guid>>(File.ReadAllBytes(path), JsonDefaults.Options) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
