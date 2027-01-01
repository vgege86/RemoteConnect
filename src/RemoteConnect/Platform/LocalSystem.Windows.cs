using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Microsoft.Win32;
using RemoteConnect.Core;
using RemoteConnect.Sessions;

namespace RemoteConnect.Platform;

internal static partial class LocalSystem
{
    /// <summary>El cliente de Windows solo comparte unidades completas.</summary>
    public const bool CanShareAnyFolder = false;

    public const string AllDrivesLabel = "Todas las unidades";

    public static ISecretProtector CreateProtector(string dataFolder) => new DpapiProtector();

    public static RdpSession CreateRdpSession(ConnectionProfile connection, string password, GatewayAccount? gateway = null) =>
        new MstscSession(connection, password, gateway);

    /// <summary>El control de Escritorio remoto puede conservar el teclado aunque se oculte.</summary>
    public static void TakeKeyboardFocus(Window window)
    {
        if (window.IsActive && window.TryGetPlatformHandle() is { } handle)
            _ = SetFocus(handle.Handle);
    }

    /// <summary>Tiempo sin tocar el teclado ni el ratón del equipo; <c>null</c> si no se puede saber.</summary>
    public static TimeSpan? GetIdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        // Los dos contadores dan la vuelta cada 49 días; la resta sin signo lo tiene en cuenta.
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : null;
    }

    /// <param name="editor">Programa; vacío para el Bloc de notas.</param>
    /// <exception cref="IOException">No se ha podido abrir.</exception>
    public static void OpenInEditor(string editor, string path)
    {
        // Nunca con el programa asociado al nombre: viene de un servidor y podría ser un ejecutable.
        var program = editor.Length > 0 ? editor : "notepad.exe";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, [path]));
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"No se ha podido abrir el editor «{program}»: {ex.Message}", ex);
        }
    }

    /// <summary>Hace parpadear el botón de la barra de tareas hasta que se vuelva a la ventana.</summary>
    public static void Notify(Window window, string title, string message)
    {
        if (window.IsActive || window.TryGetPlatformHandle() is not { } handle)
            return;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle.Handle, Flags = FlashTray | FlashUntilActive, Count = uint.MaxValue };
        _ = FlashWindowEx(ref info);
        System.Media.SystemSounds.Exclamation.Play();
    }

    private const uint FlashTray = 2;
    private const uint FlashUntilActive = 12;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(ref FlashInfo info);

    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    public static ForeignCollection ReadPuttySessions()
    {
        using var root = Registry.CurrentUser.OpenSubKey(PuttySessions.RegistryPath);
        var sessions = new List<(string, IReadOnlyDictionary<string, string>)>();
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(name);
            sessions.Add((name, key?.GetValueNames().ToDictionary(v => v, v => key.GetValue(v)?.ToString() ?? "") ?? []));
        }

        return PuttySessions.Read(sessions);
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetFocus(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    public static IEnumerable<string> GetShareableFolders() => DriveInfo.GetDrives().Select(d => d.Name);

    /// <summary>Cifrado de Windows ligado a la cuenta del usuario.</summary>
    private sealed class DpapiProtector : ISecretProtector
    {
        public string Protect(string secret) => Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));

        public string? Unprotect(string protectedSecret)
        {
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(protectedSecret), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                return null;
            }
        }
    }
}
