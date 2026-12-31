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
        ConnectionStore store, IEnumerable<ExportedCategory> categories, ISecretProtector protector, DuplicateAction onDuplicate)
    {
        int added = 0, replaced = 0, skipped = 0;
        foreach (var category in categories)
        {
            var target = store.GetOrAddCategory(category.Name);
            // Solo cuentan como duplicadas las que ya estaban antes de importar.
            var existing = target.Connections.ToList();

            foreach (var (imported, password) in category.Connections)
            {
                var protectedPassword = string.IsNullOrEmpty(password) ? null : protector.Protect(password);
                var incoming = imported with { Id = Guid.NewGuid(), ProtectedPassword = protectedPassword };
                var current = existing.Find(c => SameName(c.Name, imported.Name));

                if (current is null || onDuplicate == DuplicateAction.KeepBoth)
                {
                    target.Connections.Add(incoming);
                    added++;
                }
                else if (onDuplicate == DuplicateAction.Skip)
                {
                    skipped++;
                }
                else
                {
                    // La contraseña guardada solo se conserva si sigue yendo al mismo equipo y cuenta:
                    // un fichero ajeno no debe poder redirigirla a otro servidor.
                    var keep = incoming.HasSameTarget(current) ? current.ProtectedPassword : null;
                    store.Put(incoming with { Id = current.Id, ProtectedPassword = protectedPassword ?? keep }, target.Name);
                    replaced++;
                }
            }
        }

        return new ImportResult(added, replaced, skipped);
    }

    private static ConnectionProfile? FindByName(Category? category, string name) =>
        category?.Connections.Find(c => SameName(c.Name, name));

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
}
