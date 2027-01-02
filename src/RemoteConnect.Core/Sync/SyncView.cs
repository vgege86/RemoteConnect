namespace RemoteConnect.Core;

/// <summary>La parte de las conexiones de este equipo que pertenece a una lista.</summary>
internal sealed class SyncView(ConnectionStore store, ISecretProtector protector, SyncList list)
{
    /// <summary>Con las categorías que hayan llegado o desaparecido.</summary>
    public SyncList List { get; private set; } = list;

    /// <param name="entries">Para no dar por borrada una contraseña que en este equipo no se puede descifrar.</param>
    public Dictionary<Guid, SyncEntry> Read(IReadOnlyDictionary<Guid, SyncEntry> entries)
    {
        var categories = store.Categories.Where(Owns).ToList();
        var result = new Dictionary<Guid, SyncEntry>();
        foreach (var category in categories)
        {
            result[category.Id] = new SyncEntry { Id = category.Id, Kind = SyncKind.Category, CategoryName = category.Name };
            foreach (var connection in category.Connections)
            {
                result[connection.Id] = new SyncEntry
                {
                    Id = connection.Id, Kind = SyncKind.Connection, CategoryId = category.Id,
                    Connection = connection with { ProtectedPassword = null, Favorite = false },
                    // Con clave privada, la contraseña es la de la clave, que está en este equipo.
                    Password = connection.PrivateKeyPath.Length > 0 ? null : Reveal(connection.Id, connection.ProtectedPassword),
                };
            }
        }

        var used = GetCredentials(categories);
        var usedElsewhere = GetCredentials(store.Categories.Except(categories));
        foreach (var credential in store.Credentials.Where(c => used.Contains(c.Id) || (List.Everything && !usedElsewhere.Contains(c.Id))))
        {
            result[credential.Id] = new SyncEntry
            {
                Id = credential.Id, Kind = SyncKind.Credential, Credential = credential with { ProtectedPassword = null },
                Password = Reveal(credential.Id, credential.ProtectedPassword),
            };
        }

        if (List.Everything)
        {
            foreach (var command in store.Commands)
                result[command.Id] = new SyncEntry { Id = command.Id, Kind = SyncKind.Command, Command = command };
        }

        return result;

        string? Reveal(Guid id, string? stored) =>
            !List.SharePasswords || stored is null ? null : protector.Unprotect(stored) ?? entries.GetValueOrDefault(id)?.Password;
    }

    /// <summary>Deja este equipo como dice la lista. Solo borra lo que estaba en <paramref name="before"/>.</summary>
    /// <param name="known">Todo lo que hay en la lista.</param>
    /// <returns>Si ha cambiado algo.</returns>
    public bool Write(IReadOnlyDictionary<Guid, SyncEntry> entries, IReadOnlyDictionary<Guid, SyncEntry> before, IReadOnlySet<Guid> known)
    {
        var changed = false;
        var usable = entries.Values.Where(e => e.IsUsable).ToList();
        foreach (var entry in usable.Where(e => e.Kind == SyncKind.Category))
            WriteCategory(entry);
        foreach (var entry in usable.Where(e => e.Kind == SyncKind.Credential))
            WriteCredential(entry);
        foreach (var entry in usable.Where(e => e.Kind == SyncKind.Connection))
            WriteConnection(entry);
        foreach (var entry in usable.Where(e => e.Kind == SyncKind.Command && List.Everything && IsChanged(e)))
        {
            store.Commands.RemoveAll(c => c.Id == entry.Id);
            store.Commands.Add(entry.Command!);
            changed = true;
        }

        var deleted = entries.Values.Where(e => e.Deleted && before.ContainsKey(e.Id)).ToList();
        foreach (var entry in deleted.Where(e => e.Kind == SyncKind.Connection && CategoryOf(e.Id) is { } category && Owns(category)))
        {
            store.Remove(entry.Id);
            changed = true;
        }

        foreach (var entry in deleted.Where(e => e.Kind == SyncKind.Credential && !store.GetCredentialUsers(e.Id).Any()))
            changed |= store.Credentials.RemoveAll(c => c.Id == entry.Id) > 0;
        foreach (var entry in deleted.Where(e => e.Kind == SyncKind.Command && List.Everything))
            changed |= store.Commands.RemoveAll(c => c.Id == entry.Id) > 0;
        foreach (var entry in deleted.Where(e => e.Kind == SyncKind.Category))
            changed |= store.Categories.RemoveAll(c => c.Id == entry.Id && Owns(c) && c.Connections.Count == 0) > 0;
        if (!List.Everything && List.Categories.Where(id => !store.Categories.Exists(c => c.Id == id)).ToList() is { Count: > 0 } missing)
            List = List with { Categories = [.. List.Categories.Except(missing)] };
        return changed;

        bool IsChanged(SyncEntry entry) => !before.TryGetValue(entry.Id, out var local) || !local.IsSameAs(entry);

        void WriteCategory(SyncEntry entry)
        {
            var category = store.Categories.Find(c => c.Id == entry.Id);
            if (category is not null && IsOfAnotherList(category.Id))
                return;
            if (!List.Everything && !List.Categories.Contains(entry.Id))
            {
                List = List with { Categories = [.. List.Categories, entry.Id] };
                changed = true;
            }

            var name = entry.CategoryName!.Trim();
            if (category?.Name == name)
                return;
            // Dentro de la lista no se repiten: la otra es de otra lista o solo de este equipo.
            if (store.FindCategory(name) is { } other && other != category && !Owns(other))
            {
                if (List.Everything || IsOfAnotherList(other.Id))
                    name = GetFreeName(name);
                else
                    other.Name = GetFreeName(name);
            }

            if (category?.Name == name)
                return;
            if (category is null)
                store.Categories.Add(new Category { Id = entry.Id, Name = name });
            else
                category.Name = name;
            changed = true;
        }

        void WriteCredential(SyncEntry entry)
        {
            var current = store.Credentials.Find(c => c.Id == entry.Id);
            if (current is not null && before.ContainsKey(entry.Id) && !IsChanged(entry))
                return;
            var sameUser = string.Equals(current?.UserName, entry.Credential!.UserName, StringComparison.OrdinalIgnoreCase);
            var next = entry.Credential with { ProtectedPassword = Protect(entry, current?.ProtectedPassword, sameUser) };
            if (next == current)
                return;
            store.PutCredential(next);
            changed = true;
        }

        void WriteConnection(SyncEntry entry)
        {
            var incoming = entry.Connection!;
            // Una credencial de este equipo que la lista no conoce no se usa porque lo diga otro.
            if (new[] { incoming.CredentialId, incoming.GatewayCredentialId }.Any(
                    id => id is { } credential && (!known.Contains(credential) || !store.Credentials.Exists(c => c.Id == credential)))
                || store.Categories.Find(c => c.Id == entry.CategoryId) is not { } target || !Owns(target))
                return;
            var category = CategoryOf(entry.Id);
            var current = category?.Connections.Find(c => c.Id == entry.Id);
            if (category is not null && IsOfAnotherList(category.Id))
                return;
            if (current is not null && category == target && before.ContainsKey(entry.Id) && !IsChanged(entry))
                return;

            var usesKey = incoming.PrivateKeyPath.Length > 0;
            var sameAccount = current is not null && (current.PrivateKeyPath.Length > 0) == usesKey && incoming.HasSameTarget(current);
            var next = incoming with
            {
                Favorite = current?.Favorite ?? false,
                PrivateKeyPath = usesKey && current?.PrivateKeyPath is { Length: > 0 } key ? key : incoming.PrivateKeyPath,
                SharedFolders = current is { DriveSharing: DriveSharing.Selected } ? current.SharedFolders : incoming.SharedFolders,
                ProtectedPassword = incoming.CredentialId is not null ? null
                    : usesKey ? (sameAccount ? current!.ProtectedPassword : null)
                    : Protect(entry, current?.ProtectedPassword, sameAccount),
            };
            if (category is not null && category != target)
                category.Connections.Remove(current!);
            var index = target.Connections.FindIndex(c => c.Id == entry.Id);
            if (index >= 0)
                target.Connections[index] = next;
            else
                target.Connections.Add(next);
            changed = true;
        }
    }

    /// <param name="stored">La guardada en este equipo.</param>
    /// <param name="sameAccount">La guardada sigue sirviendo: nadie debe poder hacer que se envíe a otro servidor.</param>
    private string? Protect(SyncEntry entry, string? stored, bool sameAccount)
    {
        if (!List.SharePasswords)
            return sameAccount ? stored : null;
        if (string.IsNullOrEmpty(entry.Password))
            return null;
        return stored is not null && protector.Unprotect(stored) == entry.Password ? stored : protector.Protect(entry.Password);
    }

    private Category? CategoryOf(Guid connection) => store.Categories.Find(c => c.Connections.Exists(e => e.Id == connection));

    /// <summary>Es de la lista personal, pero su categoría está aquí en otra lista y ella no está en ninguna parte.</summary>
    public bool IsHomeless(SyncEntry connection) =>
        List.Everything && CategoryOf(connection.Id) is null && IsOfAnotherList(connection.CategoryId!.Value);

    /// <summary>La lista personal tiene todo lo que no esté en otra.</summary>
    private bool Owns(Category category) =>
        List.Everything ? !store.SyncLists.Exists(l => !l.Everything && l.Categories.Contains(category.Id)) : List.Categories.Contains(category.Id);

    /// <summary>En este equipo es de otra lista compartida.</summary>
    public bool IsOfAnotherList(Guid category) => store.SyncLists.Exists(l => !l.Everything && l.Id != List.Id && l.Categories.Contains(category));

    private static HashSet<Guid> GetCredentials(IEnumerable<Category> categories) =>
        [.. categories.SelectMany(c => c.Connections).SelectMany(c => new[] { c.CredentialId, c.GatewayCredentialId }).OfType<Guid>()];

    private string GetFreeName(string name)
    {
        for (var i = 2; ; i++)
        {
            if (store.FindCategory($"{name} ({i})") is null)
                return $"{name} ({i})";
        }
    }
}
