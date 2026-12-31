using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteConnect.Core;

public sealed record ExportedConnection(ConnectionProfile Connection, string? Password = null);

public sealed record ExportedCategory(string Name, List<ExportedConnection> Connections);

/// <summary>Se necesita una contraseña para abrir la colección, o la indicada no es correcta.</summary>
public sealed class CollectionPasswordException(string message) : Exception(message);

/// <summary>
/// Fichero <c>.rconnect</c> para llevar conexiones de un equipo a otro. Sin contraseña es JSON legible y
/// no incluye credenciales; con contraseña va cifrado entero (PBKDF2-SHA256 + AES-256-GCM) y sí las incluye.
/// </summary>
public static class CollectionFile
{
    public const string Extension = ".rconnect";

    private const string FormatName = "RemoteConnect.Collection";
    private const int CurrentVersion = 3;
    private const int Iterations = 600_000;
    private const int MaxIterations = 10_000_000;
    private const int KeySize = 32;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <param name="categories">Categorías que exportar.</param>
    /// <param name="protector">Para descifrar las credenciales guardadas.</param>
    /// <param name="password">Contraseña de la colección; <c>null</c> para exportar sin credenciales.</param>
    /// <param name="unreadable">Conexiones cuya contraseña guardada no se ha podido descifrar.</param>
    public static byte[] Export(
        IEnumerable<Category> categories, ISecretProtector protector, string? password, out List<string> unreadable)
    {
        var failed = new List<string>();
        var exported = categories.Select(c => new ExportedCategory(c.Name, [.. c.Connections.Select(ToExported)])).ToList();
        unreadable = failed;

        if (password is null)
            return Serialize(new Envelope(FormatName, CurrentVersion, exported, null));

        var plain = Serialize(exported);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(DeriveKey(password, salt, Iterations), TagSize))
            aes.Encrypt(nonce, plain, data, tag);
        CryptographicOperations.ZeroMemory(plain);

        return Serialize(new Envelope(FormatName, CurrentVersion, null, new Encrypted(Iterations, salt, nonce, tag, data)));

        ExportedConnection ToExported(ConnectionProfile connection)
        {
            string? secret = null;
            if (password is not null && connection.ProtectedPassword is { } stored)
            {
                secret = protector.Unprotect(stored);
                if (secret is null)
                    failed.Add(connection.Name);
            }

            return new ExportedConnection(connection with { ProtectedPassword = null }, secret);
        }
    }

    public static bool IsEncrypted(byte[] content) => ReadEnvelope(content).Encrypted is not null;

    /// <exception cref="InvalidDataException">No es una colección válida.</exception>
    /// <exception cref="CollectionPasswordException">Falta la contraseña o no es correcta.</exception>
    public static List<ExportedCategory> Import(byte[] content, string? password)
    {
        var envelope = ReadEnvelope(content);
        var categories = envelope.Encrypted is { } encrypted ? Decrypt(encrypted, password) : envelope.Categories;
        // El deserializador garantiza las propiedades no nulas, pero no los elementos de las listas.
        if (categories is null || categories.Exists(c => c is null || c.Connections.Exists(e => e is null)))
            throw Invalid();

        foreach (var category in categories)
        {
            if (string.IsNullOrWhiteSpace(category.Name))
                throw new InvalidDataException("La colección contiene una categoría sin nombre.");
            foreach (var (connection, _) in category.Connections)
            {
                if (connection.Validate() is { } problem)
                    throw new InvalidDataException($"La conexión «{connection.Name}» no es válida: {problem}");
            }
        }

        return categories;
    }

    private static List<ExportedCategory>? Decrypt(Encrypted encrypted, string? password)
    {
        if (string.IsNullOrEmpty(password))
            throw new CollectionPasswordException("La colección está protegida con contraseña.");
        if (encrypted.Iterations is < 1 or > MaxIterations
            || encrypted.Nonce.Length != NonceSize || encrypted.Tag.Length != TagSize)
            throw Invalid();

        var plain = new byte[encrypted.Data.Length];
        try
        {
            using var aes = new AesGcm(DeriveKey(password, encrypted.Salt, encrypted.Iterations), TagSize);
            aes.Decrypt(encrypted.Nonce, encrypted.Data, encrypted.Tag, plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new CollectionPasswordException("La contraseña no es correcta o el fichero ha sido modificado.");
        }

        var categories = Deserialize<List<ExportedCategory>>(plain);
        CryptographicOperations.ZeroMemory(plain);
        return categories;
    }

    private static Envelope ReadEnvelope(byte[] content)
    {
        var envelope = Deserialize<Envelope>(content);
        if (envelope?.Format != FormatName)
            throw Invalid();
        if (envelope.Version > CurrentVersion)
            throw new InvalidDataException("La colección es de una versión más reciente de RemoteConnect.");
        return envelope;
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, KeySize);

    private static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonDefaults.Options);

    private static T? Deserialize<T>(byte[] content)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(content, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw Invalid(ex);
        }
    }

    private static InvalidDataException Invalid(Exception? inner = null) =>
        new("El fichero no es una colección de RemoteConnect válida.", inner);

    private sealed record Envelope(
        string Format, int Version, List<ExportedCategory>? Categories = null, Encrypted? Encrypted = null);

    private sealed record Encrypted(int Iterations, byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Data);
}
