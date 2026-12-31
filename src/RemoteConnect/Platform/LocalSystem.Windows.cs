using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using RemoteConnect.Core;
using RemoteConnect.Sessions;

namespace RemoteConnect.Platform;

internal static class LocalSystem
{
    /// <summary>El cliente de Windows solo comparte unidades completas.</summary>
    public const bool CanShareAnyFolder = false;

    public const string AllDrivesLabel = "Todas las unidades";

    public static ISecretProtector CreateProtector(string dataFolder) => new DpapiProtector();

    public static RdpSession CreateRdpSession(ConnectionProfile connection, string password) =>
        new MstscSession(connection, password);

    /// <summary>Windows ya da el foco a los diálogos.</summary>
    public static void TakeKeyboardFocus(Window window)
    {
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
