using RemoteConnect.Core;

namespace RemoteConnect.Core.Tests;

public sealed class SyncTests : TempFolderTest
{
    private const string Password = "clave de la lista";

    private DateTime _now = new(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Un equipo con sus propias conexiones.</summary>
    private sealed class Pc : IDisposable
    {
        private readonly SyncTests _test;
        private readonly string _name;
        private readonly Dictionary<Guid, SyncLink> _links = [];

        public Pc(SyncTests test, string name)
        {
            (_test, _name) = (test, name);
            Protector = new FakeProtector(name);
            Store = ConnectionStore.Load(Path.Combine(DataFolder, "connections.json"));
            Directory.CreateDirectory(DataFolder);
        }

        public ConnectionStore Store { get; }
        public FakeProtector Protector { get; }
        private string DataFolder => Path.Combine(_test.Folder, _name);

        public SyncLink Link(SyncList list) => _links[list.Id];

        public SyncList Use(SyncList list, bool restart = true)
        {
            Store.SyncLists.RemoveAll(l => l.Id == list.Id);
            Store.SyncLists.Add(list);
            _links[list.Id] = SyncLink.Open(list, Password, DataFolder, _name, restart);
            return list;
        }

        public SyncList Join(SyncList list) => Use(SyncFolder.Open(list.Folder, Password));

        public SyncResult Sync(SyncList list, bool online = true)
        {
            var link = Link(list);
            if (online)
                link.Read();
            _test._now += TimeSpan.FromSeconds(1);
            var result = link.Apply(Store, Protector, _test._now);
            link.Save();
            return result;
        }

        public ConnectionProfile Add(string name, string category, string? password = null)
        {
            var connection = new ConnectionProfile
            {
                Name = name, Host = name + ".local", UserName = "admin", ProtectedPassword = password is null ? null : Protector.Protect(password),
            };
            Store.Put(connection, category);
            return connection;
        }

        public void Edit(Guid id, Func<ConnectionProfile, ConnectionProfile> change) =>
            Store.Put(change(Store.Find(id)!), Store.Categories.Find(c => c.Connections.Exists(e => e.Id == id))!.Name);

        public string? PasswordOf(Guid id) => Store.Find(id)?.ProtectedPassword is { } stored ? Protector.Unprotect(stored) : null;

        public void Share(SyncList list, string category)
        {
            var index = Store.SyncLists.FindIndex(l => l.Id == list.Id);
            Store.SyncLists[index] = Store.SyncLists[index] with { Categories = [.. Store.SyncLists[index].Categories, Store.FindCategory(category)!.Id] };
        }

        /// <summary>Lo que se ve, para comparar dos equipos.</summary>
        public string Describe() => string.Join('\n', Store.Categories.OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => c.Name + ": " + string.Join(", ", c.Connections.OrderBy(e => e.Id).Select(e => $"{e.Name} {e.Notes} {PasswordOf(e.Id)} {e.CredentialId}")))
            .Concat(Store.Credentials.OrderBy(c => c.Id).Select(c => $"{c.Name} {c.UserName}"))
            .Concat(Store.Commands.OrderBy(c => c.Id).Select(c => $"{c.Name} {c.Text}")));

        public void Dispose()
        {
            foreach (var link in _links.Values)
                link.Dispose();
        }
    }

    private SyncList Create(bool everything = true, bool? sharePasswords = null, string? name = null)
    {
        var parent = Path.Combine(Folder, "nube");
        Directory.CreateDirectory(parent);
        return SyncFolder.Create(parent, name ?? (everything ? "Mis equipos" : "Soporte"), everything, sharePasswords ?? everything, Password);
    }

    private (Pc A, Pc B, SyncList List) Pair(bool everything = true, bool? sharePasswords = null)
    {
        var (a, b, list) = (new Pc(this, "Oficina"), new Pc(this, "Casa"), Create(everything, sharePasswords));
        a.Use(list);
        b.Join(list);
        return (a, b, list);
    }

    [Fact]
    public void Everything_reaches_the_other_computer()
    {
        var (a, b, list) = Pair();
        var credential = new Credential { Name = "Dominio", UserName = "EMP\\admin", ProtectedPassword = a.Protector.Protect("secreta") };
        a.Store.PutCredential(credential);
        a.Store.Commands.Add(new SavedCommand { Name = "Disco", Text = "df -h" });
        var web = a.Add("servidor-principal", "Cliente", "p1");
        a.Edit(web.Id, c => c with { Favorite = true });
        var shared = a.Add("dc", "Cliente");
        a.Edit(shared.Id, c => c with { CredentialId = credential.Id, UserName = "" });

        Assert.False(a.Sync(list).StoreChanged);
        Assert.True(b.Sync(list).StoreChanged);

        Assert.Equal(a.Describe(), b.Describe());
        Assert.Equal("p1", b.PasswordOf(web.Id));
        Assert.False(b.Store.Find(web.Id)!.Favorite);
        Assert.Equal("secreta", b.Protector.Unprotect(b.Store.Credentials.Single().ProtectedPassword!));
        Assert.DoesNotContain("servidor-principal", string.Concat(Directory.GetFiles(list.Folder).Select(File.ReadAllText)));
        // Nada que hacer la segunda vez.
        Assert.False(a.Sync(list).StoreChanged);
        Assert.False(a.Link(list).HasNews());
        Assert.False(b.Link(list).HasNews() && b.Sync(list).StoreChanged);
    }

    [Fact]
    public void Changes_moves_and_deletions_travel()
    {
        var (a, b, list) = Pair();
        var (one, two, three) = (a.Add("uno", "X"), a.Add("dos", "X"), a.Add("tres", "Y"));
        a.Sync(list);
        b.Sync(list);

        b.Edit(one.Id, c => c with { Notes = "nota" });
        b.Store.Remove(two.Id);
        b.Store.Put(b.Store.Find(three.Id)!, "Z");
        b.Store.Categories.Remove(b.Store.FindCategory("Y")!);
        b.Sync(list);
        var result = a.Sync(list);

        Assert.Empty(result.Lost);
        Assert.Equal(a.Describe(), b.Describe());
        Assert.Equal("nota", a.Store.Find(one.Id)!.Notes);
        Assert.Null(a.Store.Find(two.Id));
        Assert.Null(a.Store.FindCategory("Y"));
        Assert.Same(a.Store.Find(three.Id), a.Store.FindCategory("Z")!.Connections.Single());
    }

    [Fact]
    public void A_clock_that_runs_behind_does_not_undo_changes()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X").Id;
        a.Sync(list);
        b.Sync(list);
        _now -= TimeSpan.FromDays(400);
        b.Edit(id, c => c with { Notes = "de B" });
        b.Sync(list);
        Assert.Empty(a.Sync(list).Lost);
        Assert.Equal("de B", a.Store.Find(id)!.Notes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Simultaneous_changes_keep_the_last_and_tell_the_other(bool loserSyncsFirst)
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X").Id;
        a.Sync(list);
        b.Sync(list);
        // Cada uno cambia lo suyo sin conexión.
        a.Edit(id, c => c with { Notes = "de A" });
        a.Sync(list, online: false);
        b.Edit(id, c => c with { Notes = "de B" });
        b.Sync(list, online: false);

        var lost = new List<SyncReplaced>();
        foreach (var pc in loserSyncsFirst ? new[] { a, b, a, b } : [b, a, b, a])
        {
            var result = pc.Sync(list);
            lost.AddRange(result.Lost);
            Assert.True(result.Lost.Count == 0 || pc == a);
        }

        Assert.Equal("de B", a.Store.Find(id)!.Notes);
        Assert.Equal("de B", b.Store.Find(id)!.Notes);
        var replaced = Assert.Single(lost);
        Assert.Equal("Casa", replaced.Winner);
        Assert.Equal("de A", replaced.Entry.Connection!.Notes);

        // Y se puede volver atrás desde cualquiera.
        Assert.True(b.Link(list).Restore(b.Store, b.Protector, b.Link(list).Document.Replaced.Single().Entry));
        b.Sync(list);
        a.Sync(list);
        Assert.Equal("de A", a.Store.Find(id)!.Notes);
    }

    [Fact]
    public void A_change_beats_a_simultaneous_deletion()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X").Id;
        a.Sync(list);
        b.Sync(list);
        b.Edit(id, c => c with { Notes = "importante" });
        b.Sync(list, online: false);
        a.Store.Categories.Clear();
        a.Sync(list);
        b.Sync(list);
        a.Sync(list);
        Assert.Equal("importante", a.Store.Find(id)!.Notes);
        Assert.Equal(a.Describe(), b.Describe());
        Assert.Equal("X", a.Store.Categories.Single().Name);
    }

    [Fact]
    public void Deleted_items_can_be_recovered_for_a_month()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X", "p1").Id;
        a.Sync(list);
        b.Sync(list);
        a.Store.Categories.Clear();
        a.Sync(list);
        b.Sync(list);
        Assert.Empty(b.Store.Categories);

        var category = b.Link(list).Document.Entries.Single(e => e.Kind == SyncKind.Category);
        Assert.True(b.Link(list).Restore(b.Store, b.Protector, category));
        b.Sync(list);
        a.Sync(list);
        Assert.Equal("p1", a.PasswordOf(id));

        a.Store.Categories.Clear();
        a.Sync(list);
        _now += TimeSpan.FromDays(SyncEngine.KeepDays + 1);
        a.Sync(list);
        b.Sync(list);
        Assert.All(b.Link(list).Document.Entries, e => Assert.True(e is { Deleted: true, HasContent: false }));
        Assert.Empty(b.Store.Categories);
    }

    [Fact]
    public void Joining_merges_categories_and_trusts_the_list_over_an_old_copy()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "General").Id;
        b.Add("dos", "general");
        b.Store.Put(a.Store.Find(id)! with { Notes = "vieja" }, "general");
        a.Edit(id, c => c with { Notes = "nueva" });
        a.Sync(list);
        Assert.Equal("vieja", Assert.Single(b.Sync(list).Lost).Entry.Connection!.Notes);
        a.Sync(list);
        b.Sync(list);
        Assert.Equal(a.Describe(), b.Describe());
        Assert.Equal(2, a.Store.Categories.Single().Connections.Count);
        Assert.Equal("nueva", b.Store.Find(id)!.Notes);
    }

    [Fact]
    public void A_shared_list_only_has_its_categories_and_no_passwords()
    {
        var (a, b, list) = Pair(everything: false);
        var credential = new Credential { Name = "Soporte", UserName = "sop", ProtectedPassword = a.Protector.Protect("de A") };
        a.Store.PutCredential(credential);
        a.Store.PutCredential(new Credential { Name = "Privada", UserName = "yo" });
        var id = a.Add("srv", "Cliente", "secreta").Id;
        a.Edit(id, c => c with { GatewayHost = "gw.local", GatewayCredentialId = credential.Id });
        a.Add("mia", "Casa");
        a.Share(list, "Cliente");
        b.Add("otra", "Casa");
        a.Sync(list);
        b.Sync(list);

        Assert.Equal(["Casa", "Cliente"], b.Store.Categories.Select(c => c.Name).Order());
        Assert.Null(b.Store.Find(id)!.ProtectedPassword);
        Assert.Equal("Soporte", b.Store.Credentials.Single().Name);
        Assert.Null(b.Store.Credentials.Single().ProtectedPassword);
        Assert.DoesNotContain(a.Link(list).Document.Entries, e => e.Password is not null);

        // Cada uno tiene su contraseña, y no es un cambio para los demás.
        b.Edit(id, c => c with { ProtectedPassword = b.Protector.Protect("de B") });
        b.Store.PutCredential(b.Store.Credentials.Single() with { ProtectedPassword = b.Protector.Protect("gw de B") });
        b.Sync(list);
        Assert.False(a.Sync(list).StoreChanged);
        a.Edit(id, c => c with { Notes = "hola" });
        a.Sync(list);
        b.Sync(list);
        Assert.Equal(("hola", "de B"), (b.Store.Find(id)!.Notes, b.PasswordOf(id)));
        Assert.NotNull(b.Store.Credentials.Single().ProtectedPassword);

        // Si otro cambia el destino, la contraseña no se envía allí.
        a.Edit(id, c => c with { Host = "otro.sitio" });
        a.Sync(list);
        b.Sync(list);
        Assert.Null(b.Store.Find(id)!.ProtectedPassword);
    }

    [Fact]
    public void Personal_and_shared_lists_work_together()
    {
        var (a, b, mine) = Pair();
        var team = Create(everything: false);
        a.Use(team);
        b.Join(team);
        var id = a.Add("srv", "Cliente", "secreta").Id;
        a.Add("mia", "Casa");
        a.Sync(mine);
        b.Sync(mine);
        Assert.Equal("secreta", b.PasswordOf(id));

        // Pasa de la personal a la compartida: no desaparece ni pierde su contraseña en el otro equipo.
        a.Share(team, "Cliente");
        foreach (var pc in new[] { a, b, a, b })
        {
            pc.Sync(team);
            pc.Sync(mine);
        }

        Assert.Equal("secreta", b.PasswordOf(id));
        Assert.Contains(b.Store.SyncLists.Single(l => l.Id == team.Id).Categories, c => c == b.Store.FindCategory("Cliente")!.Id);
        Assert.Equal(a.Describe(), b.Describe());
        Assert.True(b.Link(mine).Document.Entries.Single(e => e.Id == id).Deleted);

        // Dejar de compartirla la devuelve a la personal.
        a.Store.SyncLists[a.Store.SyncLists.FindIndex(l => l.Id == team.Id)] = team;
        foreach (var pc in new[] { a, b, a, b })
        {
            pc.Sync(team);
            pc.Sync(mine);
        }

        Assert.NotNull(b.Store.Find(id));
        Assert.Equal(a.Describe(), b.Describe());
    }

    [Fact]
    public void A_category_name_already_used_here_gets_a_number()
    {
        var (a, b, list) = Pair(everything: false);
        a.Add("uno", "Cliente");
        a.Share(list, "Cliente");
        b.Add("dos", "Cliente");
        a.Sync(list);
        b.Sync(list);
        Assert.Equal("uno", b.Store.FindCategory("Cliente")!.Connections.Single().Name);
        Assert.Equal("dos", b.Store.FindCategory("Cliente (2)")!.Connections.Single().Name);

        // Con dos compartidas el nombre cambia para todos, o cada uno vería uno distinto.
        var other = b.Use(Create(everything: false, name: "Otra"));
        b.Share(other, "Cliente (2)");
        b.Store.FindCategory("Cliente (2)")!.Name = "Otro";
        b.Sync(other);
        a.Join(other);
        a.Sync(other);
        Assert.NotNull(a.Store.FindCategory("Otro"));
        b.Store.FindCategory("Otro")!.Name = "Nuevo";
        a.Add("x", "Nuevo");
        a.Share(list, "Nuevo");
        b.Sync(other);
        Assert.True(a.Sync(other).Again);
        a.Sync(other);
        b.Sync(other);
        Assert.NotNull(b.Store.FindCategory("Nuevo (2)"));
    }

    [Fact]
    public void Simultaneous_deletion_of_what_another_uses_is_undone()
    {
        var (a, b, list) = Pair();
        var credential = new Credential { Name = "C", UserName = "u" };
        a.Store.PutCredential(credential);
        a.Add("uno", "X");
        a.Sync(list);
        b.Sync(list);
        b.Store.Categories.Clear();
        b.Store.Credentials.Clear();
        b.Sync(list, online: false);
        var added = a.Add("nuevo", "X");
        a.Edit(added.Id, c => c with { CredentialId = credential.Id });
        a.Sync(list);
        b.Sync(list);
        a.Sync(list);
        Assert.Equal("nuevo", b.Store.Categories.Single().Connections.Single().Name);
        Assert.Equal("C", b.Store.Credentials.Single().Name);
        Assert.Equal(a.Describe(), b.Describe());
        Assert.False(a.Link(list).HasNews() && a.Sync(list).StoreChanged);
    }

    [Fact]
    public void Each_computer_keeps_its_own_paths()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X").Id;
        a.Edit(id, c => c with { Protocol = ConnectionProtocol.Ssh, Port = 22, PrivateKeyPath = "/home/a/id", ProtectedPassword = a.Protector.Protect("frase") });
        a.Sync(list);
        b.Sync(list);
        Assert.Equal(("/home/a/id", null), (b.Store.Find(id)!.PrivateKeyPath, b.PasswordOf(id)));
        b.Edit(id, c => c with { PrivateKeyPath = @"C:\id", ProtectedPassword = b.Protector.Protect("otra") });
        b.Sync(list);
        Assert.False(a.Sync(list).StoreChanged);
        a.Edit(id, c => c with { Notes = "n" });
        a.Sync(list);
        b.Sync(list);
        Assert.Equal((@"C:\id", "otra", "n"), (b.Store.Find(id)!.PrivateKeyPath, b.PasswordOf(id), b.Store.Find(id)!.Notes));
    }

    [Fact]
    public void Unreadable_passwords_are_not_taken_as_removed()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X", "p1").Id;
        a.Sync(list);
        b.Sync(list);
        a.Edit(id, c => c with { ProtectedPassword = "otro-usuario:xx", Notes = "n" });
        a.Sync(list);
        b.Sync(list);
        Assert.Equal(("n", "p1"), (b.Store.Find(id)!.Notes, b.PasswordOf(id)));
    }

    [Fact]
    public void A_private_credential_cannot_be_used_from_a_list()
    {
        var (a, b, list) = Pair(everything: false);
        var secret = new Credential { Name = "Privada", UserName = "yo", ProtectedPassword = b.Protector.Protect("x") };
        b.Store.PutCredential(secret);
        var id = a.Add("trampa", "Cliente").Id;
        a.Edit(id, c => c with { CredentialId = secret.Id });
        a.Share(list, "Cliente");
        a.Sync(list);
        b.Sync(list);
        Assert.Null(b.Store.Find(id));
    }

    [Fact]
    public void Works_offline_and_survives_restarting()
    {
        var (a, b, list) = Pair();
        var id = a.Add("uno", "X").Id;
        a.Sync(list);
        b.Sync(list);
        Directory.Move(list.Folder, list.Folder + "-fuera");
        Assert.Throws<DirectoryNotFoundException>(() => a.Link(list).Read());
        a.Edit(id, c => c with { Notes = "sin red" });
        a.Sync(list, online: false);
        Assert.False(Directory.Exists(list.Folder));
        Directory.Move(list.Folder + "-fuera", list.Folder);

        a.Use(a.Store.SyncLists.Single(), restart: false);
        a.Sync(list);
        b.Sync(list);
        Assert.Equal("sin red", b.Store.Find(id)!.Notes);
        b.Edit(id, c => c with { Notes = "otra" });
        b.Sync(list);
        Assert.Empty(a.Sync(list).Lost);
        Assert.Equal("otra", a.Store.Find(id)!.Notes);
    }

    [Fact]
    public void Damaged_files_wrong_passwords_and_other_lists_are_refused()
    {
        var (a, b, list) = Pair();
        a.Add("uno", "X");
        a.Sync(list);
        var file = Directory.GetFiles(list.Folder, "*" + SyncFolder.Extension).Single();
        var content = File.ReadAllBytes(file);
        File.WriteAllBytes(file, content[..^40]);
        b.Sync(list);
        Assert.Single(b.Link(list).Unreadable);
        Assert.True(b.Link(list).HasNews());
        Assert.Empty(b.Store.Categories);
        File.WriteAllBytes(file, content);
        b.Sync(list);
        Assert.Empty(b.Link(list).Unreadable);
        Assert.Single(b.Store.Categories);

        Assert.Throws<CollectionPasswordException>(() => SyncFolder.Open(list.Folder, "otra"));
        Assert.Throws<FileNotFoundException>(() => SyncFolder.Open(Folder, Password));
        Assert.Equal(list.Id, SyncFolder.Open(Path.Combine(Folder, "nube"), Password).Id);
        Assert.Throws<IOException>(() => Create());

        // El fichero de otra lista no vale en esta.
        var other = Create(everything: false);
        File.Copy(Path.Combine(other.Folder, SyncFolder.HeaderName), Path.Combine(list.Folder, SyncFolder.HeaderName), overwrite: true);
        Assert.Throws<InvalidDataException>(() => a.Link(list).Read());
    }

    [Fact]
    public void Lists_are_stored_and_follow_the_master_password()
    {
        var store = ConnectionStore.Load(StorePath);
        var vault = new SecretVault(store, new FakeProtector());
        store.SyncLists.Add(Create() with { ProtectedPassword = vault.Protect(Password) });
        vault.SetMasterPassword("maestra");
        var loaded = ConnectionStore.Load(StorePath);
        var reopened = new SecretVault(loaded, new FakeProtector());
        Assert.True(reopened.Unlock("maestra"));
        Assert.Equal(Password, reopened.Unprotect(loaded.SyncLists.Single().ProtectedPassword!));
        Assert.Equal(store.SyncLists.Single().Salt, loaded.SyncLists.Single().Salt);
        reopened.Forget();
        Assert.Null(loaded.SyncLists.Single().ProtectedPassword);
    }

    /// <summary>Tres equipos cambiando cosas al azar, con y sin red, acaban siempre iguales.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void Random_changes_always_converge(int seed, bool withShared)
    {
        var random = new Random(seed);
        var (a, b, mine) = Pair();
        var pcs = new[] { a, b, new Pc(this, "Portátil") };
        pcs[2].Join(mine);
        var lists = new List<SyncList> { mine };
        if (withShared)
        {
            var team = Create(everything: false, sharePasswords: true);
            a.Use(team);
            b.Join(team);
            pcs[2].Join(team);
            lists.Insert(0, team);
        }

        for (var step = 0; step < 150; step++)
        {
            var pc = pcs[random.Next(3)];
            var all = pc.Store.Categories.SelectMany(c => c.Connections).ToList();
            var any = all.Count > 0 ? all[random.Next(all.Count)] : null;
            switch (random.Next(10))
            {
                case 0 or 1: pc.Add("c" + step, "G" + random.Next(4), "p" + step); break;
                case 2 or 3 when any is not null: pc.Edit(any.Id, c => c with { Notes = "n" + step }); break;
                case 4 when any is not null: pc.Store.Put(any, "G" + random.Next(6)); break;
                case 5 when any is not null: pc.Store.Remove(any.Id); break;
                case 6 when pc.Store.Categories.Count > 0: pc.Store.Categories.RemoveAt(random.Next(pc.Store.Categories.Count)); break;
                case 7:
                    var credential = new Credential { Name = "k" + step, UserName = "u" };
                    pc.Store.PutCredential(credential);
                    if (any is not null)
                        pc.Edit(any.Id, c => c with { CredentialId = credential.Id, ProtectedPassword = null });
                    break;
                case 8:
                    foreach (var unused in pc.Store.Credentials.Where(c => !pc.Store.GetCredentialUsers(c.Id).Any()).ToList())
                        pc.Store.Credentials.Remove(unused);
                    break;
                case 9 when withShared && pc.Store.Categories.Count > 0:
                    var category = pc.Store.Categories[random.Next(pc.Store.Categories.Count)];
                    var index = pc.Store.SyncLists.FindIndex(l => !l.Everything);
                    var shared = pc.Store.SyncLists[index].Categories;
                    pc.Store.SyncLists[index] = pc.Store.SyncLists[index] with
                    {
                        Categories = shared.Contains(category.Id) ? [.. shared.Where(id => id != category.Id)] : [.. shared, category.Id],
                    };
                    break;
            }

            if (random.Next(3) == 0)
            {
                var online = random.Next(3) > 0;
                foreach (var list in lists)
                    pc.Sync(list, online);
            }
        }

        for (var round = 0; round < 6; round++)
        {
            foreach (var pc in pcs)
            {
                foreach (var list in lists)
                    pc.Sync(list);
            }
        }

        Assert.All(pcs, pc => Assert.Equal(a.Describe(), pc.Describe()));
        Assert.All(pcs, pc => Assert.All(lists, list => Assert.False(pc.Link(list).HasNews())));
        Assert.All(a.Store.Categories.SelectMany(c => c.Connections), c => a.Store.Resolve(c));
        Assert.Equal(a.Store.Categories.Count, a.Store.Categories.DistinctBy(c => c.Name).Count());
    }
}
