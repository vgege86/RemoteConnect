using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteConnect.Core;

/// <summary>
/// Carpeta compartida (OneDrive, la red…) en la que vive una lista. Tiene una cabecera que no cambia y un fichero por equipo, que
/// solo escribe él: así dos equipos nunca modifican el mismo y no hay copias en conflicto. Todo lo demás va cifrado con una
/// clave sacada de la contraseña de la lista (PBKDF2-SHA256 + AES-256-GCM).
/// </summary>
public sealed class SyncFolder : IDisposable
{
    public const string HeaderName = "RemoteConnect.lista";
    public const string Extension = ".rcsync";
    public const int MinPasswordLength = 8;

    private const string FormatName = "RemoteConnect.Sync";
    private const int CurrentVersion = 1;
    private const int TagSize = 16;

    private readonly AesGcm _aes;
    private readonly Guid _id;

    /// <summary>Calcula la clave, que tarda un poco.</summary>
    public SyncFolder(Guid id, string path, string password, byte[] salt, int iterations)
    {
        if (iterations is < 1 or > PasswordKey.MaxIterations)
            throw new InvalidDataException("Los datos de la lista están dañados.");
        (_id, Path) = (id, path);
        _aes = new AesGcm(PasswordKey.Derive(password, salt, iterations), TagSize);
    }

    public string Path { get; }

    /// <summary>Crea una subcarpeta con el nombre de la lista.</summary>
    /// <exception cref="IOException">No se puede escribir o ya existe.</exception>
    public static SyncList Create(string parent, string name, bool everything, bool sharePasswords, string password)
    {
        if (!Directory.Exists(parent))
            throw new DirectoryNotFoundException($"No se encuentra la carpeta «{parent}».");
        var invalid = System.IO.Path.GetInvalidFileNameChars().Concat(":*?\"<>|/\\").ToHashSet();
        var folder = System.IO.Path.Combine(parent, "RemoteConnect - " + string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd('.', ' '));
        if (Directory.Exists(folder))
            throw new IOException($"Ya existe «{folder}». Si es tu lista, usa «Unirse a una…»; si no, elige otro nombre.");

        var list = new SyncList
        {
            Id = Guid.NewGuid(), Name = name, Folder = folder, Iterations = PasswordKey.Iterations,
            Salt = RandomNumberGenerator.GetBytes(PasswordKey.SaltSize), Everything = everything, SharePasswords = sharePasswords,
        };
        using var sync = new SyncFolder(list.Id, folder, password, list.Salt, list.Iterations);
        var info = sync.Encrypt(Serialize(new Info(name, everything, sharePasswords)));
        Directory.CreateDirectory(folder);
        WriteAtomically(System.IO.Path.Combine(folder, HeaderName),
            Serialize(new Header(FormatName, CurrentVersion, list.Id, list.Iterations, list.Salt, info)));
        return list;
    }

    /// <summary>Datos de la lista que hay en la carpeta, o en su única subcarpeta con una.</summary>
    /// <exception cref="IOException">No hay ninguna, no se puede leer o es de una versión posterior.</exception>
    /// <exception cref="InvalidDataException">Está dañada.</exception>
    /// <exception cref="CollectionPasswordException">La contraseña no es correcta.</exception>
    public static SyncList Open(string folder, string password)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"No se encuentra la carpeta «{folder}».");
        if (!File.Exists(System.IO.Path.Combine(folder, HeaderName)))
        {
            folder = Directory.GetDirectories(folder).Where(d => File.Exists(System.IO.Path.Combine(d, HeaderName))).ToList() is [var only]
                ? only : throw new FileNotFoundException("En esa carpeta no hay ninguna lista. Elige la que se llama «RemoteConnect - …».");
        }

        var header = ReadHeader(folder);
        using var sync = new SyncFolder(header.Id, folder, password, header.Salt, header.Iterations);
        Info info;
        try
        {
            info = Deserialize<Info>(sync.Decrypt(header.Info));
        }
        catch (CryptographicException)
        {
            throw new CollectionPasswordException("La contraseña de la lista no es correcta.");
        }

        return new SyncList
        {
            Id = header.Id, Name = info.Name, Folder = folder, Iterations = header.Iterations, Salt = header.Salt,
            Everything = info.Everything, SharePasswords = info.SharePasswords,
        };
    }

    /// <summary>Cambia cuando algún equipo ha escrito algo.</summary>
    /// <param name="ownFile">El de este equipo, que no cuenta.</param>
    /// <exception cref="IOException">La carpeta no está disponible.</exception>
    public string GetSignature(string ownFile) => string.Join('|', GetFiles().Where(f => f.Name != ownFile).Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));

    /// <summary>Lo que ha escrito cada equipo, por nombre de fichero.</summary>
    /// <param name="unreadable">Ficheros a medio copiar o dañados; se volverá a intentar.</param>
    /// <exception cref="IOException">La carpeta no está disponible o algún equipo usa una versión posterior.</exception>
    /// <exception cref="InvalidDataException">Es otra lista o está dañada.</exception>
    public Dictionary<string, SyncDocument> Read(out List<string> unreadable)
    {
        if (ReadHeader(Path).Id != _id)
            throw new InvalidDataException($"En «{Path}» hay ahora otra lista.");
        unreadable = [];
        var documents = new Dictionary<string, SyncDocument>();
        foreach (var file in GetFiles())
        {
            try
            {
                var envelope = Deserialize<Envelope>(File.ReadAllBytes(file.FullName));
                if (envelope.Version > CurrentVersion)
                    throw new NewerVersionException();
                documents.Add(file.Name, Deserialize<SyncDocument>(Decrypt(envelope.Content)).Check());
            }
            catch (NewerVersionException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
            {
                unreadable.Add(file.Name);
            }
        }

        return documents;
    }

    /// <exception cref="IOException">No se puede escribir.</exception>
    public void Write(string fileName, SyncDocument document)
    {
        // No se crea: si falta un USB o una carpeta de red, acabaría en el disco local sin que se note.
        if (!Directory.Exists(Path))
            throw Missing();
        WriteAtomically(System.IO.Path.Combine(Path, fileName), Serialize(new Envelope(CurrentVersion, Encrypt(Serialize(document)))));
    }

    /// <summary>Lo que este equipo guarda para sí; <c>null</c> si no existe o no se entiende.</summary>
    /// <exception cref="IOException">No se puede leer.</exception>
    public SyncState? LoadState(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var state = Deserialize<SyncState>(Decrypt(Deserialize<Envelope>(File.ReadAllBytes(path)).Content));
            state.Document.Check();
            return state;
        }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
        {
            return null;
        }
    }

    public void SaveState(string path, SyncState state) =>
        WriteAtomically(path, Serialize(new Envelope(CurrentVersion, Encrypt(Serialize(state)))));

    public void Dispose() => _aes.Dispose();

    private static Header ReadHeader(string folder)
    {
        var path = System.IO.Path.Combine(folder, HeaderName);
        if (!File.Exists(path))
            throw new DirectoryNotFoundException($"No se encuentra la lista en «{folder}».");
        var header = Deserialize<Header>(File.ReadAllBytes(path));
        return header.Format != FormatName ? throw Damaged()
            : header.Version > CurrentVersion ? throw new NewerVersionException()
            : header;
    }

    private List<FileInfo> GetFiles() => Directory.Exists(Path)
        ? [.. new DirectoryInfo(Path).GetFiles("*" + Extension).OrderBy(f => f.Name, StringComparer.Ordinal)]
        : throw Missing();

    private DirectoryNotFoundException Missing() => new($"No se encuentra la carpeta «{Path}».");

    private Encrypted Encrypt(byte[] plain)
    {
        var (nonce, tag, data) = (RandomNumberGenerator.GetBytes(12), new byte[TagSize], new byte[plain.Length]);
        // Con el identificador de la lista, un fichero de otra no vale aunque tenga la misma clave.
        lock (_aes)
            _aes.Encrypt(nonce, plain, data, tag, _id.ToByteArray());
        return new Encrypted(nonce, tag, data);
    }

    /// <exception cref="CryptographicException">La clave no es la buena o lo han modificado.</exception>
    private byte[] Decrypt(Encrypted encrypted)
    {
        if (encrypted.Nonce.Length != 12 || encrypted.Tag.Length != TagSize)
            throw new CryptographicException();
        var plain = new byte[encrypted.Data.Length];
        lock (_aes)
            _aes.Decrypt(encrypted.Nonce, encrypted.Data, encrypted.Tag, plain, _id.ToByteArray());
        return plain;
    }

    private static void WriteAtomically(string path, byte[] content)
    {
        var temp = path + ".tmp";
        // Con los permisos normales: en una carpeta de red los demás tienen que poder leerlo, y va cifrado.
        using (var stream = File.Create(temp))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    internal static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Compact);

    /// <exception cref="InvalidDataException">Está dañado.</exception>
    private static T Deserialize<T>(byte[] content)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(content, JsonDefaults.Options) ?? throw Damaged();
        }
        catch (JsonException ex)
        {
            throw Damaged(ex);
        }
    }

    private static InvalidDataException Damaged(Exception? inner = null) => new("El fichero de la lista está dañado.", inner);

    private static readonly JsonSerializerOptions Compact = new(JsonDefaults.Options) { WriteIndented = false };

    private sealed class NewerVersionException() : IOException("La lista se usa con una versión más reciente de RemoteConnect: actualiza la de este equipo.");

    private sealed record Header(string Format, int Version, Guid Id, int Iterations, byte[] Salt, Encrypted Info);

    private sealed record Info(string Name, bool Everything, bool SharePasswords);

    private sealed record Envelope(int Version, Encrypted Content);

    private sealed record Encrypted(byte[] Nonce, byte[] Tag, byte[] Data);
}
