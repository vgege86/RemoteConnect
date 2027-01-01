namespace RemoteConnect.Core;

public enum ConnectionProtocol
{
    Rdp,
    Vnc,
    Ssh,

    /// <summary>Página de administración, que se abre en el navegador.</summary>
    Web,
}

public enum ResolutionMode
{
    /// <summary>La resolución remota sigue al tamaño de la ventana local.</summary>
    Adaptive,

    /// <summary>Resolución fija; la imagen se escala para caber en la ventana.</summary>
    Fixed,
}

public enum DriveSharing
{
    None,
    All,
    Selected,
}

/// <summary>Una máquina a la que conectarse.</summary>
public sealed record ConnectionProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ConnectionProtocol Protocol { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";

    /// <summary>Texto libre del usuario; no va cifrado.</summary>
    public string Notes { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = DefaultPort(ConnectionProtocol.Rdp);

    /// <summary>Tal como se escribe: <c>usuario</c>, <c>DOMINIO\usuario</c> o <c>usuario@dominio</c>.</summary>
    public string UserName { get; init; } = "";

    /// <summary>Contraseña cifrada con <see cref="ISecretProtector"/>; nunca en claro.</summary>
    public string? ProtectedPassword { get; init; }

    /// <summary>
    /// Credencial compartida que sustituye a <see cref="UserName"/> y <see cref="ProtectedPassword"/>;
    /// véase <see cref="ConnectionStore.Resolve"/>.
    /// </summary>
    public Guid? CredentialId { get; init; }

    /// <summary>SSH: clave privada con la que identificarse; la contraseña guardada es entonces la de la clave.</summary>
    public string PrivateKeyPath { get; init; } = "";

    /// <summary>Conexión SSH a través de la que se llega al equipo; <c>null</c> para conectar directamente.</summary>
    public Guid? TunnelId { get; init; }

    /// <summary>RDP: puerta de enlace de Escritorio remoto; vacía para no usarla.</summary>
    public string GatewayHost { get; init; } = "";

    public int GatewayPort { get; init; } = DefaultGatewayPort;

    /// <summary>Credencial compartida para la puerta de enlace; <c>null</c> para entrar con la cuenta del equipo.</summary>
    public Guid? GatewayCredentialId { get; init; }

    /// <summary>Web: usar <c>https</c> en lugar de <c>http</c>.</summary>
    public bool WebSecure { get; init; } = true;

    /// <summary>Web: lo que sigue al equipo y al puerto, desde la barra; vacío para la página principal.</summary>
    public string WebPath { get; init; } = "";

    /// <summary>VNC: ver sin enviar teclado ni ratón.</summary>
    public bool ViewOnly { get; init; }

    public bool ShareClipboard { get; init; } = true;
    public bool SharePrinters { get; init; }
    public DriveSharing DriveSharing { get; init; }

    /// <summary>
    /// Carpetas compartidas con <see cref="DriveSharing.Selected"/>. En Windows solo valen unidades (<c>D:\</c>);
    /// las que no existan en el equipo local se ignoran al conectar.
    /// </summary>
    public IReadOnlyList<string> SharedFolders { get; init; } = [];

    public ResolutionMode ResolutionMode { get; init; }
    public int FixedWidth { get; init; } = 1920;
    public int FixedHeight { get; init; } = 1080;

    /// <summary>Avisar si no se puede verificar la identidad (certificado) del servidor.</summary>
    public bool VerifyServer { get; init; } = true;

    /// <summary>Enviar Alt+Tab, Win, etc. al equipo remoto en lugar de al local.</summary>
    public bool SendWindowsKeys { get; init; }

    /// <summary>Aparece también en el grupo de favoritos; es una preferencia de este equipo y no se exporta.</summary>
    public bool Favorite { get; init; }

    /// <summary>Para encender el equipo por red; vacía si no se usa.</summary>
    public string MacAddress { get; init; } = "";

    public string Address => Protocol == ConnectionProtocol.Web ? GetWebUrl(Host, Port) : Port == DefaultPort(Protocol) ? Host : Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public const int DefaultGatewayPort = 443;

    public bool UsesGateway => Protocol == ConnectionProtocol.Rdp && GatewayHost.Length > 0;

    public static int DefaultPort(ConnectionProtocol protocol) => protocol switch
    {
        ConnectionProtocol.Vnc => 5900,
        ConnectionProtocol.Ssh => 22,
        ConnectionProtocol.Web => 443,
        _ => 3389,
    };

    /// <summary>Dirección de la página a través de <paramref name="host"/>, que con un túnel no es el equipo.</summary>
    public string GetWebUrl(string host, int port) =>
        (WebSecure ? "https://" : "http://") + (host.Contains(':') ? $"[{host}]" : host) + (port == (WebSecure ? 443 : 80) ? "" : $":{port}") + WebPath;

    /// <summary>La conexión con el equipo, el puerto y la ruta de una dirección web; <c>null</c> si no es válida.</summary>
    public ConnectionProfile? WithWebAddress(string address) =>
        Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0
            ? this with
            {
                Host = uri.IdnHost, Port = uri.Port, WebSecure = uri.Scheme == "https",
                WebPath = uri.PathAndQuery + uri.Fragment is var path && path == "/" ? "" : path,
            }
            : null;

    /// <summary>Devuelve el primer problema que impide guardar o importar la conexión, o <c>null</c>.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "El nombre es obligatorio.";
        if (string.IsNullOrWhiteSpace(Host))
            return "El equipo es obligatorio.";
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown)
            return $"«{Host}» no es un nombre de equipo ni una dirección IP válidos.";
        // Un salto de línea colaría opciones adicionales en los argumentos de FreeRDP.
        if (UserName.Any(char.IsControl) || SharedFolders.Any(f => f is null || f.Any(char.IsControl)))
            return "El usuario o las carpetas compartidas contienen caracteres no válidos.";
        if (Port is < 1 or > 65535)
            return "El puerto debe estar entre 1 y 65535.";
        // La abre el navegador: la ruta de un fichero ajeno no debe poder cambiar de equipo ni de programa.
        if (Protocol == ConnectionProtocol.Web && ((WebPath.Length > 0 && WebPath[0] is not ('/' or '?' or '#'))
            || WebPath.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '\\') || WithWebAddress(GetWebUrl(Host, Port)) is null))
            return "La dirección web no es válida.";
        if (UsesGateway)
        {
            if (Uri.CheckHostName(GatewayHost) == UriHostNameType.Unknown)
                return $"«{GatewayHost}» no es un nombre válido para la puerta de enlace.";
            if (GatewayPort is < 1 or > 65535)
                return "El puerto de la puerta de enlace debe estar entre 1 y 65535.";
            if (TunnelId is not null)
                return "Elige entre el túnel SSH y la puerta de enlace: no se pueden usar a la vez.";
        }

        if (Protocol == ConnectionProtocol.Ssh && CredentialId is null && string.IsNullOrWhiteSpace(UserName))
            return "SSH necesita un usuario.";
        if (MacAddress.Length > 0 && WakeOnLan.ParseMac(MacAddress) is null)
            return "La dirección MAC debe tener 12 dígitos hexadecimales, como 00:1A:2B:3C:4D:5E.";
        if (DriveSharing == DriveSharing.Selected && SharedFolders.Any(f => f.Contains(',')))
            return "Las carpetas compartidas no pueden tener comas en la ruta.";
        if (ResolutionMode == ResolutionMode.Fixed && (FixedWidth is < 200 or > 8192 || FixedHeight is < 200 or > 8192))
            return "La resolución fija debe estar entre 200 y 8192 píxeles.";
        return null;
    }

    /// <summary>La conexión con el usuario y la contraseña de la credencial, ya sin referencia a ella.</summary>
    public ConnectionProfile WithCredential(Credential credential) =>
        this with { CredentialId = null, UserName = credential.UserName, ProtectedPassword = credential.ProtectedPassword };

    public bool HasSameGateway(ConnectionProfile other) =>
        string.Equals(GatewayHost, other.GatewayHost, StringComparison.OrdinalIgnoreCase)
        && (GatewayHost.Length == 0 || GatewayPort == other.GatewayPort);

    /// <summary>Mismo destino, camino y cuenta: una contraseña guardada para uno sirve para el otro.</summary>
    public bool HasSameTarget(ConnectionProfile other) =>
        Protocol == other.Protocol
        && Port == other.Port
        && TunnelId == other.TunnelId
        && (Protocol != ConnectionProtocol.Web || WebSecure == other.WebSecure)
        && HasSameGateway(other)
        && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(UserName, other.UserName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Agrupación de conexiones: un cliente, «Servidores internos», etc.</summary>
public sealed class Category
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<ConnectionProfile> Connections { get; init; } = [];
}
