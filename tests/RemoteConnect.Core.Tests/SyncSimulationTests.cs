using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

/// <summary>
/// Tres equipos con una lista personal y otra compartida cambian cosas al azar, con y sin conexión. Todo en memoria y con identificadores
/// que salen de la semilla, así que cada caso se repite siempre igual.
/// </summary>
public sealed class SyncSimulationTests
{
    [Theory]
    // Estas encontraron errores: categorías que pasan de una lista a otra mientras alguien cambia algo en ellas.
    [InlineData(590, 1)]
    [InlineData(2500118, 1)]
    [InlineData(5000077, 1)]
    [InlineData(5000776, 1)]
    [InlineData(5000874, 1)]
    [InlineData(7500216, 1)]
    [InlineData(7500286, 1)]
    [InlineData(7500630, 1)]
    [InlineData(1, 200)]
    public void All_computers_end_up_the_same(int firstSeed, int count) =>
        Assert.All(Enumerable.Range(firstSeed, count), seed => new Simulation(seed).Run());

    private sealed class Computer(int number)
    {
        public ConnectionStore Store { get; } = ConnectionStore.Load(Path.Combine(Path.GetTempPath(), "no existe", $"{number}.json"));
        public SyncDevice Device { get; } = new($"K{number}", $"PC{number}");
        public Dictionary<Guid, SyncState> States { get; } = [];
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string secret) => secret;
        public string? Unprotect(string protectedSecret) => protectedSecret;
    }

    private sealed class Simulation
    {
        private readonly Random _random;
        private readonly Random _ids;
        private readonly bool _sharePasswords;
        private readonly SyncList[] _lists;
        private readonly Computer[] _computers = [new(0), new(1), new(2)];
        private readonly Dictionary<(Guid List, string Computer), SyncDocument> _folder = [];
        private DateTime _now = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

        public Simulation(int seed)
        {
            (_random, _ids, _sharePasswords) = (new Random(seed), new Random((seed * 31) + 7), seed % 2 == 0);
            _lists = [NewList("compartida", false, _sharePasswords), NewList("personal", true, true)];
            foreach (var computer in _computers)
            {
                computer.Store.SyncLists.AddRange(_lists);
                foreach (var list in _lists)
                    computer.States[list.Id] = SyncState.Empty;
            }

            SyncList NewList(string name, bool everything, bool passwords) =>
                new() { Id = NewId(), Name = name, Folder = "", Iterations = 1, Salt = [], Everything = everything, SharePasswords = passwords };
        }

        public void Run()
        {
            for (var step = 0; step < 150; step++)
            {
                var computer = _computers[_random.Next(3)];
                Change(computer.Store, step);
                if (_random.Next(3) == 0)
                    Sync(computer, online: _random.Next(3) > 0);
            }

            for (var round = 0; round < 7; round++)
                SyncAll();
            var versions = DescribeVersions();
            SyncAll();
            Assert.Equal(versions, DescribeVersions());
            Assert.All(_computers, c => Assert.Equal(Describe(_computers[0].Store), Describe(c.Store)));
            foreach (var computer in _computers)
            {
                var connections = computer.Store.Categories.SelectMany(c => c.Connections).ToList();
                Assert.All(connections, c => computer.Store.Resolve(c));
                Assert.Equal(computer.Store.Categories.Count, computer.Store.Categories.DistinctBy(c => c.Name).Count());
                // Nada que siga en una lista se queda sin verse.
                var entries = computer.States.Values.SelectMany(s => s.Document.Entries).Where(e => e.Kind == SyncKind.Connection).ToList();
                Assert.Empty(entries.Where(e => !e.Deleted).Select(e => e.Id).Except(entries.Where(e => e.Deleted).Select(e => e.Id)).Except(connections.Select(c => c.Id)));
            }
        }

        private void Change(ConnectionStore store, int step)
        {
            var all = store.Categories.SelectMany(c => c.Connections).ToList();
            var any = all.Count > 0 ? all[_random.Next(all.Count)] : null;
            switch (_random.Next(10))
            {
                case 0 or 1:
                    var category = AddCategory(store, "G" + _random.Next(4));
                    store.Put(new ConnectionProfile { Id = NewId(), Name = "c" + step, Host = "h", UserName = "u", ProtectedPassword = "p" + step }, category);
                    break;
                case 2 or 3 when any is not null:
                    Edit(store, any with { Notes = "n" + step });
                    break;
                case 4 when any is not null:
                    store.Put(any, AddCategory(store, "G" + _random.Next(6)));
                    break;
                case 5 when any is not null:
                    store.Remove(any.Id);
                    break;
                case 6 when store.Categories.Count > 0:
                    store.Categories.RemoveAt(_random.Next(store.Categories.Count));
                    break;
                case 7:
                    var credential = new Credential { Id = NewId(), Name = "k" + step, UserName = "u" };
                    store.PutCredential(credential);
                    if (any is not null)
                        Edit(store, any with { CredentialId = credential.Id, ProtectedPassword = null });
                    break;
                case 8:
                    store.Credentials.RemoveAll(c => !store.GetCredentialUsers(c.Id).Any());
                    break;
                case 9 when store.Categories.Count > 0:
                    var id = store.Categories[_random.Next(store.Categories.Count)].Id;
                    var index = store.SyncLists.FindIndex(l => !l.Everything);
                    var shared = store.SyncLists[index].Categories;
                    store.SyncLists[index] = store.SyncLists[index] with { Categories = shared.Contains(id) ? [.. shared.Where(s => s != id)] : [.. shared, id] };
                    break;
            }
        }

        private string AddCategory(ConnectionStore store, string name)
        {
            if (store.FindCategory(name) is null)
                store.Categories.Add(new Category { Id = NewId(), Name = name });
            return name;
        }

        private static void Edit(ConnectionStore store, ConnectionProfile connection) =>
            store.Put(connection, store.Categories.Find(c => c.Connections.Exists(e => e.Id == connection.Id))!.Name);

        private void SyncAll()
        {
            foreach (var computer in _computers)
                Sync(computer, online: true);
        }

        private void Sync(Computer computer, bool online)
        {
            foreach (var list in _lists)
            {
                _now = _now.AddSeconds(1);
                var index = computer.Store.SyncLists.FindIndex(l => l.Id == list.Id);
                var others = online ? _folder.Where(f => f.Key.List == list.Id).Select(f => f.Value).ToList() : null;
                var result = SyncEngine.Sync(
                    computer.Store, new PlainProtector(), computer.Store.SyncLists[index], computer.States[list.Id], others, computer.Device, _now);
                computer.Store.SyncLists[index] = result.List;
                computer.States[list.Id] = result.State;
                if (online)
                    _folder[(list.Id, computer.Device.Key)] = result.State.Document;
            }
        }

        private string Describe(ConnectionStore store) => string.Join('\n', store.Categories.OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => $"{c.Name} {store.SyncLists[0].Categories.Contains(c.Id)}: " + string.Join(", ", c.Connections.OrderBy(e => e.Id)
                .Select(e => $"{e.Name} {e.Notes} {(_sharePasswords ? e.ProtectedPassword : "")} {e.CredentialId}")))
            .Concat(store.Credentials.OrderBy(c => c.Id).Select(c => c.Name)));

        private string DescribeVersions() => string.Join('\n', _computers.SelectMany(c => c.States.Values).SelectMany(s => s.Document.Entries)
            .Select(e => $"{e.Id} {string.Join(',', e.Seen)}"));

        private Guid NewId()
        {
            var bytes = new byte[16];
            _ids.NextBytes(bytes);
            return new Guid(bytes);
        }
    }
}
