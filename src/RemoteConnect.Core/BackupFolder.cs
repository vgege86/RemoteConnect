using System.Globalization;

namespace RemoteConnect.Core;

/// <summary>Dónde se guardan las copias automáticas y con qué contraseña, cifrada con <see cref="ISecretProtector"/>.</summary>
public sealed record BackupSettings(string Folder, string? ProtectedPassword);

/// <summary>
/// Copias fechadas en una carpeta, que puede ser la misma para varios equipos. Conserva las últimas y, además, la
/// más reciente de cada día.
/// </summary>
public static class BackupFolder
{
    public const int KeepLast = 10;
    public const int KeepDays = 30;

    private const string DateFormat = "yyyy-MM-dd-HHmmss";

    /// <summary>Guarda la copia y borra las que sobran de este equipo.</summary>
    /// <exception cref="IOException">La carpeta no está disponible o no se puede escribir en ella.</exception>
    public static string Save(string folder, string machine, byte[] content, DateTime now)
    {
        // No se crea: si falta un USB o una carpeta de red, acabaría en el disco local sin que se note.
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"No se encuentra la carpeta «{folder}».");
        var path = Path.Combine(folder, Prefix(machine) + now.ToString(DateFormat, CultureInfo.InvariantCulture) + CollectionFile.Extension);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
        foreach (var old in GetExpired(Find(folder, machine)))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Lo importante, la copia nueva, ya está; se volverá a intentar con la siguiente.
            }
        }

        return path;
    }

    /// <summary>Fecha de la última copia de este equipo.</summary>
    public static DateTime? GetLast(string folder, string machine) =>
        Directory.Exists(folder) && Find(folder, machine) is [var last, ..] ? last.Date : null;

    /// <summary>De la más nueva a la más antigua.</summary>
    private static List<(string Path, DateTime Date)> Find(string folder, string machine)
    {
        var prefix = Prefix(machine);
        var found = new List<(string Path, DateTime Date)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*" + CollectionFile.Extension))
        {
            // El nombre tiene que coincidir entero: la de «PC-2» no es una copia de «PC».
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith(prefix, StringComparison.Ordinal)
                && DateTime.TryParseExact(name[prefix.Length..], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                found.Add((path, date));
        }

        found.Sort((a, b) => b.Date.CompareTo(a.Date));
        return found;
    }

    private static IEnumerable<string> GetExpired(List<(string Path, DateTime Date)> backups)
    {
        var days = new HashSet<DateTime>();
        for (var i = 0; i < backups.Count; i++)
        {
            var newestOfDay = days.Add(backups[i].Date.Date) && days.Count <= KeepDays;
            if (i >= KeepLast && !newestOfDay)
                yield return backups[i].Path;
        }
    }

    private static string Prefix(string machine) =>
        "RemoteConnect-" + string.Concat(machine.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + "-";
}
