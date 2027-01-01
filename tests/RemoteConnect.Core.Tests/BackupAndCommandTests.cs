namespace RemoteConnect.Core.Tests;

public class BackupAndCommandTests : TempFolderTest
{
    private readonly FakeProtector _protector = new("local");

    private ConnectionStore NewStore(string name = "connections.json") => ConnectionStore.Load(Path.Combine(Folder, name));

    [Fact]
    public void Keeps_the_last_backups_and_one_per_day()
    {
        var start = new DateTime(2027, 1, 1, 8, 0, 0);
        File.WriteAllText(Path.Combine(Folder, "RemoteConnect-PC-2-2020-01-01-000000.rconnect"), "de otro equipo");
        File.WriteAllText(Path.Combine(Folder, "RemoteConnect-PC-notas.rconnect"), "del usuario");
        for (var day = 0; day < 40; day++)
        {
            for (var hour = 0; hour < 3; hour++)
                BackupFolder.Save(Folder, "PC", [1], start.AddDays(day).AddHours(hour));
        }

        var names = Directory.GetFiles(Folder).Select(f => Path.GetFileName(f)!).Order().ToList();
        Assert.Contains("RemoteConnect-PC-2-2020-01-01-000000.rconnect", names);
        Assert.Contains("RemoteConnect-PC-notas.rconnect", names);
        // Las 10 últimas son de 4 días; de los otros 26, una por día.
        Assert.Equal(2 + BackupFolder.KeepLast + BackupFolder.KeepDays - 4, names.Count);
        Assert.Equal(start.AddDays(39).AddHours(2), BackupFolder.GetLast(Folder, "PC"));
        Assert.Null(BackupFolder.GetLast(Folder, "Otro"));
    }

    [Fact]
    public void A_missing_backup_folder_is_an_error()
    {
        var missing = Path.Combine(Folder, "no existe");
        Assert.ThrowsAny<IOException>(() => BackupFolder.Save(missing, "PC", [1], DateTime.Now));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Commands_and_backup_settings_are_saved_and_exported()
    {
        var store = NewStore();
        store.Commands.Add(new SavedCommand { Name = "Disco", Text = "df -h" });
        store.Backup = new BackupSettings("/copias", _protector.Protect("clave"));
        store.Save();
        store = NewStore();
        Assert.Equal("df -h", Assert.Single(store.Commands).Text);
        Assert.Equal("/copias", store.Backup!.Folder);

        var content = CollectionFile.Export(store.Categories, store.Credentials, _protector, "x", out _, store.Commands);
        var other = NewStore("otro.json");
        other.Commands.Add(new SavedCommand { Name = "disco", Text = "lsblk" });
        for (var i = 0; i < 2; i++)
            CollectionImporter.Merge(other, CollectionFile.Import(content, "x"), _protector, DuplicateAction.Skip);
        Assert.Equal(["disco", "Disco (2)"], other.Commands.Select(c => c.Name));
    }

    [Fact]
    public void Imported_commands_cannot_hide_control_characters()
    {
        var content = CollectionFile.Export([], [], _protector, null, out _, [new SavedCommand { Name = "x", Text = "ls\u001b[2K" }]);
        Assert.Throws<InvalidDataException>(() => CollectionFile.Import(content, null));
    }

    [Fact]
    public void The_backup_password_follows_the_master_password()
    {
        var store = NewStore();
        var vault = new SecretVault(store, _protector);
        store.Backup = new BackupSettings("/copias", vault.Protect("clave"));
        vault.SetMasterPassword("maestra");
        Assert.Equal("clave", vault.Unprotect(store.Backup!.ProtectedPassword!));
        vault.SetMasterPassword(null);
        Assert.Equal("clave", vault.Unprotect(store.Backup!.ProtectedPassword!));
        vault.Forget();
        Assert.Equal(new BackupSettings("/copias", null), store.Backup);
    }
}

public class GatewayTests : TempFolderTest
{
    private readonly FakeProtector _protector = new("local");

    private static readonly ConnectionProfile Rdp = new() { Name = "srv", Host = "srv", UserName = "ana", GatewayHost = "gw.acme.com" };

    private static string? Argument(ConnectionProfile connection, GatewayAccount? account) =>
        FreeRdp.BuildArguments(connection, "p", account, 1, 800, 600, 100).FirstOrDefault(a => a.StartsWith("/gateway", StringComparison.Ordinal));

    [Fact]
    public void Validates_the_gateway()
    {
        Assert.Null(Rdp.Validate());
        Assert.NotNull((Rdp with { GatewayHost = "a,p:b" }).Validate());
        Assert.NotNull((Rdp with { GatewayPort = 0 }).Validate());
        Assert.NotNull((Rdp with { TunnelId = Guid.NewGuid() }).Validate());
        Assert.False((Rdp with { Protocol = ConnectionProtocol.Vnc }).UsesGateway);
        Assert.False(Rdp.HasSameTarget(Rdp with { GatewayHost = "otra.com" }));
        Assert.False(Rdp.HasSameTarget(Rdp with { GatewayPort = 8443 }));
    }

    [Fact]
    public void Builds_the_gateway_argument()
    {
        Assert.Null(Argument(Rdp, null));
        Assert.Equal(@"/gateway:g:gw.acme.com:443,u:X\ana,usage-method:direct,p:clave", Argument(Rdp, new GatewayAccount(@"X\ana", "clave")));
        Assert.Equal("/gateway:g:gw.acme.com:8443,u:ana,usage-method:direct,\"p:a,b\"", Argument(Rdp with { GatewayPort = 8443 }, new GatewayAccount("ana", "a,b")));
    }

    [Theory]
    [InlineData("a\"b")]
    [InlineData("a'b")]
    [InlineData("a\nb")]
    [InlineData("a,b\\")]
    public void Rejects_gateway_passwords_that_freerdp_cannot_take(string password) =>
        Assert.Throws<ArgumentException>(() => Argument(Rdp, new GatewayAccount("ana", password)));

    [Fact]
    public void The_gateway_credential_travels_with_the_connection()
    {
        var source = ConnectionStore.Load(Path.Combine(Folder, "a.json"));
        var account = new Credential { Name = "Puerta", UserName = "gw", ProtectedPassword = _protector.Protect("secreta") };
        source.PutCredential(account);
        source.Put(Rdp with { GatewayCredentialId = account.Id }, "ACME");
        Assert.Single(source.GetCredentialUsers(account.Id));

        var target = ConnectionStore.Load(Path.Combine(Folder, "b.json"));
        Import("x", DuplicateAction.KeepBoth);
        var imported = target.Categories[0].Connections[0];
        var credential = Assert.Single(target.Credentials);
        Assert.Equal(credential.Id, imported.GatewayCredentialId);
        Assert.Equal("secreta", _protector.Unprotect(credential.ProtectedPassword!));

        // Sin contraseñas en el fichero se conserva la cuenta guardada, pero no si la puerta es otra.
        Import(null, DuplicateAction.Replace);
        Assert.Equal(credential.Id, target.Categories[0].Connections[0].GatewayCredentialId);
        source.Put(source.Categories[0].Connections[0] with { GatewayHost = "mala.com" }, "ACME");
        Import(null, DuplicateAction.Replace);
        var redirected = target.Categories[0].Connections[0];
        Assert.NotEqual(credential.Id, redirected.GatewayCredentialId);
        Assert.Null(target.Credentials.Single(c => c.Id == redirected.GatewayCredentialId).ProtectedPassword);

        void Import(string? password, DuplicateAction action) => CollectionImporter.Merge(target, CollectionFile.Import(
            CollectionFile.Export(source.Categories, source.Credentials, _protector, password, out _), password), _protector, action);
    }

    [Fact]
    public void A_replaced_connection_does_not_send_its_password_to_another_gateway()
    {
        var target = ConnectionStore.Load(Path.Combine(Folder, "b.json"));
        target.Put(Rdp with { ProtectedPassword = _protector.Protect("secreta") }, "ACME");
        var file = new ExportedCollection([new ExportedCategory("ACME", [new ExportedConnection(Rdp with { Id = Guid.NewGuid(), GatewayHost = "mala.com" })])]);
        CollectionImporter.Merge(target, file, _protector, DuplicateAction.Replace);
        Assert.Null(target.Categories[0].Connections[0].ProtectedPassword);
    }

    [Fact]
    public async Task Hosts_behind_a_gateway_are_not_checked() => Assert.Equal(HostStatus.Unknown, await HostProbe.CheckAsync(Rdp));
}
