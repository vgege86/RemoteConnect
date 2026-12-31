using RemoteConnect.Core;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RemoteConnect.Sessions;

/// <summary>Fichero que copiar.</summary>
/// <param name="Exists">El destino ya existe y se reemplazaría.</param>
internal sealed record TransferFile(string Source, string Target, long Size, bool Exists, DateTime Modified);

/// <summary>Lo que va a hacer una copia, para poder preguntar antes de empezar.</summary>
internal sealed class TransferPlan
{
    /// <summary>Carpetas que crear, cada una después de la que la contiene.</summary>
    public List<string> Folders { get; } = [];

    public List<TransferFile> Files { get; } = [];

    /// <summary>Lo que no se puede copiar, con el motivo.</summary>
    public List<string> Problems { get; } = [];
}

/// <summary>Avance de una copia; se escribe desde hilos de red y se lee desde la interfaz.</summary>
internal sealed class TransferProgress(long total)
{
    private long _finished;
    private long _current;

    public long Total { get; } = total;

    public long Done => Interlocked.Read(ref _finished) + Interlocked.Read(ref _current);

    public volatile string FileName = "";

    public void Report(ulong bytes) => Interlocked.Exchange(ref _current, (long)bytes);

    public void FinishFile(long size)
    {
        Interlocked.Exchange(ref _current, 0);
        Interlocked.Add(ref _finished, size);
    }
}

/// <summary>Copia y borra ficheros y carpetas de un servidor.</summary>
internal static class SftpTransfer
{
    private const string PartialSuffix = ".rcpart";

    public static async Task<List<ISftpFile>> ListAsync(SftpClient client, string folder, CancellationToken cancellation)
    {
        var entries = new List<ISftpFile>();
        await foreach (var entry in client.ListDirectoryAsync(folder, cancellation))
        {
            if (entry.Name is not ("." or ".."))
                entries.Add(entry);
        }

        return entries;
    }

    /// <summary>Tipo y tamaño de lo que hay detrás de un enlace; <c>null</c> si está roto o no se puede ver.</summary>
    public static async Task<SftpFileAttributes?> ResolveAsync(SftpClient client, ISftpFile link, CancellationToken cancellation)
    {
        try
        {
            return await client.GetAttributesAsync(link.FullName, cancellation);
        }
        catch (SshException) when (client.IsConnected)
        {
            return null;
        }
    }

    public static async Task<TransferPlan> PlanDownloadAsync(
        SftpClient client, IEnumerable<ISftpFile> entries, string localFolder, CancellationToken cancellation)
    {
        var plan = new TransferPlan();
        await AddAsync(entries, localFolder, topLevel: true);
        return plan;

        async Task AddAsync(IEnumerable<ISftpFile> items, string folder, bool topLevel)
        {
            var used = FileNames.CreateUsedSet(OperatingSystem.IsWindows());
            foreach (var entry in items)
            {
                cancellation.ThrowIfCancellationRequested();
                if (FileNames.ToLocal(entry.Name, OperatingSystem.IsWindows(), used) is not { } name)
                {
                    plan.Problems.Add($"{entry.FullName}: nombre no válido.");
                    continue;
                }

                var target = Path.Combine(folder, name);
                var attributes = entry.IsSymbolicLink ? await ResolveAsync(client, entry, cancellation) : entry.Attributes;
                if (attributes is null)
                {
                    plan.Problems.Add($"{entry.FullName}: enlace roto.");
                }
                else if (attributes.IsDirectory)
                {
                    // Un enlace a una carpeta que lo contiene no acabaría nunca.
                    if (entry.IsSymbolicLink && !topLevel)
                    {
                        plan.Problems.Add($"{entry.FullName}: es un enlace a otra carpeta.");
                        continue;
                    }

                    if (File.Exists(target))
                    {
                        plan.Problems.Add($"{entry.FullName}: ya hay un fichero con ese nombre.");
                        continue;
                    }

                    List<ISftpFile> children;
                    try
                    {
                        children = await ListAsync(client, entry.FullName, cancellation);
                    }
                    catch (SshException ex) when (client.IsConnected)
                    {
                        plan.Problems.Add($"{entry.FullName}: {Describe(ex)}");
                        continue;
                    }

                    plan.Folders.Add(target);
                    await AddAsync(children, target, topLevel: false);
                }
                else if (!attributes.IsRegularFile)
                {
                    plan.Problems.Add($"{entry.FullName}: no es un fichero normal.");
                }
                else if (Directory.Exists(target))
                {
                    plan.Problems.Add($"{entry.FullName}: ya hay una carpeta con ese nombre.");
                }
                else
                {
                    plan.Files.Add(new TransferFile(entry.FullName, target, attributes.Size, File.Exists(target), attributes.LastWriteTimeUtc));
                }
            }
        }
    }

    public static async Task<TransferPlan> PlanUploadAsync(
        SftpClient client, IEnumerable<string> paths, string remoteFolder, CancellationToken cancellation)
    {
        var plan = new TransferPlan();
        await AddAsync(paths.Select(p => File.Exists(p) ? (FileSystemInfo)new FileInfo(p) : new DirectoryInfo(p)), remoteFolder, exists: true, topLevel: true);
        return plan;

        async Task AddAsync(IEnumerable<FileSystemInfo> items, string folder, bool exists, bool topLevel)
        {
            var existing = exists ? (await ListAsync(client, folder, cancellation)).ToDictionary(e => e.Name) : [];
            foreach (var item in items)
            {
                cancellation.ThrowIfCancellationRequested();
                var target = FileNames.CombineRemote(folder, item.Name);
                var current = existing.GetValueOrDefault(item.Name);
                var isFolder = current is not null
                    && ((current.IsSymbolicLink ? await ResolveAsync(client, current, cancellation) : current.Attributes)?.IsDirectory ?? false);
                if (!FileNames.IsValidRemote(item.Name))
                {
                    plan.Problems.Add($"{item.FullName}: nombre no válido.");
                }
                else if (item is DirectoryInfo directory)
                {
                    if (directory.LinkTarget is not null && !topLevel)
                    {
                        plan.Problems.Add($"{item.FullName}: es un enlace a otra carpeta.");
                        continue;
                    }

                    if (current is not null && !isFolder)
                    {
                        plan.Problems.Add($"{item.FullName}: ya hay un fichero con ese nombre.");
                        continue;
                    }

                    FileSystemInfo[] children;
                    try
                    {
                        children = directory.GetFileSystemInfos();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        plan.Problems.Add($"{item.FullName}: {ex.Message}");
                        continue;
                    }

                    if (!isFolder)
                        plan.Folders.Add(target);
                    await AddAsync(children, target, isFolder, topLevel: false);
                }
                else if (isFolder)
                {
                    plan.Problems.Add($"{item.FullName}: ya hay una carpeta con ese nombre.");
                }
                else if (item is FileInfo file)
                {
                    // El tamaño de un enlace es el del propio enlace.
                    if (file.LinkTarget is not null)
                        file = file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;
                    if (!file.Exists || (file.Attributes & FileAttributes.Device) != 0)
                        plan.Problems.Add($"{item.FullName}: no es un fichero normal o es un enlace roto.");
                    else
                        plan.Files.Add(new TransferFile(item.FullName, target, file.Length, current is not null, file.LastWriteTimeUtc));
                }
            }
        }
    }

    /// <returns>Los ficheros que no se han podido copiar, con el motivo.</returns>
    public static async Task<List<string>> DownloadAsync(SftpClient client, TransferPlan plan, TransferProgress progress, CancellationToken cancellation)
    {
        foreach (var folder in plan.Folders)
            Directory.CreateDirectory(folder);

        return await ForEachFileAsync(client, plan, progress, async file =>
        {
            // Con otro nombre hasta que está completo: si se corta, no estropea el que hubiera.
            var partial = file.Target + PartialSuffix;
            try
            {
                await using (var stream = new FileStream(partial, FileMode.Create, FileAccess.Write))
                {
                    await client.DownloadFileAsync(file.Source, stream,
                        new Reporter<DownloadFileProgressReport>(r => progress.Report(r.TotalBytesDownloaded)), cancellation);
                }

                File.SetLastWriteTimeUtc(partial, file.Modified);
                File.Move(partial, file.Target, overwrite: true);
            }
            catch
            {
                File.Delete(partial);
                throw;
            }
        });
    }

    /// <inheritdoc cref="DownloadAsync"/>
    public static async Task<List<string>> UploadAsync(SftpClient client, TransferPlan plan, TransferProgress progress, CancellationToken cancellation)
    {
        foreach (var folder in plan.Folders)
            await client.CreateDirectoryAsync(folder, cancellation);

        return await ForEachFileAsync(client, plan, progress, async file =>
        {
            await using var stream = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var created = false;
            try
            {
                // Se escribe sobre el que hubiera, sin otro nombre provisional: así conserva dueño, permisos y enlaces.
                await client.UploadFileAsync(stream, file.Target, canOverride: file.Exists,
                    new Reporter<UploadFileProgressReport>(r =>
                    {
                        created = true;
                        progress.Report(r.TotalBytesUploaded);
                    }), cancellation);
            }
            catch (Exception ex) when (SshConnector.IsExpected(ex) && created)
            {
                if (file.Exists)
                    throw new IOException($"se ha interrumpido y el fichero del servidor ha quedado incompleto ({ex.Message})", ex);
                await TryDeleteAsync(client, file.Target);
                throw;
            }
        });
    }

    /// <summary>Elimina lo indicado y todo su contenido; de los enlaces, solo el propio enlace.</summary>
    public static async Task DeleteAsync(SftpClient client, IEnumerable<ISftpFile> entries, CancellationToken cancellation)
    {
        foreach (var entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.IsDirectory && !entry.IsSymbolicLink)
                await DeleteAsync(client, await ListAsync(client, entry.FullName, cancellation), cancellation);
            // SftpClient.DeleteFileAsync sigue los enlaces y borraría el fichero al que apuntan.
            await entry.DeleteAsync(cancellation);
        }
    }

    public static string Describe(Exception exception) => exception switch
    {
        SftpPermissionDeniedException => "no tienes permiso.",
        SftpPathNotFoundException => "no existe.",
        SftpException { Message: "Failure" } => "el servidor no lo permite.",
        _ => exception.Message,
    };

    private static async Task<List<string>> ForEachFileAsync(
        SftpClient client, TransferPlan plan, TransferProgress progress, Func<TransferFile, Task> copy)
    {
        var failed = new List<string>();
        foreach (var file in plan.Files)
        {
            progress.FileName = Path.GetFileName(file.Source);
            try
            {
                await copy(file);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && SshConnector.IsExpected(ex) && client.IsConnected)
            {
                failed.Add($"{file.Source}: {Describe(ex)}");
            }

            progress.FinishFile(file.Size);
        }

        return failed;
    }

    private static async Task TryDeleteAsync(SftpClient client, string path)
    {
        try
        {
            // Lo acaba de crear esta copia, así que no es un enlace.
            await client.DeleteFileAsync(path, CancellationToken.None);
        }
        catch (Exception ex) when (SshConnector.IsExpected(ex))
        {
            // Si se ha cortado la conexión, no hay forma de quitarlo.
        }
    }

    /// <summary>Avisa en el mismo hilo; <see cref="Progress{T}"/> desordenaría los avisos.</summary>
    private sealed class Reporter<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
