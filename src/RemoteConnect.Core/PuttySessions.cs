using System.Globalization;

namespace RemoteConnect.Core;

/// <summary>Sesiones guardadas de PuTTY: de este equipo o de un <c>.reg</c> exportado del Registro de Windows.</summary>
public static class PuttySessions
{
    public const string RegistryPath = @"Software\SimonTatham\PuTTY\Sessions";

    private const string CategoryName = "PuTTY";

    public static bool IsRegistryFile(string text) =>
        text.StartsWith("Windows Registry Editor", StringComparison.Ordinal) || text.StartsWith("REGEDIT4", StringComparison.Ordinal);

    /// <param name="sessions">Nombre, tal como lo codifica PuTTY, y valores.</param>
    public static ForeignCollection Read(IEnumerable<(string Name, IReadOnlyDictionary<string, string> Values)> sessions)
    {
        var result = new ForeignCollection.Builder();
        foreach (var (encoded, values) in sessions)
        {
            var name = Uri.UnescapeDataString(encoded);
            var address = values.GetValueOrDefault("HostName", "").Trim();
            // Sin equipo es una plantilla, como «Default Settings».
            if (address.Length == 0)
                continue;
            if (values.GetValueOrDefault("Protocol", "ssh") is var protocol and not "ssh")
            {
                result.Skipped.Add($"{name}: es de tipo {protocol}.");
                continue;
            }

            var at = address.LastIndexOf('@');
            result.Add(CategoryName, new ConnectionProfile
            {
                Protocol = ConnectionProtocol.Ssh,
                Name = name,
                Host = address[(at + 1)..],
                Port = int.TryParse(values.GetValueOrDefault("PortNumber"), out var port) ? port : ConnectionProfile.DefaultPort(ConnectionProtocol.Ssh),
                UserName = at > 0 ? address[..at] : values.GetValueOrDefault("UserName", "").Trim(),
                PrivateKeyPath = values.GetValueOrDefault("PublicKeyFile", ""),
            });
        }

        return result.Build();
    }

    public static ForeignCollection ReadRegistryFile(string text)
    {
        var sessions = new List<(string, IReadOnlyDictionary<string, string>)>();
        Dictionary<string, string>? current = null;
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var index = line.IndexOf(RegistryPath + @"\", StringComparison.OrdinalIgnoreCase);
                current = null;
                if (index > 0)
                    sessions.Add((line[(index + RegistryPath.Length + 1)..^1], current = []));
            }
            else if (current is not null && line.StartsWith('"') && line.IndexOf("\"=", StringComparison.Ordinal) is > 0 and var end)
            {
                var value = line[(end + 2)..];
                if (value.StartsWith('"') && value.EndsWith('"') && value.Length > 1)
                    current[line[1..end]] = value[1..^1].Replace("\\\"", "\"").Replace(@"\\", @"\");
                else if (value.StartsWith("dword:", StringComparison.Ordinal) && uint.TryParse(value[6..], NumberStyles.HexNumber, null, out var number))
                    current[line[1..end]] = number.ToString(CultureInfo.InvariantCulture);
            }
        }

        return Read(sessions);
    }

    /// <summary>Carpeta de PuTTY en Linux: un fichero por sesión, con líneas <c>nombre=valor</c>.</summary>
    public static ForeignCollection ReadFolder(string folder)
    {
        if (!Directory.Exists(folder))
            return Read([]);
        return Read(Directory.GetFiles(folder).Select(file => (Path.GetFileName(file), (IReadOnlyDictionary<string, string>)
            File.ReadLines(file).Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.Last()[1]))));
    }
}
