using System.Security.Cryptography;
using System.Text;

namespace RemoteConnect.Core;

/// <summary>
/// Cifra con AES-256-GCM y una clave aleatoria guardada en un fichero que solo puede leer el usuario.
/// Se usa donde no hay DPAPI (Linux).
/// </summary>
public sealed class KeyFileProtector : ISecretProtector
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    /// <exception cref="InvalidDataException">El fichero de clave existe pero no es válido.</exception>
    public KeyFileProtector(string keyPath)
    {
        if (!File.Exists(keyPath))
            CreateKey(keyPath);

        _key = File.ReadAllBytes(keyPath);
        if (_key.Length != KeySize)
            throw new InvalidDataException($"El fichero de clave «{keyPath}» está dañado.");
    }

    public string Protect(string secret)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        var result = new byte[NonceSize + TagSize + plain.Length];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize));
        return Convert.ToBase64String(result);
    }

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            var data = Convert.FromBase64String(protectedSecret);
            if (data.Length < NonceSize + TagSize)
                return null;
            var plain = new byte[data.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static void CreateKey(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        stream.Write(RandomNumberGenerator.GetBytes(KeySize));
        stream.Flush(flushToDisk: true);
    }
}
