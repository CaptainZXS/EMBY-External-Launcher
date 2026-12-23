using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

/// <summary>
/// Generates and persists a self-signed TLS certificate for the LAN remote
/// listener. The PFX is protected with Windows DPAPI CurrentUser and stored
/// under credentials/, so the private key is never plaintext on disk.
/// </summary>
public static class RemoteTlsCertificateStore
{
    public const string CertificateFileName = "remote-tls.pfx.dat";

    public static X509Certificate2 GetOrCreate(string credentialsDirectory, AppLogger logger)
    {
        Directory.CreateDirectory(credentialsDirectory);
        var path = Path.Combine(credentialsDirectory, CertificateFileName);
        var protection = new CredentialProtectionService();
        if (File.Exists(path))
        {
            try
            {
                var stored = File.ReadAllBytes(path);
                var pfx = protection.Unprotect(stored);
                var existing = new X509Certificate2(pfx, (string?)null,
                    X509KeyStorageFlags.Exportable);
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(7))
                    return existing;
            }
            catch (Exception ex)
            {
                logger.Warning("Remote", "Stored remote TLS certificate could not be loaded; generating a replacement: " + ex.Message);
            }
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=EMBY External Launcher Remote", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (RemoteNetwork.IsLocalNetworkAddress(unicast.Address.ToString()))
                        san.AddIpAddress(unicast.Address);
                }
            }
        }
        catch { /* SAN list is best effort */ }
        request.CertificateExtensions.Add(san.Build());

        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddYears(2));
        var pfxBytes = created.Export(X509ContentType.Pfx, string.Empty);
        try
        {
            var stored = protection.Protect(pfxBytes);
            AtomicFile.WriteAllBytes(path, stored);
        }
        catch (Exception ex)
        {
            logger.Warning("Remote", "Remote TLS certificate could not be persisted; using an in-memory certificate: " + ex.Message);
        }
        return new X509Certificate2(pfxBytes, (string?)null, X509KeyStorageFlags.Exportable);
    }
}
