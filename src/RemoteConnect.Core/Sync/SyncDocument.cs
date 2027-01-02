using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteConnect.Core;

public enum SyncKind
{
    Category,
    Connection,
    Credential,
    Command,
}

/// <summary>Un elemento de la lista o, si está borrado, su rastro.</summary>
public sealed record SyncEntry
{
    public required Guid Id { get; init; }
    public required SyncKind Kind { get; init; }

    /// <summary>Cuándo se cambió, según el reloj del equipo que lo hizo; decide entre dos cambios hechos a la vez.</summary>
    public DateTime Time { get; init; }

    /// <summary>Clave del equipo que lo cambió.</summary>
    public string Author { get; init; } = "";

    /// <summary>Nombre del equipo que lo cambió.</summary>
    public string Machine { get; init; } = "";

    /// <summary>
    /// Cuántos cambios de cada equipo incluye esta versión. Así se sabe si una se hizo sobre la otra o a la vez, sin fiarse de los relojes.
    /// </summary>
    public SortedDictionary<string, int> Seen { get; init; } = [];

    /// <summary>
    /// El contenido se conserva un tiempo para poder recuperarlo; el rastro, siempre: un equipo que lleve meses apagado no debe resucitarlo.
    /// </summary>
    public bool Deleted { get; init; }

    public string? CategoryName { get; init; }

    /// <summary>Categoría de la conexión.</summary>
    public Guid? CategoryId { get; init; }

    /// <summary>Sin contraseña ni favorito.</summary>
    public ConnectionProfile? Connection { get; init; }

    /// <summary>Sin contraseña.</summary>
    public Credential? Credential { get; init; }

    public SavedCommand? Command { get; init; }

    /// <summary>En claro: los ficheros van cifrados enteros.</summary>
    public string? Password { get; init; }

    [JsonIgnore]
    public bool HasContent => Kind switch
    {
        SyncKind.Category => CategoryName is not null,
        SyncKind.Connection => Connection?.Id == Id && CategoryId is not null,
        SyncKind.Credential => Credential?.Id == Id,
        _ => Command?.Id == Id,
    };

    [JsonIgnore]
    public string Name => CategoryName ?? Connection?.Name ?? Credential?.Name ?? Command?.Name ?? "";

    /// <summary>Se puede poner en este equipo. Una que no sea válida se respeta en la lista, pero no llega a las conexiones.</summary>
    [JsonIgnore]
    public bool IsUsable => !Deleted && HasContent && Kind switch
    {
        SyncKind.Category => !string.IsNullOrWhiteSpace(CategoryName),
        SyncKind.Connection => Connection!.Validate() is null,
        SyncKind.Credential => Credential!.Validate() is null,
        _ => Command!.Validate() is null,
    };

    /// <summary>
    /// Resume el contenido. No cuentan las rutas de la clave y de las carpetas compartidas: cada equipo tiene las suyas.
    /// </summary>
    public string GetFingerprint() => Deleted ? "" : Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new SyncEntry
        {
            Id = Id, Kind = Kind, CategoryName = CategoryName, CategoryId = CategoryId, Credential = Credential, Command = Command, Password = Password,
            Connection = Connection is null ? null
                : Connection with { PrivateKeyPath = Connection.PrivateKeyPath.Length > 0 ? "*" : "", SharedFolders = [] },
        }, JsonDefaults.Options)));

    public bool IsSameAs(SyncEntry other) => Deleted == other.Deleted && GetFingerprint() == other.GetFingerprint();

    /// <summary>La versión con un cambio más, hecho sobre <paramref name="previous"/>.</summary>
    public SyncEntry ChangedFrom(SyncEntry? previous, SyncDevice device, DateTime now)
    {
        var seen = previous is null ? [] : new SortedDictionary<string, int>(previous.Seen);
        seen[device.Key] = seen.GetValueOrDefault(device.Key) + 1;
        // Aunque el reloj de este equipo vaya atrasado.
        var time = previous is null || now > previous.Time ? now : previous.Time.AddMilliseconds(1);
        return this with { Time = time, Author = device.Key, Machine = device.Name, Seen = seen };
    }

    /// <summary>Incluye todos los cambios de la otra.</summary>
    public bool Includes(SyncEntry other) => other.Seen.All(s => Seen.GetValueOrDefault(s.Key) >= s.Value);

    /// <summary>Junta dos versiones del mismo elemento. El resultado es igual en todos los equipos.</summary>
    /// <param name="replaced">La que se descarta, si se hicieron a la vez y se pierde algo.</param>
    public static SyncEntry Merge(SyncEntry a, SyncEntry b, out SyncEntry? replaced)
    {
        replaced = null;
        var (newer, older) = (a.Includes(b), b.Includes(a));
        var same = a.IsSameAs(b);
        if (newer && (!older || same))
            return a;
        if (older && !newer)
            return b;

        // Entre borrar y cambiar, se conserva lo cambiado. Si no, gana el último.
        var winsA = a.Deleted != b.Deleted ? b.Deleted
            : a.Time != b.Time ? a.Time > b.Time
            : string.CompareOrdinal(a.Author + a.GetFingerprint(), b.Author + b.GetFingerprint()) >= 0;
        var (winner, loser) = winsA ? (a, b) : (b, a);
        if (!same && !loser.Deleted)
            replaced = loser;
        var seen = new SortedDictionary<string, int>(winner.Seen);
        foreach (var (key, count) in loser.Seen)
            seen[key] = Math.Max(seen.GetValueOrDefault(key), count);
        return winner with { Seen = seen };
    }
}

/// <summary>Una versión que se descartó porque otro equipo cambió lo mismo a la vez.</summary>
/// <param name="Winner">Equipo cuya versión se conservó.</param>
public sealed record SyncReplaced(DateTime Date, SyncEntry Entry, string Winner)
{
    internal string Key => $"{Entry.Id}|{string.Join(',', Entry.Seen)}|{Entry.GetFingerprint()}";
}

/// <param name="Key">Lo distingue de los demás que usan la lista.</param>
/// <param name="Name">Nombre que se enseña.</param>
public sealed record SyncDevice(string Key, string Name)
{
    /// <summary>El nombre del equipo entra en la clave para que una copia de la carpeta portable en otro no pase por este.</summary>
    public static SyncDevice Create(Guid device, string machine) =>
        new(Convert.ToHexString(SHA256.HashData([.. device.ToByteArray(), .. System.Text.Encoding.UTF8.GetBytes(machine)]))[..12], machine);

    public string FileName => string.Concat(Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + "-" + Key + SyncFolder.Extension;
}

/// <summary>Lo que un equipo sabe de una lista.</summary>
public sealed record SyncDocument(List<SyncEntry> Entries, List<SyncReplaced> Replaced)
{
    /// <exception cref="InvalidDataException">Está dañado.</exception>
    internal SyncDocument Check() =>
        Entries.TrueForAll(e => e is not null && (e.Deleted || e.HasContent)) && Replaced.TrueForAll(r => r is not null && r.Entry.HasContent)
        && Entries.DistinctBy(e => e.Id).Count() == Entries.Count
            ? this : throw new InvalidDataException("El fichero de la lista está dañado.");
}

/// <summary>Lo que este equipo recuerda de una lista entre una vez y otra.</summary>
/// <param name="Applied">
/// Resumen de cada elemento tal como quedó aquí la última vez. Lo que ya no coincide lo ha cambiado el usuario; lo que falta, lo ha borrado.
/// </param>
public sealed record SyncState(SyncDocument Document, Dictionary<Guid, string> Applied)
{
    public static SyncState Empty => new(new SyncDocument([], []), []);
}
