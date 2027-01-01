using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace RemoteConnect.Core;

/// <summary>Conexiones de mRemoteNG (<c>confCons.xml</c>). Cada carpeta pasa a ser una categoría.</summary>
public static class MRemoteFile
{
    /// <summary>La que usa mRemoteNG si el usuario no pone otra.</summary>
    private const string DefaultPassword = "mR3m";

    private const string RootCategory = "mRemoteNG";
    private const int SaltSize = 16;
    private const int NonceSize = 16;
    private const int TagSize = 16;

    public static bool IsMRemoteFile(string text)
    {
        try
        {
            return text.TrimStart().StartsWith('<') && Parse(text).Root is { Name.LocalName: "Connections" };
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <param name="password">La que protege el fichero; <c>null</c> para probar la habitual.</param>
    /// <exception cref="InvalidDataException">El fichero está dañado.</exception>
    /// <exception cref="CollectionPasswordException">Está protegido y la contraseña falta o no es correcta.</exception>
    public static ForeignCollection Read(string text, string? password)
    {
        var root = Parse(text).Root!;
        var key = password ?? DefaultPassword;
        if (!int.TryParse((string?)root.Attribute("KdfIterations") ?? "1000", out var iterations) || iterations is < 1 or > PasswordKey.MaxIterations)
            throw new InvalidDataException("El fichero de mRemoteNG está dañado.");

        // Antes de la 1.75 cifraba de otra forma: se importan las conexiones sin su contraseña.
        var readable = (string?)root.Attribute("BlockCipherMode") == "GCM" && (string?)root.Attribute("EncryptionEngine") is null or "AES";
        if (readable && (string?)root.Attribute("Protected") is { Length: > 0 } check && Decrypt(check, key, iterations) is null)
        {
            throw new CollectionPasswordException(password is null
                ? "El fichero de mRemoteNG está protegido con contraseña." : "La contraseña no es correcta.");
        }

        if (IsTrue((string?)root.Attribute("FullFileEncryption")))
        {
            var inner = (readable ? Decrypt(root.Value.Trim(), key, iterations) : null)
                ?? throw new InvalidDataException("Este fichero de mRemoteNG está cifrado de una forma que no se admite.");
            root = Parse($"<Connections>{inner}</Connections>").Root!;
        }

        var result = new ForeignCollection.Builder();
        AddNodes(root, "");
        return result.Build();

        void AddNodes(XElement parent, string path)
        {
            foreach (var node in parent.Elements("Node"))
            {
                var name = ((string?)node.Attribute("Name") ?? "").Trim();
                if ((string?)node.Attribute("Type") == "Container")
                    AddNodes(node, path.Length > 0 ? $"{path} / {name}" : name);
                else
                    AddConnection(node, name, path.Length > 0 ? path : RootCategory);
            }
        }

        void AddConnection(XElement node, string name, string category)
        {
            var type = Get(node, "Protocol");
            ConnectionProtocol? protocol = type switch
            {
                "RDP" => ConnectionProtocol.Rdp,
                "VNC" => ConnectionProtocol.Vnc,
                "SSH1" or "SSH2" => ConnectionProtocol.Ssh,
                "HTTP" or "HTTPS" => ConnectionProtocol.Web,
                _ => null,
            };
            if (protocol is null)
            {
                result.Skipped.Add($"{name}: es de tipo {type}.");
                return;
            }

            var user = Get(node, "Username");
            var domain = Get(node, "Domain");
            var secret = GetPassword(node, "Password", name);
            var (gateway, gatewayPort) = protocol == ConnectionProtocol.Rdp && Get(node, "RDGatewayUsageMethod") is "Always" or "Detect"
                ? ForeignCollection.SplitAddress(Get(node, "RDGatewayHostname")) : ("", null);
            var gatewayUser = gateway.Length > 0 && Get(node, "RDGatewayUseConnectionCredentials") == "No" ? Get(node, "RDGatewayUsername") : "";
            var mac = Get(node, "MacAddress");
            var connection = new ConnectionProfile
            {
                Protocol = protocol.Value,
                Name = name,
                Description = Get(node, "Descr", "Description"),
                Host = Get(node, "Hostname").Trim(),
                Port = int.TryParse(Get(node, "Port"), NumberStyles.None, null, out var port) ? port : ConnectionProfile.DefaultPort(protocol.Value),
                UserName = protocol switch
                {
                    ConnectionProtocol.Vnc => "",
                    ConnectionProtocol.Rdp => WithDomain(domain, user),
                    _ => user,
                },
                GatewayHost = gateway,
                GatewayPort = gatewayPort ?? ConnectionProfile.DefaultGatewayPort,
                GatewayCredentialId = gatewayUser.Length == 0 ? null : result.AddCredential(
                    $"Puerta de enlace {gateway}", WithDomain(Get(node, "RDGatewayDomain"), gatewayUser), GetPassword(node, "RDGatewayPassword", name)),
                ShareClipboard = Get(node, "RedirectClipboard") is not { Length: > 0 } clipboard || IsTrue(clipboard),
                SharePrinters = IsTrue(Get(node, "RedirectPrinters")),
                DriveSharing = IsTrue(Get(node, "RedirectDiskDrives")) || Get(node, "RedirectDiskDrives") is "All" ? DriveSharing.All : DriveSharing.None,
                ViewOnly = protocol == ConnectionProtocol.Vnc && IsTrue(Get(node, "VNCViewOnly")),
                MacAddress = WakeOnLan.ParseMac(mac) is null ? "" : mac,
            };
            if (protocol == ConnectionProtocol.Web)
            {
                // El equipo puede ser solo un nombre o una dirección completa, y entonces trae su propio puerto.
                var host = connection.Host;
                var address = host.Contains("://", StringComparison.Ordinal) ? host
                    : $"{type.ToLowerInvariant()}://{host}{(host.Contains(':') || !int.TryParse(Get(node, "Port"), out _) ? "" : $":{connection.Port}")}";
                connection = connection.WithWebAddress(address) ?? connection;
            }

            result.Add(category, connection, secret);
        }

        string? GetPassword(XElement node, string attribute, string name)
        {
            var encrypted = Get(node, attribute);
            if (encrypted.Length == 0)
                return null;
            var secret = readable ? Decrypt(encrypted, key, iterations) : null;
            if (secret is null)
                result.Unreadable.Add(name);
            return string.IsNullOrEmpty(secret) ? null : secret;
        }
    }

    private static string WithDomain(string domain, string user) =>
        domain.Length > 0 && user.Length > 0 && !user.Contains('\\') && !user.Contains('@') ? $@"{domain}\{user}" : user;

    /// <summary>Valor propio o, si está marcado como heredado, el de la carpeta que lo contiene.</summary>
    private static string Get(XElement node, string name, string? inheritName = null)
    {
        while (IsTrue((string?)node.Attribute("Inherit" + (inheritName ?? name))) && node.Parent is { Name.LocalName: "Node" } parent)
            node = parent;
        return (string?)node.Attribute(name) ?? "";
    }

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static XDocument Parse(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("El fichero XML está dañado.", ex);
        }
    }

    /// <summary>
    /// AES-256-GCM con clave PBKDF2-SHA1: sal, nonce, datos y marca. El nonce es de 16 bytes, que el cifrado de .NET no admite.
    /// </summary>
    internal static string? Decrypt(string text, string password, int iterations)
    {
        try
        {
            var data = Convert.FromBase64String(text);
            if (data.Length < SaltSize + NonceSize + TagSize)
                return null;
            var salt = data[..SaltSize];
            var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA1, AesProtector.KeySize);
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(false, new AeadParameters(new KeyParameter(key), TagSize * 8, data[SaltSize..(SaltSize + NonceSize)], salt));
            var input = data[(SaltSize + NonceSize)..];
            var plain = new byte[cipher.GetOutputSize(input.Length)];
            var length = cipher.ProcessBytes(input, 0, input.Length, plain, 0);
            length += cipher.DoFinal(plain, length);
            return Encoding.UTF8.GetString(plain, 0, length);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCipherTextException)
        {
            return null;
        }
    }
}
