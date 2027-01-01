using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>Opciones de la aplicación.</summary>
public sealed record AppSettings
{
    /// <summary>Minutos sin usar el equipo para volver a pedir la contraseña maestra; 0 para no hacerlo.</summary>
    public int AutoLockMinutes { get; init; } = 15;

    /// <summary>Mostrar en la lista qué equipos responden.</summary>
    public bool CheckHosts { get; init; } = true;

    /// <summary>Apuntar cuándo se abre y se cierra cada sesión.</summary>
    public bool LogAccess { get; init; } = true;

    public double ConsoleFontSize { get; init; } = 14;

    /// <summary>Nombre de los colores de la consola; uno desconocido vale como los iniciales.</summary>
    public string ConsoleColors { get; init; } = "";

    /// <summary>Volver a abrir las consolas SSH que se corten.</summary>
    public bool ReconnectConsoles { get; init; } = true;

    /// <summary>Programa con el que editar los ficheros de los servidores; vacío para el del sistema.</summary>
    public string Editor { get; init; } = "";

    /// <summary>Si el fichero falta o está dañado, se usan las opciones iniciales.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(path), JsonDefaults.Options) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, JsonDefaults.Options));
        File.Move(temp, path, overwrite: true);
    }
}
