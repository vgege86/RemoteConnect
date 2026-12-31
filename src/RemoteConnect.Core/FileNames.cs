using System.Globalization;

namespace RemoteConnect.Core;

/// <summary>Rutas y nombres al pasar ficheros entre un servidor y este equipo.</summary>
public static class FileNames
{
    private const string WindowsInvalid = "<>:\"/\\|?*";

    private static readonly HashSet<string> WindowsReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string CombineRemote(string folder, string name) => folder.EndsWith('/') ? folder + name : $"{folder}/{name}";

    public static string RemoteParent(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "/" : trimmed[..slash];
    }

    /// <summary>Si sirve como nombre de un fichero o carpeta en el servidor.</summary>
    public static bool IsValidRemote(string name) => name is not ("" or "." or "..") && !name.Contains('/') && !name.Any(char.IsControl);

    /// <summary>
    /// Nombre con el que guardar en este equipo algo que el servidor llama <paramref name="remoteName"/>, sin repetir
    /// los de <paramref name="used"/>, donde lo añade. El servidor no es de fiar: un nombre con una ruta no debe
    /// escribir fuera de la carpeta elegida.
    /// </summary>
    /// <returns><c>null</c> si el nombre no es admisible.</returns>
    public static string? ToLocal(string remoteName, bool windows, HashSet<string> used)
    {
        if (remoteName is "" or "." or ".." || remoteName.Contains('/') || remoteName.Contains('\0'))
            return null;

        var name = remoteName;
        if (windows)
        {
            name = string.Concat(name.Select(c => c < ' ' || WindowsInvalid.Contains(c) ? '_' : c));
            // Windows quita los puntos y espacios finales.
            var trimmed = name.TrimEnd('.', ' ');
            name = trimmed + new string('_', name.Length - trimmed.Length);
            if (WindowsReserved.Contains(name.Split('.')[0].TrimEnd()))
                name = "_" + name;
        }

        var unique = name;
        for (var i = 2; !used.Add(unique); i++)
            unique = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return unique;
    }

    /// <summary>Nombres ya usados en una carpeta: Windows no distingue mayúsculas.</summary>
    public static HashSet<string> CreateUsedSet(bool windows) => new(windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string FormatSize(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];
        if (bytes < 1024)
            return $"{bytes} B";
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.CurrentCulture, $"{value:0.#} {units[unit]}");
    }
}
