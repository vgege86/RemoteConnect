using System.Text.Json;

namespace RemoteConnect.Core;

public enum HostKeyStatus
{
    Trusted,
    Unknown,
    Changed,
}

/// <summary>Huellas de los servidores SSH en los que confía el usuario.</summary>
public sealed class HostKeyStore(string path)
{
    /// <exception cref="InvalidDataException">El fichero está dañado.</exception>
    public HostKeyStatus Check(string host, int port, string fingerprint) =>
        !Load().TryGetValue(KeyFor(host, port), out var known) ? HostKeyStatus.Unknown
        : known == fingerprint ? HostKeyStatus.Trusted
        : HostKeyStatus.Changed;

    public void Trust(string host, int port, string fingerprint)
    {
        var hosts = Load();
        hosts[KeyFor(host, port)] = fingerprint;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(hosts, JsonDefaults.Options));
        File.Move(temp, path, overwrite: true);
    }

    private static string KeyFor(string host, int port) => $"[{host.ToLowerInvariant()}]:{port}";

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(path))
            return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path), JsonDefaults.Options) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"El fichero de servidores conocidos «{path}» está dañado.", ex);
        }
    }
}
