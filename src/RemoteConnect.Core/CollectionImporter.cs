namespace RemoteConnect.Core;

/// <summary>Qué hacer con una conexión importada cuyo nombre ya existe en la misma categoría.</summary>
public enum DuplicateAction
{
    KeepBoth,
    Replace,
    Skip,
}

public sealed record ImportResult(int Added, int Replaced, int Skipped);

public static class CollectionImporter
{
    public static int CountDuplicates(ConnectionStore store, IEnumerable<ExportedCategory> categories) =>
        categories.Sum(category => category.Connections.Count(
            c => FindByName(store.FindCategory(category.Name), c.Connection.Name) is not null));

    /// <summary>Mezcla la colección en <paramref name="store"/>; no la guarda en disco.</summary>
    public static ImportResult Merge(
        ConnectionStore store, ExportedCollection collection, ISecretProtector protector, DuplicateAction onDuplicate)
    {
        int added = 0, replaced = 0, skipped = 0;
        var pending = new List<(Category Target, ExportedConnection Source, ConnectionProfile? Current)>();
        var ids = new Dictionary<Guid, Guid>();
        var credentials = (collection.Credentials ?? []).ToDictionary(c => c.Credential.Id);
        var credentialIds = new Dictionary<Guid, Guid>();
        foreach (var category in collection.Categories)
        {
            var target = store.GetOrAddCategory(category.Name);
            // Solo cuentan como duplicadas las que ya estaban antes de importar.
            var existing = target.Connections.ToList();
            foreach (var source in category.Connections)
            {
                var current = onDuplicate == DuplicateAction.KeepBoth ? null : existing.Find(c => SameName(c.Name, source.Connection.Name));
                pending.Add((target, source, current));
                ids[source.Connection.Id] = current?.Id ?? Guid.NewGuid();
            }
        }

        foreach (var (target, (imported, password), current) in pending)
        {
            if (current is not null && onDuplicate == DuplicateAction.Skip)
            {
                skipped++;
                continue;
            }

            var protectedPassword = string.IsNullOrEmpty(password) ? null : protector.Protect(password);
            var incoming = imported with
            {
                Id = ids[imported.Id],
                ProtectedPassword = protectedPassword,
                Favorite = current?.Favorite ?? false,
                Notes = imported.Notes.Length > 0 ? imported.Notes : current?.Notes ?? "",
                // Un túnel que no viene en el fichero se deja tal cual: es mejor que falle y avise a que se
                // conecte directamente a otro equipo con la misma dirección.
                TunnelId = imported.TunnelId is { } tunnel ? ids.GetValueOrDefault(tunnel, tunnel) : null,
            };

            // Como con la contraseña: la cuenta guardada para la puerta de enlace solo se conserva si sigue siendo la misma.
            if (incoming.GatewayCredentialId is { } gateway)
            {
                incoming = incoming with
                {
                    GatewayCredentialId = string.IsNullOrEmpty(credentials[gateway].Password)
                        && current?.GatewayCredentialId is { } known && incoming.HasSameGateway(current) ? known : ImportCredential(gateway),
                };
            }

            var shared = imported.CredentialId is { } id ? credentials[id] : null;
            if (current is null)
            {
                target.Connections.Add(WithSharedCredential(incoming));
                added++;
                continue;
            }

            // Si el fichero no trae contraseña se conserva la guardada, sea propia o compartida, pero solo si sigue
            // yendo al mismo equipo y cuenta: un fichero ajeno no debe poder redirigirla a otro servidor.
            var account = store.Credentials.Find(c => c.Id == current.CredentialId);
            var resolved = account is null ? current : current.WithCredential(account);
            var incomingAccount = shared is null ? incoming : incoming.WithCredential(shared.Credential);
            var keep = string.IsNullOrEmpty(shared is null ? password : shared.Password)
                && resolved.ProtectedPassword is not null && incomingAccount.HasSameTarget(resolved);
            store.Put(keep
                ? incoming with { CredentialId = current.CredentialId, UserName = current.UserName, ProtectedPassword = current.ProtectedPassword }
                : WithSharedCredential(incoming), target.Name);
            replaced++;
        }

        foreach (var command in collection.Commands ?? [])
            AddCommand(store, command);

        return new ImportResult(added, replaced, skipped);

        ConnectionProfile WithSharedCredential(ConnectionProfile connection) =>
            connection.CredentialId is { } id ? connection with { CredentialId = ImportCredential(id) } : connection;

        Guid ImportCredential(Guid id)
        {
            if (!credentialIds.TryGetValue(id, out var local))
                credentialIds[id] = local = AddCredential(store, credentials[id], protector);
            return local;
        }
    }

    /// <summary>Los que ya están, aunque tengan otro nombre, no se repiten: uno con el mismo nombre y otro texto se añade con un número.</summary>
    private static void AddCommand(ConnectionStore store, SavedCommand command)
    {
        if (store.Commands.Exists(c => c.Text == command.Text))
            return;
        var name = command.Name;
        for (var i = 2; store.Commands.Exists(c => SameName(c.Name, name)); i++)
            name = $"{command.Name} ({i})";
        store.Commands.Add(command with { Id = Guid.NewGuid(), Name = name });
    }

    /// <summary>
    /// Añade la credencial con otro nombre si ya está cogido. Solo se aprovecha la existente si el fichero demuestra
    /// conocer su contraseña: si no, un fichero ajeno podría hacer que se enviara a sus servidores.
    /// </summary>
    private static Guid AddCredential(ConnectionStore store, ExportedCredential exported, ISecretProtector protector)
    {
        var (credential, password) = exported;
        var hasPassword = !string.IsNullOrEmpty(password);
        if (hasPassword && store.Credentials.Find(c =>
                string.Equals(c.UserName, credential.UserName, StringComparison.OrdinalIgnoreCase)
                && c.ProtectedPassword is { } stored && protector.Unprotect(stored) == password) is { } same)
            return same.Id;

        var name = credential.Name;
        for (var i = 2; store.FindCredential(name) is not null; i++)
            name = $"{credential.Name} ({i})";
        var added = credential with
        {
            Id = Guid.NewGuid(), Name = name, ProtectedPassword = hasPassword ? protector.Protect(password!) : null,
        };
        store.PutCredential(added);
        return added.Id;
    }

    private static ConnectionProfile? FindByName(Category? category, string name) =>
        category?.Connections.Find(c => SameName(c.Name, name));

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
}
