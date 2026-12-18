using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemotePc.Agent.Services;

public sealed class ServerCertificateStore
{
    private static readonly byte[] Entropy = "RemotePcControl.ServerCertificate.v1"u8.ToArray();
    private readonly string _path;

    public ServerCertificateStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemotePcControl",
            "server-certificate.pfx.dpapi"))
    {
    }

    public ServerCertificateStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public X509Certificate2 LoadOrCreate(IReadOnlyCollection<IPAddress> addresses)
    {
        if (File.Exists(_path))
        {
            var protectedPfx = File.ReadAllBytes(_path);
            var pfx = ProtectedData.Unprotect(protectedPfx, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }

        return CreateAndPersist(addresses);
    }

    /// <summary>
    /// Replaces the local TLS identity and returns the new certificate. Every
    /// phone that pinned the previous certificate must be paired again.
    /// </summary>
    public X509Certificate2 Rotate(IReadOnlyCollection<IPAddress> addresses) =>
        CreateAndPersist(addresses);

    private X509Certificate2 CreateAndPersist(IReadOnlyCollection<IPAddress> addresses)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=RemotePcControl Local Agent",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        if (addresses.Count == 0)
        {
            throw new ArgumentException("At least one local address is required.", nameof(addresses));
        }

        var alternativeNames = new SubjectAlternativeNameBuilder();
        foreach (var address in addresses)
        {
            alternativeNames.AddIpAddress(address);
        }
        alternativeNames.AddDnsName(Environment.MachineName);
        request.CertificateExtensions.Add(alternativeNames.Build());

        using var generated = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddYears(5));
        var exportedPfx = generated.Export(X509ContentType.Pfx);
        var protectedExport = ProtectedData.Protect(exportedPfx, Entropy, DataProtectionScope.CurrentUser);

        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, protectedExport);
            File.Move(temporaryPath, _path, overwrite: true);
            return X509CertificateLoader.LoadPkcs12(
                exportedPfx,
                null,
                X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedExport);
            CryptographicOperations.ZeroMemory(exportedPfx);
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static string GetSha256Fingerprint(X509Certificate2 certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.RawData));
}
