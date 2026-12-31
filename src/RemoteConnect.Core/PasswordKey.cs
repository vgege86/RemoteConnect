using System.Security.Cryptography;
using System.Text;

namespace RemoteConnect.Core;

/// <summary>Claves de cifrado que salen de una contraseña (PBKDF2-SHA256).</summary>
internal static class PasswordKey
{
    public const int Iterations = 600_000;
    public const int MaxIterations = 10_000_000;
    public const int SaltSize = 16;

    public static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, AesProtector.KeySize);
}
