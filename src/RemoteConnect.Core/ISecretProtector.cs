namespace RemoteConnect.Core;

public interface ISecretProtector
{
    string Protect(string secret);

    /// <summary>Devuelve <c>null</c> si no se puede descifrar (otro usuario u otro equipo).</summary>
    string? Unprotect(string protectedSecret);
}
