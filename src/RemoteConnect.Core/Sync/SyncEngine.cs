using System.Security.Cryptography;

namespace RemoteConnect.Core;

/// <param name="StoreChanged">Han llegado cambios: hay que guardar las conexiones y volver a mostrarlas.</param>
/// <param name="Again">Ha habido que arreglar algo aquí, como un nombre repetido, y los demás aún no lo saben.</param>
/// <param name="Lost">Cambios hechos en este equipo que se han sustituido por otros hechos a la vez.</param>
public sealed record SyncResult(SyncList List, SyncState State, bool StoreChanged, bool Again, List<SyncReplaced> Lost);

/// <summary>Junta lo que hay en este equipo con lo que han escrito los demás. No toca el disco.</summary>
public static class SyncEngine
{
    /// <summary>Días durante los que se puede recuperar lo borrado o sustituido.</summary>
    public const int KeepDays = 30;

    /// <param name="others">Lo que ha escrito cada equipo; <c>null</c> si la carpeta no está disponible: se anotan los cambios de este.</param>
    public static SyncResult Sync(
        ConnectionStore store, ISecretProtector protector, SyncList list, SyncState state, IReadOnlyCollection<SyncDocument>? others, SyncDevice device, DateTime now)
    {
        var entries = state.Document.Entries.ToDictionary(e => e.Id);
        var replaced = state.Document.Replaced.ToDictionary(r => r.Key);
        var incoming = (others ?? []).SelectMany(d => d.Entries).ToList();
        var view = new SyncView(store, protector, list);

        // 1. Lo que ha cambiado el usuario desde la última vez.
        var before = view.Read(entries);
        var remoteIds = incoming.Select(e => e.Id).ToHashSet();
        var unknown = new Dictionary<Guid, SyncEntry>();
        foreach (var local in before.Values)
        {
            var current = entries.GetValueOrDefault(local.Id);
            if (state.Applied.GetValueOrDefault(local.Id) == local.GetFingerprint() && current is not null)
                continue;
            if (current is not null)
                entries[local.Id] = current.IsSameAs(local) ? current : local.ChangedFrom(current, device, now);
            else if (remoteIds.Contains(local.Id))
                unknown[local.Id] = local.ChangedFrom(null, device, now);
            else
                entries[local.Id] = local.ChangedFrom(null, device, now);
        }

        foreach (var id in state.Applied.Keys)
        {
            if (!before.ContainsKey(id) && entries.GetValueOrDefault(id) is { Deleted: false } current)
                entries[id] = (current with { Deleted = true }).ChangedFrom(current, device, now);
        }

        // 2. Lo de los demás.
        var known = replaced.Keys.ToHashSet();
        foreach (var other in incoming)
        {
            if (!entries.TryGetValue(other.Id, out var current))
            {
                entries[other.Id] = other;
                continue;
            }

            entries[other.Id] = SyncEntry.Merge(current, other, out var loser);
            if (loser is not null)
                AddReplaced(loser, entries[other.Id].Machine);
        }

        foreach (var item in (others ?? []).SelectMany(d => d.Replaced))
            replaced.TryAdd(item.Key, item);

        // Lo que ya estaba aquí al empezar a usar la lista puede ser una copia vieja: vale lo de la lista.
        foreach (var local in unknown.Values)
        {
            var winner = entries[local.Id];
            if (!winner.IsSameAs(local) && !(winner with { Password = null }).IsSameAs(local))
                AddReplaced(local, winner.Machine);
        }

        Repair(entries, view, device);
        Rehome(entries, view, device);
        foreach (var entry in entries.Values.Where(e => e.Deleted && e.HasContent && IsExpired(e.Time)).ToList())
        {
            entries[entry.Id] = new SyncEntry
            {
                Id = entry.Id, Kind = entry.Kind, Deleted = true, Time = entry.Time, Author = entry.Author, Machine = entry.Machine, Seen = entry.Seen,
            };
        }

        foreach (var (key, _) in replaced.Where(r => IsExpired(r.Value.Date)).ToList())
            replaced.Remove(key);

        // 3. Lo que queda se pone en este equipo.
        var changed = view.Write(entries, before, entries.Keys.ToHashSet());
        var applied = new Dictionary<Guid, string>();
        var again = false;
        foreach (var local in view.Read(entries).Values)
        {
            var entry = entries.GetValueOrDefault(local.Id);
            var different = entry is { Deleted: false } && !entry.IsSameAs(local);
            // Lo que no ha podido quedar igual (un nombre que aquí ya estaba cogido, una categoría que ahora es de otra lista) se cuenta la
            // próxima vez como un cambio de este equipo.
            if (entry is { Deleted: false })
                applied[local.Id] = (different ? entry : local).GetFingerprint();
            again |= different || entry is not { Deleted: false };
        }

        var document = new SyncDocument(
            [.. entries.Values.OrderBy(e => e.Id)], [.. replaced.Values.OrderBy(r => r.Key, StringComparer.Ordinal)]);
        return new SyncResult(view.List, new SyncState(document, applied), changed, again,
            [.. replaced.Where(r => !known.Contains(r.Key) && r.Value.Entry.Author == device.Key).Select(r => r.Value)]);

        bool IsExpired(DateTime date) => now - date > TimeSpan.FromDays(KeepDays);

        void AddReplaced(SyncEntry loser, string winner)
        {
            var item = new SyncReplaced(loser.Time, loser, winner);
            replaced.TryAdd(item.Key, item);
        }
    }

    /// <summary>Vuelve a poner en el equipo algo borrado o una versión sustituida; cuenta como un cambio hecho aquí.</summary>
    /// <returns>La lista, que puede tener una categoría más, o <c>null</c> si no se ha podido.</returns>
    public static SyncList? Restore(ConnectionStore store, ISecretProtector protector, SyncList list, SyncDocument document, SyncEntry entry)
    {
        var entries = document.Entries.ToDictionary(e => e.Id);
        var restored = new List<SyncEntry> { entry with { Deleted = false } };
        // Con la categoría vuelven las conexiones que se borraron con ella.
        if (entry is { Kind: SyncKind.Category, Deleted: true })
        {
            restored.AddRange(document.Entries.Where(e => e.Deleted && e.Kind == SyncKind.Connection && e.CategoryId == entry.Id && e.Time == entry.Time)
                .Select(e => e with { Deleted = false }));
        }

        foreach (var connection in restored.Where(e => e.Kind == SyncKind.Connection).ToList())
        {
            foreach (var id in new[] { connection.CategoryId, connection.Connection!.CredentialId, connection.Connection.GatewayCredentialId })
            {
                if (id is { } needed && !restored.Exists(r => r.Id == needed) && entries.GetValueOrDefault(needed) is { Deleted: true, HasContent: true } missing)
                    restored.Add(missing with { Deleted = false });
            }
        }

        var view = new SyncView(store, protector, list);
        return view.Write(restored.ToDictionary(e => e.Id), new Dictionary<Guid, SyncEntry>(), document.Entries.Select(e => e.Id).ToHashSet()) ? view.List : null;
    }

    /// <summary>
    /// Si uno comparte una categoría mientras otro añade algo en ella, lo añadido sigue en la lista personal pero se queda sin sitio. Va a otra
    /// categoría con el mismo nombre, y no a la compartida: nadie ha dicho que se comparta.
    /// </summary>
    private static void Rehome(Dictionary<Guid, SyncEntry> entries, SyncView view, SyncDevice device)
    {
        foreach (var connection in entries.Values.Where(e => e is { Kind: SyncKind.Connection, Deleted: false } && view.IsHomeless(e)).ToList())
        {
            var old = entries.GetValueOrDefault(connection.CategoryId!.Value);
            // El mismo identificador en todos los equipos, para no crear una por cada uno.
            var id = new Guid(SHA256.HashData(connection.CategoryId.Value.ToByteArray()).AsSpan(0, 16));
            if (entries.GetValueOrDefault(id) is not { Deleted: false })
            {
                var category = new SyncEntry { Id = id, Kind = SyncKind.Category, CategoryName = old?.CategoryName ?? "Recuperadas" };
                entries[id] = category.ChangedFrom(entries.GetValueOrDefault(id), device, connection.Time);
            }

            entries[connection.Id] = (connection with { CategoryId = id }).ChangedFrom(connection, device, default);
        }
    }

    /// <summary>
    /// Arregla lo que dos cambios correctos por separado pueden dejar mal al juntarse. Todos los equipos hacen los mismos arreglos.
    /// </summary>
    private static void Repair(Dictionary<Guid, SyncEntry> entries, SyncView view, SyncDevice device)
    {
        // Uno ha borrado la categoría o la credencial mientras otro la usaba.
        foreach (var connection in Alive(SyncKind.Connection).ToList())
        {
            foreach (var id in new[] { connection.CategoryId, connection.Connection!.CredentialId, connection.Connection.GatewayCredentialId })
            {
                if (id is { } needed && entries.GetValueOrDefault(needed) is { Deleted: true, HasContent: true } missing)
                    Change(missing with { Deleted = false });
            }
        }

        // Dos categorías con el mismo nombre se juntan en una. Las que aquí ya son de otra lista no cuentan: no son el sitio de nada de esta.
        foreach (var group in Alive(SyncKind.Category).Where(e => !view.IsOfAnotherList(e.Id)).GroupBy(e => e.CategoryName!.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var keep = group.MinBy(e => e.Id)!;
            foreach (var extra in group.Where(e => e != keep))
            {
                foreach (var connection in Alive(SyncKind.Connection).Where(e => e.CategoryId == extra.Id).ToList())
                    Change(connection with { CategoryId = keep.Id });
                Change(extra with { Deleted = true });
            }
        }

        IEnumerable<SyncEntry> Alive(SyncKind kind) => entries.Values.Where(e => e.Kind == kind && !e.Deleted);

        // Con la misma fecha y autor en todos los equipos, para que no parezcan cambios distintos.
        void Change(SyncEntry entry) =>
            entries[entry.Id] = entry.ChangedFrom(entries[entry.Id], device, default) with { Author = entry.Author, Machine = entry.Machine };
    }
}
