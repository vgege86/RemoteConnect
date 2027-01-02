using System.Security.Cryptography;

namespace RemoteConnect.Core;

/// <summary>Contraseña maestra: cómo obtener su clave y un texto conocido cifrado con ella para comprobarla.</summary>
public sealed record MasterKey(int Iterations, byte[] Salt, string Check);

/// <summary>
/// Cifra las contraseñas guardadas. Con contraseña maestra se cifran primero con ella y después con el
/// protector del sistema, así que hacen falta las dos cosas para leerlas. En modo portable no hay protector del sistema, que las ataría a un
/// equipo, y la contraseña maestra es obligatoria.
/// </summary>
public sealed class SecretVault : ISecretProtector
{
    private const string CheckText = "RemoteConnect";

    private readonly ConnectionStore _store;
    private readonly ISecretProtector? _system;
    private AesProtector? _master;

    /// <param name="system"><c>null</c> en modo portable.</param>
    /// <exception cref="InvalidDataException">Los datos de la contraseña maestra están dañados.</exception>
    public SecretVault(ConnectionStore store, ISecretProtector? system)
    {
        _store = store;
        _system = system;
        if (store.Master is { Iterations: < 1 or > PasswordKey.MaxIterations })
            throw new InvalidDataException("Los datos de la contraseña maestra están dañados.");
    }

    public bool IsPortable => _system is null;

    /// <summary>Es obligatoria y aún no se ha puesto: no se pueden guardar contraseñas.</summary>
    public bool NeedsMasterPassword => IsPortable && !HasMasterPassword;

    public bool HasMasterPassword => _store.Master is not null;

    public bool IsLocked => HasMasterPassword && _master is null;

    /// <summary>Comprueba la contraseña maestra y, si es correcta, permite usar las guardadas.</summary>
    public bool Unlock(string password)
    {
        if (_store.Master is not { } master)
            return true;
        var protector = new AesProtector(PasswordKey.Derive(password, master.Salt, master.Iterations));
        if (protector.Unprotect(master.Check) != CheckText)
            return false;
        _master = protector;
        return true;
    }

    /// <summary>
    /// Pone, cambia o quita (<c>null</c>) la contraseña maestra: vuelve a cifrar todo y lo guarda en disco, sin dejar
    /// copia de la versión anterior. Si no se puede guardar, todo queda como estaba.
    /// </summary>
    /// <returns>Lo que tenía una contraseña que ya no se podía descifrar; se queda como estaba.</returns>
    public List<string> SetMasterPassword(string? password)
    {
        ThrowIfLocked();
        if (password is null && IsPortable)
            throw new InvalidOperationException("La contraseña maestra es obligatoria en modo portable.");
        MasterKey? master = null;
        AesProtector? protector = null;
        if (password is not null)
        {
            var salt = RandomNumberGenerator.GetBytes(PasswordKey.SaltSize);
            protector = new AesProtector(PasswordKey.Derive(password, salt, PasswordKey.Iterations));
            master = new MasterKey(PasswordKey.Iterations, salt, protector.Protect(CheckText));
        }

        var unreadable = new List<string>();
        Rewrite(master, protector, keepBackup: false, (name, stored) =>
        {
            if (Unprotect(stored) is { } secret)
                return Protect(secret, protector);
            unreadable.Add(name);
            return stored;
        });
        return unreadable;
    }

    /// <summary>Para quien ha olvidado la contraseña maestra: la quita y borra las contraseñas guardadas.</summary>
    public void Forget() => Rewrite(null, null, keepBackup: true, (_, _) => null);

    public string Protect(string secret)
    {
        ThrowIfLocked();
        return Protect(secret, _master);
    }

    public string? Unprotect(string protectedSecret)
    {
        ThrowIfLocked();
        if (_system is null)
            return _master?.Unprotect(protectedSecret);
        var secret = _system.Unprotect(protectedSecret);
        return secret is null || _master is null ? secret : _master.Unprotect(secret);
    }

    private string Protect(string secret, AesProtector? master)
    {
        if (_system is null && master is null)
            throw new InvalidOperationException("Sin contraseña maestra no se pueden guardar contraseñas en modo portable.");
        var result = master is null ? secret : master.Protect(secret);
        return _system is null ? result : _system.Protect(result);
    }

    private void Rewrite(MasterKey? master, AesProtector? protector, bool keepBackup, Func<string, string, string?> convert)
    {
        var previous = (_store.Master, _store.Backup, SyncLists: _store.SyncLists.ToList(), Credentials: _store.Credentials.ToList(), Connections: _store.Categories.ConvertAll(c => c.Connections.ToList()));
        Replace(_store.Credentials, _store.Credentials.ConvertAll(
            c => c.ProtectedPassword is { } stored ? c with { ProtectedPassword = convert(c.Name, stored) } : c));
        foreach (var category in _store.Categories)
        {
            Replace(category.Connections, category.Connections.ConvertAll(
                c => c.ProtectedPassword is { } stored ? c with { ProtectedPassword = convert(c.Name, stored) } : c));
        }

        if (_store.Backup is { ProtectedPassword: { } backup } settings)
            _store.Backup = settings with { ProtectedPassword = convert("Copia de seguridad", backup) };
        Replace(_store.SyncLists, _store.SyncLists.ConvertAll(
            l => l.ProtectedPassword is { } stored ? l with { ProtectedPassword = convert($"Lista «{l.Name}»", stored) } : l));
        _store.Master = master;
        try
        {
            _store.Save(keepBackup);
        }
        catch
        {
            _store.Master = previous.Master;
            _store.Backup = previous.Backup;
            Replace(_store.SyncLists, previous.SyncLists);
            Replace(_store.Credentials, previous.Credentials);
            for (var i = 0; i < previous.Connections.Count; i++)
                Replace(_store.Categories[i].Connections, previous.Connections[i]);
            throw;
        }

        _master = protector;
    }

    private static void Replace<T>(List<T> target, List<T> source)
    {
        target.Clear();
        target.AddRange(source);
    }

    private void ThrowIfLocked()
    {
        if (IsLocked)
            throw new InvalidOperationException("Falta la contraseña maestra.");
    }
}
