using System.Security.Cryptography;

namespace RemoteConnect.Core;

/// <summary>
/// Cifra con AES-256-GCM y una clave aleatoria guardada en un fichero que solo puede leer el usuario.
/// Se usa donde no hay DPAPI (Linux).
/// </summary>
public sealed class KeyFileProtector : ISecretProtector
{
    private readonly AesProtector _aes;

    /// <exception cref="InvalidDataException">El fichero de clave existe pero no es válido.</exception>
    public KeyFileProtector(string keyPath)
    {
        if (!File.Exists(keyPath))
            CreateKey(keyPath);

        var key = File.ReadAllBytes(keyPath);
        if (key.Length != AesProtector.KeySize)
            throw new InvalidDataException($"El fichero de clave «{keyPath}» está dañado.");
        _aes = new AesProtector(key);
    }

    public string Protect(string secret) => _aes.Protect(secret);

    public string? Unprotect(string protectedSecret) => _aes.Unprotect(protectedSecret);

    private static void CreateKey(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        stream.Write(RandomNumberGenerator.GetBytes(AesProtector.KeySize));
        stream.Flush(flushToDisk: true);
    }
}
