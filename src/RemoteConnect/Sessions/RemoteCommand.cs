using System.Reflection;
using System.Text;
using RemoteConnect.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RemoteConnect.Sessions;

/// <summary>Ejecuta un comando en un servidor SSH sin abrir una consola.</summary>
internal static class RemoteCommand
{
    private const int MaxOutput = 200_000;

    /// <param name="ExitCode"><c>null</c> si el servidor no lo dice, por ejemplo porque lo ha terminado una señal.</param>
    /// <param name="Output">Salida normal y de errores, según llegan.</param>
    public sealed record Result(int? ExitCode, string Output);

    /// <summary>Hay que llamarlo en el hilo de la interfaz, porque puede preguntar al usuario.</summary>
    /// <param name="connection">Con la cuenta ya resuelta.</param>
    /// <exception cref="SessionException">No se ha podido conectar o el usuario ha cancelado.</exception>
    /// <exception cref="OperationCanceledException">Se ha detenido.</exception>
    public static async Task<Result> RunAsync(
        ConnectionProfile connection, string? password, string command, SessionServices services, CancellationToken cancellation)
    {
        using var tunnel = connection.TunnelId is null ? null : await SshTunnel.OpenAsync(connection, services, cancellation);
        var endpoint = tunnel?.LocalEndpoint ?? new Endpoint(connection.Host, connection.Port);
        using var client = await new SshConnector(connection, password, services, endpoint).ConnectAsync(cancellation);
        try
        {
            return await Task.Run(() => ExecuteAsync(client, command.ReplaceLineEndings("\n"), cancellation), cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && SshConnector.IsExpected(ex))
        {
            cancellation.ThrowIfCancellationRequested();
            throw new SessionException(new SessionEnd($"Se ha cortado la conexión: {ex.Message}", Transient: SshConnector.IsNetworkProblem(ex)));
        }
    }

    private static async Task<Result> ExecuteAsync(SshClient client, string text, CancellationToken cancellation)
    {
        using var command = client.CreateCommand(text);
        var execution = command.ExecuteAsync(cancellation);
        CloseInput(command);

        var output = new StringBuilder();
        var readers = Task.WhenAll(ReadAsync(command.OutputStream, output), ReadAsync(command.ExtendedOutputStream, output));
        await execution;
        await readers;
        lock (output)
        {
            if (output.Length >= MaxOutput)
                output.Append("\n… (la salida es demasiado larga y se ha cortado)");
            return new Result(command.ExitStatus, output.ToString());
        }
    }

    /// <summary>Sin entrada: un comando que espere datos termina en vez de quedarse esperando.</summary>
    /// <remarks>
    /// SSH.NET solo avisa del final de la entrada si antes se ha escrito algo, y cualquier cosa que se escriba podría
    /// valer de respuesta a una pregunta. El canal no es público; si cambiara, queda el botón «Detener».
    /// </remarks>
    private static void CloseInput(SshCommand command)
    {
        var channel = typeof(SshCommand).GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(command);
        try
        {
            channel?.GetType().GetInterface("IChannel")?.GetMethod("SendEof")?.Invoke(channel, null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException or SshException)
        {
            // Ya ha terminado, o se ha cortado la conexión y lo dirá la ejecución.
        }
    }

    private static Task ReadAsync(Stream stream, StringBuilder output) => Task.Run(() =>
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[8192];
        var chars = new char[bytes.Length + 1];
        try
        {
            int read;
            // Lo que sobra también se lee, o el comando se quedaría parado.
            while ((read = stream.Read(bytes, 0, bytes.Length)) > 0)
            {
                var count = decoder.GetChars(bytes, 0, read, chars, 0);
                lock (output)
                    output.Append(chars, 0, Math.Min(count, MaxOutput - output.Length));
            }
        }
        catch (ObjectDisposedException)
        {
            // Se ha detenido el comando.
        }
    });
}
