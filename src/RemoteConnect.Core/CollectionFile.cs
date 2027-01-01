using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteConnect.Core;

public sealed record ExportedConnection(ConnectionProfile Connection, string? Password = null);

public sealed record ExportedCategory(string Name, List<ExportedConnection> Connections);

public sealed record ExportedCredential(Credential Credential, string? Password = null);

public sealed record ExportedCollection(
    List<ExportedCategory> Categories, List<ExportedCredential>? Credentials = null, List<SavedCommand>? Commands = null);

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
    private const int CurrentVersion = 5;

    /// <summary>La última que entiende todo menos las conexiones web.</summary>
    private const int VersionWithoutWeb = 4;

    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <param name="categories">Categorías que exportar.</param>
    /// <param name="credentials">Credenciales compartidas; solo se incluyen las que usan las conexiones exportadas.</param>
    /// <param name="protector">Para descifrar las credenciales guardadas.</param>
    /// <param name="password">Contraseña de la colección; <c>null</c> para exportar sin credenciales.</param>
    /// <param name="unreadable">Conexiones y credenciales cuya contraseña guardada no se ha podido descifrar.</param>
    /// <param name="commands">Comandos guardados que incluir.</param>
    public static byte[] Export(
        IEnumerable<Category> categories, IEnumerable<Credential> credentials, ISecretProtector protector, string? password,
        out List<string> unreadable, IEnumerable<SavedCommand>? commands = null) =>
        Encode(Collect(categories, credentials, password is null ? null : protector, out unreadable, commands), password);

    /// <summary>Reúne lo que se va a exportar, con las contraseñas en claro.</summary>
    /// <param name="protector"><c>null</c> para dejar fuera las contraseñas.</param>
    public static ExportedCollection Collect(
        IEnumerable<Category> categories, IEnumerable<Credential> credentials, ISecretProtector? protector,
        out List<string> unreadable, IEnumerable<SavedCommand>? commands = null)
    {
        var failed = new List<string>();
        var exported = categories.Select(c => new ExportedCategory(c.Name, [.. c.Connections.Select(ToExported)])).ToList();
        var used = exported.SelectMany(c => c.Connections).SelectMany(c => new[] { c.Connection.CredentialId, c.Connection.GatewayCredentialId }).ToHashSet();
        var shared = credentials.Where(c => used.Contains(c.Id))
            .Select(c => new ExportedCredential(c with { ProtectedPassword = null }, Reveal(c.ProtectedPassword, c.Name))).ToList();
        unreadable = failed;
        return new ExportedCollection(exported, shared, commands?.ToList() is { Count: > 0 } list ? list : null);

        ExportedConnection ToExported(ConnectionProfile connection) =>
            new(connection with { ProtectedPassword = null, Favorite = false }, Reveal(connection.ProtectedPassword, connection.Name));

        string? Reveal(string? stored, string name)
        {
            if (protector is null || stored is null)
                return null;
            var secret = protector.Unprotect(stored);
            if (secret is null)
                failed.Add(name);
            return secret;
        }
    }

    /// <param name="password"><c>null</c> para dejarlo legible; entonces no debe llevar contraseñas.</param>
    public static byte[] Encode(ExportedCollection collection, string? password)
    {
        // Así las versiones anteriores pueden seguir abriendo lo que entienden.
        var version = collection.Categories.Exists(c => c.Connections.Exists(e => e.Connection.Protocol == ConnectionProtocol.Web))
            ? CurrentVersion : VersionWithoutWeb;
        if (password is null)
            return Serialize(new Envelope(FormatName, version, collection.Categories, collection.Credentials, collection.Commands));

        var plain = Serialize(collection);
        var salt = RandomNumberGenerator.GetBytes(PasswordKey.SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(PasswordKey.Derive(password, salt, PasswordKey.Iterations), TagSize))
            aes.Encrypt(nonce, plain, data, tag);
        CryptographicOperations.ZeroMemory(plain);

        return Serialize(new Envelope(FormatName, version, Encrypted: new Encrypted(PasswordKey.Iterations, salt, nonce, tag, data)));
    }

    public static bool IsEncrypted(byte[] content) => ReadEnvelope(content).Encrypted is not null;

    /// <exception cref="InvalidDataException">No es una colección válida.</exception>
    /// <exception cref="CollectionPasswordException">Falta la contraseña o no es correcta.</exception>
    public static ExportedCollection Import(byte[] content, string? password)
    {
        var envelope = ReadEnvelope(content);
        var collection = envelope.Encrypted is { } encrypted ? Decrypt(encrypted, password, envelope.Version)
            : envelope.Categories is { } plain ? new ExportedCollection(plain, envelope.Credentials, envelope.Commands)
            : null;
        // El deserializador garantiza las propiedades no nulas, pero no los elementos de las listas.
        if (collection is null || collection.Categories.Exists(c => c is null || c.Connections.Exists(e => e is null))
            || collection.Credentials?.Exists(c => c is null) == true || collection.Commands?.Exists(c => c is null) == true)
            throw Invalid();

        foreach (var command in collection.Commands ?? [])
        {
            if (command.Validate() is { } problem)
                throw new InvalidDataException($"El comando «{command.Name}» no es válido: {problem}");
        }

        var credentials = new Dictionary<Guid, Credential>();
        foreach (var (credential, _) in collection.Credentials ?? [])
        {
            if (credential.Validate() is { } problem)
                throw new InvalidDataException($"La credencial «{credential.Name}» no es válida: {problem}");
            if (!credentials.TryAdd(credential.Id, credential))
                throw Invalid();
        }

        foreach (var category in collection.Categories)
        {
            if (string.IsNullOrWhiteSpace(category.Name))
                throw new InvalidDataException("La colección contiene una categoría sin nombre.");
            foreach (var (connection, _) in category.Connections)
            {
                if (connection.Validate() is { } problem)
                    throw new InvalidDataException($"La conexión «{connection.Name}» no es válida: {problem}");
                // Sin comprobarlo, la conexión podría acabar usando una credencial que ya esté en este equipo.
                if ((connection.CredentialId is { } id && !credentials.ContainsKey(id))
                    || (connection.GatewayCredentialId is { } gateway && !credentials.ContainsKey(gateway)))
                    throw new InvalidDataException($"La conexión «{connection.Name}» no es válida: falta su credencial compartida.");
            }
        }

        return collection;
    }

    private static ExportedCollection? Decrypt(Encrypted encrypted, string? password, int version)
    {
        if (string.IsNullOrEmpty(password))
            throw new CollectionPasswordException("La colección está protegida con contraseña.");
        if (encrypted.Iterations is < 1 or > PasswordKey.MaxIterations
            || encrypted.Nonce.Length != NonceSize || encrypted.Tag.Length != TagSize)
            throw Invalid();

        var plain = new byte[encrypted.Data.Length];
        try
        {
            using var aes = new AesGcm(PasswordKey.Derive(password, encrypted.Salt, encrypted.Iterations), TagSize);
            aes.Decrypt(encrypted.Nonce, encrypted.Data, encrypted.Tag, plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new CollectionPasswordException("La contraseña no es correcta o el fichero ha sido modificado.");
        }

        // Antes de la versión 4 no había credenciales compartidas: solo la lista de categorías.
        var collection = version >= 4 ? Deserialize<ExportedCollection>(plain)
            : Deserialize<List<ExportedCategory>>(plain) is { } categories ? new ExportedCollection(categories)
            : null;
        CryptographicOperations.ZeroMemory(plain);
        return collection;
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
        string Format, int Version, List<ExportedCategory>? Categories = null, List<ExportedCredential>? Credentials = null,
        List<SavedCommand>? Commands = null, Encrypted? Encrypted = null);

    private sealed record Encrypted(int Iterations, byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Data);
}
