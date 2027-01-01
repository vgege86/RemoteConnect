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
