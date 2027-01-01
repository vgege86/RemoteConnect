using System.Text;

namespace RemoteConnect.Core;

/// <summary>Traduce una conexión a las opciones de <c>xfreerdp3</c>, y sus códigos de salida a mensajes.</summary>
public static class FreeRdp
{
    /// <summary>
    /// Argumentos, uno por línea, para <c>/args-from:stdin</c>: así la contraseña no aparece en la lista de procesos.
    /// </summary>
    /// <param name="scale">Escala de la pantalla local, en porcentaje.</param>
    public static IReadOnlyList<string> BuildArguments(
        ConnectionProfile connection, string password, GatewayAccount? gateway, nint parentWindow, int width, int height, int scale)
    {
        if (connection.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(connection));
        if (password.Any(char.IsControl))
            throw new ArgumentException("La contraseña contiene caracteres no válidos.", nameof(password));

        var arguments = new List<string>
        {
            $"/v:{(connection.Host.Contains(':') ? $"[{connection.Host}]" : connection.Host)}:{connection.Port}",
            $"/u:{connection.UserName}",
            $"/p:{password}",
            $"/parent-window:{parentWindow}",
            $"/t:{Printable(connection.Name)}",
            connection.VerifyServer ? "/cert:tofu" : "/cert:ignore",
            connection.ShareClipboard ? "+clipboard" : "-clipboard",
            connection.SendWindowsKeys ? "+grab-keyboard" : "-grab-keyboard",
            "+auto-reconnect",
            "/log-level:ERROR",
        };

        if (gateway is not null)
            arguments.Add(BuildGateway(connection, gateway));

        if (connection.ResolutionMode == ResolutionMode.Adaptive)
        {
            arguments.AddRange([$"/w:{width}", $"/h:{height}", "+dynamic-resolution"]);
            if (scale > 100)
                arguments.AddRange([$"/scale-desktop:{Math.Min(scale, 500)}", $"/scale-device:{(scale < 200 ? 140 : 180)}"]);
        }
        else
        {
            arguments.AddRange([$"/w:{connection.FixedWidth}", $"/h:{connection.FixedHeight}", $"/smart-sizing:{width}x{height}"]);
        }

        if (connection.SharePrinters)
            arguments.Add("/printer");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in FoldersToShare(connection))
            arguments.Add($"/drive:{ShareName(folder, names)},{folder}");

        return arguments;
    }

    private static string BuildGateway(ConnectionProfile connection, GatewayAccount account)
    {
        var host = connection.GatewayHost.Contains(':') ? $"[{connection.GatewayHost}]" : connection.GatewayHost;
        return $"/gateway:g:{host}:{connection.GatewayPort},{Value("u", account.UserName)},usage-method:direct,{Value("p", account.Password)}";

        // FreeRDP separa por comas y no tiene forma de escribir una comilla.
        static string Value(string name, string value)
        {
            if (value.Any(c => c is '"' or '\'' || char.IsControl(c)) || (value.Contains(',') && value.EndsWith('\\')))
            {
                throw new ArgumentException(
                    "FreeRDP no admite comillas en el usuario ni en la contraseña de la puerta de enlace. Hay que cambiarlos para usarla desde Linux.");
            }

            return value.Contains(',') ? $"\"{name}:{value}\"" : $"{name}:{value}";
        }
    }

    /// <summary>Mensaje para el usuario, o <c>null</c> si la sesión terminó con normalidad.</summary>
    public static string? DescribeExit(int code) => code switch
    {
        0 or 1 or 2 or 11 or 12 => null,
        3 => "El servidor ha cerrado la sesión por inactividad.",
        4 => "El servidor ha agotado el tiempo de inicio de sesión.",
        5 => "Otra conexión ha ocupado esta sesión.",
        7 or 8 => "El servidor ha rechazado la conexión.",
        9 or 144 => "El usuario no tiene permiso para conectarse por Escritorio remoto.",
        132 or 134 or 154 => "El usuario o la contraseña no son correctos.",
        133 => "No se ha podido negociar la seguridad de la conexión con el servidor.",
        135 => "La cuenta de usuario está bloqueada.",
        139 or 140 => "No se encuentra el equipo. Comprueba el nombre.",
        131 or 141 or 147 => "No se puede conectar con el equipo. Comprueba que está encendido, accesible y con Escritorio remoto habilitado.",
        143 => "No se ha podido establecer una conexión segura con el servidor.",
        148 or 149 or 152 => "La contraseña ha caducado o hay que cambiarla.",
        151 or 153 => "La cuenta de usuario está deshabilitada.",
        155 => "Acceso denegado.",
        156 or 157 or 158 => "La cuenta de usuario tiene restricciones que impiden iniciar sesión.",
        159 => "Faltan las credenciales.",
        _ => $"La conexión se ha cerrado de forma inesperada (código {code}).",
    };

    /// <summary>Códigos de red, en los que no se ha llegado a hablar con el equipo.</summary>
    public static bool IsUnreachable(int code) => code is 131 or 133 or 139 or 140 or 141 or 143 or 147;

    /// <summary>Fichero donde FreeRDP recuerda el certificado aceptado para un servidor.</summary>
    public static string KnownCertificatePath(string configFolder, ConnectionProfile connection) =>
        Path.Combine(configFolder, "freerdp", "server", $"{connection.Host.ToLowerInvariant()}_{connection.Port}.pem");

    private static IEnumerable<string> FoldersToShare(ConnectionProfile connection) => connection.DriveSharing switch
    {
        DriveSharing.All => ["/"],
        DriveSharing.Selected => connection.SharedFolders.Where(Directory.Exists),
        _ => [],
    };

    private static string ShareName(string folder, HashSet<string> used)
    {
        var name = new StringBuilder();
        foreach (var c in Path.GetFileName(folder.TrimEnd('/')))
            name.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        if (name.Length == 0)
            name.Append("equipo");

        var result = name.ToString();
        for (var i = 2; !used.Add(result); i++)
            result = $"{name}_{i}";
        return result;
    }

    private static string Printable(string text) => new([.. text.Select(c => char.IsControl(c) ? ' ' : c)]);
}
