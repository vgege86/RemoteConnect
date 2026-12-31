using System.Text;
using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

/// <summary>Sustituto de DPAPI: reversible y ligado a un «usuario».</summary>
internal sealed class FakeProtector(string user = "yo") : ISecretProtector
{
    public string Protect(string secret) => $"{user}:{Convert.ToBase64String(Encoding.UTF8.GetBytes(secret))}";

    public string? Unprotect(string protectedSecret) =>
        protectedSecret.StartsWith(user + ":", StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(Convert.FromBase64String(protectedSecret[(user.Length + 1)..]))
            : null;
}

public abstract class TempFolderTest : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("remoteconnect-tests");

    protected string Folder => _folder.FullName;

    protected string StorePath => Path.Combine(Folder, "sub", "connections.json");

    public void Dispose()
    {
        _folder.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }
}
