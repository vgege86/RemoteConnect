namespace RemoteConnect.Core;

/// <summary>Ficheros <c>.rdp</c> de Escritorio remoto.</summary>
public static class RdpFile
{
    public const string Extension = ".rdp";

    private const string CategoryName = "Importadas";

    /// <param name="files">Nombre y contenido; el formato no guarda el nombre de la conexión.</param>
    public static ForeignCollection Read(IEnumerable<(string Name, string Text)> files)
    {
        var result = new ForeignCollection.Builder();
        foreach (var (name, text) in files)
            Read(result, Path.GetFileNameWithoutExtension(name), text);
        return result.Build();
    }

    private static void Read(ForeignCollection.Builder result, string name, string text)
    {
        // Cada línea es «nombre:tipo:valor».
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Split(':', 3) is [var key, _, var value])
                values[key] = value.Trim();
        }

        string Get(string key) => values.GetValueOrDefault(key, "");
        bool Flag(string key, bool missing) => values.TryGetValue(key, out var value) ? value == "1" : missing;

        var (host, port) = ForeignCollection.SplitAddress(Get("full address"));
        // 1: siempre; 2: si no se llega directamente. Los demás valores son no usarla.
        var (gateway, gatewayPort) = Get("gatewayusagemethod") is "1" or "2"
            ? ForeignCollection.SplitAddress(Get("gatewayhostname")) : ("", null);

        var user = Get("username");
        var domain = Get("domain");
        var drives = Get("drivestoredirect").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Solo valen las unidades; «DynamicDrives» son las que se conecten después.
        var letters = drives.Select(d => d.TrimEnd('\\')).Where(d => d is [_, ':'] && char.IsAsciiLetter(d[0])).Select(d => d.ToUpperInvariant() + "\\").ToList();
        result.Add(CategoryName, new ConnectionProfile
        {
            Name = name,
            Host = host,
            Port = port ?? (int.TryParse(Get("server port"), out var number) ? number : ConnectionProfile.DefaultPort(ConnectionProtocol.Rdp)),
            GatewayHost = gateway,
            GatewayPort = gatewayPort ?? ConnectionProfile.DefaultGatewayPort,
            UserName = domain.Length > 0 && !user.Contains('\\') && !user.Contains('@') && user.Length > 0 ? $@"{domain}\{user}" : user,
            ShareClipboard = Flag("redirectclipboard", true),
            SharePrinters = Flag("redirectprinters", false),
            DriveSharing = drives.Contains("*") ? DriveSharing.All : letters.Count > 0 ? DriveSharing.Selected : DriveSharing.None,
            SharedFolders = letters,
        });
    }
}
